using System.Collections.Generic;
using UnityEngine;

using BattleTech;
using HBS.Math;

namespace MissionControl.AI {
  /*
    Custom route-marching leaf node for BreakthroughAITree:
    - Replaces vanilla MoveAlongRouteNode's broken FindLastPointOnPathInNodeList (which passes
      findClosest: true and throws away the A* path, trapping mechs in U-shaped cliff pockets).
    - Uses DynamicLongRangePathfinder.FindPath to compute the true terrain-navigable hex path
      around cliffs and obstacles, then picks the furthest exact reachable hex along that A* path.
    - Auto-sprints when Bool_RouteShouldSprint is false and no hostile is within actionable combat
      range (direct LOS + weapon/walk range, spotted indirect range, or 240 m close-contact sensors).
    - Skips WP[0] on OneWay routes when a unit spawns around or ahead of WP[0] so scattered or
      Leopard-dropped units never sprint backwards on Round 1.
    - Supports jump-jet mechs (WorkingJumpjets > 0) within vanilla acceptable heat limits: jumps
      when blocked on foot or when a jump skips a significant cliff detour (>= 5 hexes along A*).
    - Falls back to greedy progress / next-waypoint skip / pocket-escape skirt if A* cannot find
      a full path (e.g. narrow pass sealed by actors).
    - Never commits Bool_RouteCompleted before movement actually executes.
  */
  public class BreakthroughMoveAlongRouteNode : LeafBehaviorNode {
    private const float CLOSE_CONTACT_WALK_RANGE = 240f;
    private const float START_ANCHOR_SKIP_RADIUS = 120f;
    private const int JUMP_SHORTCUT_MIN_HEX_GAIN = 5;

    public BreakthroughMoveAlongRouteNode(string name, BehaviorTree tree, AbstractActor unit) : base(name, tree, unit) {
    }

    public override BehaviorTreeResults Tick() {
      if (unit == null || tree == null || unit.Combat == null || unit.Pathing == null) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      BehaviorVariableValue completedVar = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteCompleted);
      if (completedVar != null && completedVar.BoolVal) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      BehaviorVariableValue effectiveSprint = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteShouldSprint);
      bool configuredSprint = effectiveSprint != null && effectiveSprint.BoolVal;
      bool autoSprint = !configuredSprint && unit.CanSprint && !HasActionableHostileInRange();
      bool useSprint = (configuredSprint || autoSprint) && unit.CanSprint;

      if (useSprint) {
        unit.Pathing.SetSprinting();
      } else {
        unit.Pathing.SetWalking();
      }

      if (unit.Pathing.CurrentGrid == null || unit.Pathing.CurrentGrid.UpdateBuild(25) > 0 || !unit.Pathing.ArePathGridsComplete) {
        return new BehaviorTreeResults(BehaviorNodeState.Running);
      }

      BehaviorVariableValue routeGuidVar = tree.GetBehaviorVariableValue(BehaviorVariableName.String_RouteGUID);
      if (routeGuidVar == null || string.IsNullOrEmpty(routeGuidVar.StringVal)) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      RouteGameLogic route = RoutingUtil.FindRouteByGUID(tree, routeGuidVar.StringVal);
      if (route == null || route.routePointList == null || route.routePointList.Length == 0) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      // Avoid backward-sprinting on Round 1 to touch WP[0] when a unit spawned around or ahead of WP[0].
      AdvancePastStartAnchorIfAppropriate(route);

      int pointCount = route.routePointList.Length;
      int targetIdx = tree.GetBehaviorVariableValue(BehaviorVariableName.Int_RouteTargetPoint)?.IntVal ?? 0;
      if (targetIdx < 0) targetIdx = 0;
      if (targetIdx >= pointCount) targetIdx = pointCount - 1;

      bool goingForward = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteFollowingForward)?.BoolVal ?? true;
      float waypointRadius = tree.GetBehaviorVariableValue(BehaviorVariableName.Float_RouteWaypointRadius)?.FloatVal ?? 48f;
      Vector3 unitPos = unit.CurrentPosition;

      // Advance past any waypoints the unit is already standing within.
      if (!AdvancePastReachedWaypoints(route, unitPos, waypointRadius, ref targetIdx, ref goingForward)) {
        // OneWay route completed at observed position — release immediately to free_engage.
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      float throttle = tree.GetBehaviorVariableValue(BehaviorVariableName.Float_PatrolRouteThrottlePercentage)?.FloatVal ?? 100f;
      float maxCost = unit.Pathing.MaxCost * throttle / 100f;
      string stayInsideRegionGuid = RegionUtil.StayInsideRegionGUID(unit);

      HexGrid hexGrid = unit.Combat.HexGrid;
      List<PathNode> sampledNodes = unit.Pathing.CurrentGrid.GetSampledPathNodes();
      List<PathNode> validWalkNodes = FilterReachableNodes(sampledNodes, unitPos, maxCost, stayInsideRegionGuid);
      Dictionary<HexPoint3, PathNode> walkByHex = IndexNodesByHex(hexGrid, validWalkNodes);

      // If we can already reach intermediate waypoints this turn, advance targetIdx to the first
      // waypoint beyond this turn's reach (or keep the final OneWay waypoint as our destination).
      AdvanceTargetThroughReachableWaypoints(route, validWalkNodes, waypointRadius, ref targetIdx, ref goingForward);

      Vector3 targetPos = route.routePointList[targetIdx].Position;

      // Build jump-jet candidates (respecting vanilla acceptable heat & region bounds).
      List<PathNode> validJumpNodes = GetValidJumpNodes(unitPos, stayInsideRegionGuid);
      Dictionary<HexPoint3, PathNode> jumpByHex = validJumpNodes.Count > 0 ? IndexNodesByHex(hexGrid, validJumpNodes) : null;

      // Restore walk/sprint mode after GetValidJumpNodes (which queries WalkingGrid).
      if (useSprint) {
        unit.Pathing.SetSprinting();
      } else {
        unit.Pathing.SetWalking();
      }

      // 1. Primary pathing: true hex-by-hex A* via DynamicLongRangePathfinder.FindPath.
      List<DynamicLongRangePathfinder.PointWithCost> aStarPath = ComputeAStarPath(hexGrid, unitPos, targetPos, useSprint, waypointRadius);

      PathNode bestWalkNode = null;
      int bestWalkPathIdx = -1;
      PathNode bestJumpNode = null;
      int bestJumpPathIdx = -1;

      if (aStarPath != null && aStarPath.Count > 0) {
        FindFurthestReachableOnPath(aStarPath, walkByHex, out bestWalkNode, out bestWalkPathIdx);
        if (jumpByHex != null) {
          FindFurthestJumpOnPath(hexGrid, aStarPath, jumpByHex, validJumpNodes, out bestJumpNode, out bestJumpPathIdx);
        }

        // Prefer jumping if walking found no step on the A* path, or if jumping skips a major cliff detour.
        if (bestJumpNode != null && (bestWalkNode == null || bestJumpPathIdx >= bestWalkPathIdx + JUMP_SHORTCUT_MIN_HEX_GAIN)) {
          Vector3 jumpLookAt = ChooseCombatOrPathLookAt(bestJumpNode.Position, ComputePathLookAt(hexGrid, aStarPath, bestJumpPathIdx, bestJumpNode.Position, targetPos, unitPos), false);
          Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Jumping '{unit.DisplayName}' toward waypoint {targetIdx} (jumpIdx={bestJumpPathIdx}, walkIdx={bestWalkPathIdx})");
          return CreateMoveOrder(bestJumpNode.Position, jumpLookAt, false, true);
        }

        if (bestWalkNode != null) {
          Vector3 walkLookAt = ChooseCombatOrPathLookAt(bestWalkNode.Position, ComputePathLookAt(hexGrid, aStarPath, bestWalkPathIdx, bestWalkNode.Position, targetPos, unitPos), useSprint);
          return CreateMoveOrder(bestWalkNode.Position, walkLookAt, useSprint, false);
        }
      }

      // 2. Fallback when A* failed or no exact A* hex is unoccupied/reachable:
      //    Try direct progress (walk or jump), next-waypoint skip, or pocket-escape skirt.
      float currentDistSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(unitPos, targetPos);
      PathNode fallbackWalk = FindBestProgressNode(validWalkNodes, unitPos, targetPos, currentDistSq - 1f);
      PathNode fallbackJump = validJumpNodes.Count > 0 ? FindBestProgressNode(validJumpNodes, unitPos, targetPos, currentDistSq - 1f) : null;

      if (fallbackJump != null && (fallbackWalk == null ||
          AIUtil.Get2DSquaredDistanceBetweenVector3s(fallbackJump.Position, targetPos) + (120f * 120f) <
          AIUtil.Get2DSquaredDistanceBetweenVector3s(fallbackWalk.Position, targetPos))) {
        Vector3 lookAt = ChooseCombatOrPathLookAt(fallbackJump.Position, EnsureValidLookAt(fallbackJump.Position, targetPos, unitPos), false);
        Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Fallback jump for blocked unit '{unit.DisplayName}' toward waypoint {targetIdx}");
        return CreateMoveOrder(fallbackJump.Position, lookAt, false, true);
      }

      if (fallbackWalk != null) {
        Vector3 lookAt = ChooseCombatOrPathLookAt(fallbackWalk.Position, EnsureValidLookAt(fallbackWalk.Position, targetPos, unitPos), useSprint);
        Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Fallback step for blocked unit '{unit.DisplayName}' toward waypoint {targetIdx} (sprint={useSprint})");
        return CreateMoveOrder(fallbackWalk.Position, lookAt, useSprint, false);
      }

      // Pass 2: if blocked from making straight-line progress toward an intermediate OneWay waypoint,
      // check whether we can advance cleanly toward the subsequent waypoint instead.
      if (route.routeTransitType == RouteTransitType.OneWay) {
        int nextIdx = targetIdx + (goingForward ? 1 : -1);
        if (nextIdx >= 0 && nextIdx < pointCount) {
          Vector3 nextPos = route.routePointList[nextIdx].Position;
          float currentNextDistSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(unitPos, nextPos);
          PathNode nextJump = validJumpNodes.Count > 0 ? FindBestProgressNode(validJumpNodes, unitPos, nextPos, currentNextDistSq - 1f) : null;
          PathNode nextWalk = FindBestProgressNode(validWalkNodes, unitPos, nextPos, currentNextDistSq - 1f);

          if (nextJump != null && nextWalk == null) {
            tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(nextIdx));
            Vector3 lookAt = ChooseCombatOrPathLookAt(nextJump.Position, EnsureValidLookAt(nextJump.Position, nextPos, unitPos), false);
            Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Fallback next-waypoint jump for '{unit.DisplayName}' toward waypoint {nextIdx}");
            return CreateMoveOrder(nextJump.Position, lookAt, false, true);
          }

          if (nextWalk != null) {
            tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(nextIdx));
            Vector3 lookAt = ChooseCombatOrPathLookAt(nextWalk.Position, EnsureValidLookAt(nextWalk.Position, nextPos, unitPos), useSprint);
            Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Fallback next-waypoint step for '{unit.DisplayName}' toward waypoint {nextIdx} (sprint={useSprint})");
            return CreateMoveOrder(nextWalk.Position, lookAt, useSprint, false);
          }
        }
      }

      // Pass 3: inside-corner / pocket-escape skirt (prefer sideways/forward, widen if deeply pocketed).
      PathNode skirtNode = FindSkirtNode(validWalkNodes, unitPos, targetPos, -0.25f)
        ?? FindSkirtNode(validWalkNodes, unitPos, targetPos, -0.85f);
      if (skirtNode != null) {
        Vector3 lookAt = ChooseCombatOrPathLookAt(skirtNode.Position, EnsureValidLookAt(skirtNode.Position, targetPos, unitPos), useSprint);
        Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Pocket-escape skirt for '{unit.DisplayName}' toward waypoint {targetIdx} (sprint={useSprint})");
        return CreateMoveOrder(skirtNode.Position, lookAt, useSprint, false);
      }

      return new BehaviorTreeResults(BehaviorNodeState.Failure);
    }

    private void AdvancePastStartAnchorIfAppropriate(RouteGameLogic route) {
      if (route.routeTransitType != RouteTransitType.OneWay || route.routePointList.Length < 2) {
        return;
      }

      bool goingForward = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteFollowingForward)?.BoolVal ?? true;
      int startIdx = goingForward ? 0 : route.routePointList.Length - 1;
      int nextIdx = goingForward ? 1 : route.routePointList.Length - 2;
      int currentTarget = tree.GetBehaviorVariableValue(BehaviorVariableName.Int_RouteTargetPoint)?.IntVal ?? startIdx;
      if (currentTarget != startIdx) return;

      Vector3 unitPos = unit.CurrentPosition;
      Vector3 startPos = route.routePointList[startIdx].Position;
      Vector3 nextPos = route.routePointList[nextIdx].Position;

      float distToStart = AIUtil.Get2DDistanceBetweenVector3s(unitPos, startPos);
      float unitDistToNext = AIUtil.Get2DDistanceBetweenVector3s(unitPos, nextPos);
      float startDistToNext = AIUtil.Get2DDistanceBetweenVector3s(startPos, nextPos);

      if (distToStart <= START_ANCHOR_SKIP_RADIUS || unitDistToNext < startDistToNext) {
        tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(nextIdx));
      }
    }

    private bool AdvancePastReachedWaypoints(RouteGameLogic route, Vector3 unitPos, float waypointRadius, ref int targetIdx, ref bool goingForward) {
      int pointCount = route.routePointList.Length;
      int visited = 0;

      while (visited < pointCount && AIUtil.Get2DDistanceBetweenVector3s(unitPos, route.routePointList[targetIdx].Position) <= waypointRadius) {
        visited++;
        if (route.routeTransitType == RouteTransitType.OneWay) {
          int nextIdx = targetIdx + (goingForward ? 1 : -1);
          if (nextIdx < 0 || nextIdx >= pointCount) {
            tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteCompleted, new BehaviorVariableValue(true));
            return false;
          }
          targetIdx = nextIdx;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else if (route.routeTransitType == RouteTransitType.Circuit) {
          targetIdx = goingForward ? (targetIdx + 1) % pointCount : (targetIdx - 1 + pointCount) % pointCount;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else if (route.routeTransitType == RouteTransitType.PingPong) {
          if (pointCount < 2) break;
          int nextIdx = targetIdx + (goingForward ? 1 : -1);
          if (nextIdx >= pointCount) {
            goingForward = false;
            nextIdx = pointCount - 2;
          } else if (nextIdx < 0) {
            goingForward = true;
            nextIdx = 1;
          }
          targetIdx = nextIdx;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteFollowingForward, new BehaviorVariableValue(goingForward));
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else {
          break;
        }
      }

      return true;
    }

    private void AdvanceTargetThroughReachableWaypoints(RouteGameLogic route, List<PathNode> validWalkNodes, float waypointRadius, ref int targetIdx, ref bool goingForward) {
      if (validWalkNodes == null || validWalkNodes.Count == 0) return;

      int pointCount = route.routePointList.Length;
      float radiusSq = waypointRadius * waypointRadius;
      int visited = 0;

      while (visited < pointCount) {
        Vector3 wpPos = route.routePointList[targetIdx].Position;
        bool reachable = false;
        for (int i = 0; i < validWalkNodes.Count; i++) {
          if (AIUtil.Get2DSquaredDistanceBetweenVector3s(validWalkNodes[i].Position, wpPos) <= radiusSq) {
            reachable = true;
            break;
          }
        }
        if (!reachable) break;

        visited++;
        if (route.routeTransitType == RouteTransitType.OneWay) {
          int nextIdx = targetIdx + (goingForward ? 1 : -1);
          if (nextIdx < 0 || nextIdx >= pointCount) {
            // Final waypoint is reachable this turn — keep it as destination; completion is verified next turn.
            break;
          }
          targetIdx = nextIdx;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else if (route.routeTransitType == RouteTransitType.Circuit) {
          targetIdx = goingForward ? (targetIdx + 1) % pointCount : (targetIdx - 1 + pointCount) % pointCount;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else if (route.routeTransitType == RouteTransitType.PingPong) {
          if (pointCount < 2) break;
          int nextIdx = targetIdx + (goingForward ? 1 : -1);
          if (nextIdx >= pointCount) {
            goingForward = false;
            nextIdx = pointCount - 2;
          } else if (nextIdx < 0) {
            goingForward = true;
            nextIdx = 1;
          }
          targetIdx = nextIdx;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteFollowingForward, new BehaviorVariableValue(goingForward));
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(targetIdx));
        } else {
          break;
        }
      }
    }

    private List<PathNode> FilterReachableNodes(List<PathNode> sampledNodes, Vector3 unitPos, float maxCost, string stayInsideRegionGuid) {
      List<PathNode> valid = new List<PathNode>();
      if (sampledNodes == null) return valid;

      for (int i = 0; i < sampledNodes.Count; i++) {
        PathNode node = sampledNodes[i];
        if (node == null || node.CostToThisNode > maxCost) continue;
        if (AIUtil.Get2DSquaredDistanceBetweenVector3s(node.Position, unitPos) < 1f) continue;
        if (!string.IsNullOrEmpty(stayInsideRegionGuid) && !RegionUtil.PointInRegion(unit.Combat, node.Position, stayInsideRegionGuid)) continue;
        valid.Add(node);
      }

      return valid;
    }

    private List<PathNode> GetValidJumpNodes(Vector3 unitPos, string stayInsideRegionGuid) {
      List<PathNode> valid = new List<PathNode>();
      Mech mech = unit as Mech;
      if (mech == null || mech.WorkingJumpjets <= 0 || unit.JumpPathing == null) {
        return valid;
      }

      // Query jump candidates against WalkingGrid terrain costs, matching GenerateJumpMoveCandidatesNode.
      unit.Pathing.SetWalking();
      List<PathNode> sampledJumpNodes = unit.JumpPathing.GetSampledPathNodes();
      if (sampledJumpNodes == null || sampledJumpNodes.Count == 0) {
        return valid;
      }

      float acceptableHeat = AIUtil.GetAcceptableHeatLevelForMech(mech);
      for (int i = 0; i < sampledJumpNodes.Count; i++) {
        PathNode node = sampledJumpNodes[i];
        if (node == null) continue;
        if (AIUtil.Get2DDistanceBetweenVector3s(node.Position, unitPos) < 1f) continue;
        if ((float)mech.CalcJumpHeat((node.Position - unitPos).magnitude) + (float)mech.CurrentHeat > acceptableHeat) continue;
        if (!string.IsNullOrEmpty(stayInsideRegionGuid) && !RegionUtil.PointInRegion(unit.Combat, node.Position, stayInsideRegionGuid)) continue;
        valid.Add(node);
      }

      return valid;
    }

    private Dictionary<HexPoint3, PathNode> IndexNodesByHex(HexGrid hexGrid, List<PathNode> nodes) {
      Dictionary<HexPoint3, PathNode> map = new Dictionary<HexPoint3, PathNode>(nodes.Count);
      for (int i = 0; i < nodes.Count; i++) {
        PathNode node = nodes[i];
        HexPoint3 hex = hexGrid.GetClosestHexPoint3OnGrid(node.Position);
        if (!map.TryGetValue(hex, out PathNode existing) || node.CostToThisNode < existing.CostToThisNode) {
          map[hex] = node;
        }
      }
      return map;
    }

    private List<DynamicLongRangePathfinder.PointWithCost> ComputeAStarPath(HexGrid hexGrid, Vector3 startPos, Vector3 targetPos, bool useSprint, float waypointRadius) {
      HexPoint3 startHex = hexGrid.GetClosestHexPoint3OnGrid(startPos);
      HexPoint3 goalHex = hexGrid.GetClosestHexPoint3OnGrid(targetPos);
      MoveType moveType = useSprint ? MoveType.Sprinting : MoveType.Walking;

      List<DynamicLongRangePathfinder.PointWithCost> startList = new List<DynamicLongRangePathfinder.PointWithCost>(1) {
        new DynamicLongRangePathfinder.PointWithCost(startHex, 0f, AIUtil.Get2DDistanceBetweenVector3s(startPos, targetPos))
      };

      // First try actor-aware A* so units naturally skirt around blocking mechs in narrow canyons.
      List<DynamicLongRangePathfinder.PointWithCost> path = DynamicLongRangePathfinder.FindPath(startList, goalHex, unit, moveType, waypointRadius, true);
      if (path == null || path.Count == 0) {
        // Retry ignoring actors so a friendly lance-mate filling a choke point doesn't cause complete path failure.
        path = DynamicLongRangePathfinder.FindPath(startList, goalHex, unit, moveType, waypointRadius, false);
      }

      if (useSprint) {
        unit.Pathing.SetSprinting();
      } else {
        unit.Pathing.SetWalking();
      }

      return path;
    }

    private void FindFurthestReachableOnPath(List<DynamicLongRangePathfinder.PointWithCost> aStarPath, Dictionary<HexPoint3, PathNode> walkByHex, out PathNode bestNode, out int bestPathIdx) {
      bestNode = null;
      bestPathIdx = -1;

      for (int i = aStarPath.Count - 1; i >= 0; i--) {
        if (walkByHex.TryGetValue(aStarPath[i].point, out PathNode candidate)) {
          bestNode = candidate;
          bestPathIdx = i;
          return;
        }
      }
    }

    private void FindFurthestJumpOnPath(HexGrid hexGrid, List<DynamicLongRangePathfinder.PointWithCost> aStarPath, Dictionary<HexPoint3, PathNode> jumpByHex, List<PathNode> validJumpNodes, out PathNode bestNode, out int bestPathIdx) {
      bestNode = null;
      bestPathIdx = -1;

      // Exact hex match along the A* path first.
      for (int i = aStarPath.Count - 1; i >= 0; i--) {
        if (jumpByHex.TryGetValue(aStarPath[i].point, out PathNode candidate)) {
          bestNode = candidate;
          bestPathIdx = i;
          return;
        }
      }

      // If the exact A* hex is occupied or slightly offset, allow landing within 1 hex (~28 m) of an A* point.
      const float nearHexSq = 28f * 28f;
      for (int i = aStarPath.Count - 1; i >= 0; i--) {
        Vector3 pathWorld = DynamicLongRangePathfinder.HexPoint3ToWorldPoint(aStarPath[i].point, hexGrid);
        PathNode closest = null;
        float closestDistSq = nearHexSq;
        for (int j = 0; j < validJumpNodes.Count; j++) {
          float distSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(validJumpNodes[j].Position, pathWorld);
          if (distSq <= closestDistSq) {
            closestDistSq = distSq;
            closest = validJumpNodes[j];
          }
        }
        if (closest != null) {
          bestNode = closest;
          bestPathIdx = i;
          return;
        }
      }
    }

    private Vector3 ComputePathLookAt(HexGrid hexGrid, List<DynamicLongRangePathfinder.PointWithCost> aStarPath, int pathIdx, Vector3 destPos, Vector3 targetPos, Vector3 unitPos) {
      Vector3 lookAt = targetPos;
      if (pathIdx >= 0 && pathIdx + 1 < aStarPath.Count) {
        Vector3 nextStep = DynamicLongRangePathfinder.HexPoint3ToWorldPoint(aStarPath[pathIdx + 1].point, hexGrid);
        nextStep.y = destPos.y;
        lookAt = nextStep;
      }
      return EnsureValidLookAt(destPos, lookAt, unitPos);
    }

    private Vector3 EnsureValidLookAt(Vector3 destPos, Vector3 desiredLookAt, Vector3 unitPos) {
      Vector3 flatDelta = new Vector3(desiredLookAt.x - destPos.x, 0f, desiredLookAt.z - destPos.z);
      if (flatDelta.sqrMagnitude >= 1f) {
        return new Vector3(desiredLookAt.x, destPos.y, desiredLookAt.z);
      }

      Vector3 moveDir = new Vector3(destPos.x - unitPos.x, 0f, destPos.z - unitPos.z);
      if (moveDir.sqrMagnitude >= 1f) {
        return destPos + moveDir;
      }

      return destPos + Vector3.forward;
    }

    private BehaviorTreeResults CreateMoveOrder(Vector3 destPos, Vector3 lookAt, bool isSprinting, bool isJumping) {
      BehaviorTreeResults result = new BehaviorTreeResults(BehaviorNodeState.Success);
      result.orderInfo = new MovementOrderInfo(destPos, lookAt) {
        IsSprinting = isSprinting,
        IsJumping = isJumping
      };
      result.debugOrderString = $"{name}: dest:{destPos} sprint:{isSprinting} jump:{isJumping}";
      return result;
    }

    private PathNode FindBestProgressNode(List<PathNode> nodes, Vector3 unitPos, Vector3 targetPos, float maxDistSq) {
      PathNode bestNode = null;
      float bestDistSq = maxDistSq;

      for (int i = 0; i < nodes.Count; i++) {
        PathNode node = nodes[i];
        float distSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(node.Position, targetPos);
        if (distSq < bestDistSq) {
          bestDistSq = distSq;
          bestNode = node;
        }
      }

      return bestNode;
    }

    private PathNode FindSkirtNode(List<PathNode> nodes, Vector3 unitPos, Vector3 targetPos, float minAlignment) {
      Vector2 toTarget = new Vector2(targetPos.x - unitPos.x, targetPos.z - unitPos.z);
      if (toTarget.sqrMagnitude <= 1f) return null;
      toTarget.Normalize();

      PathNode bestNode = null;
      float bestScore = float.MinValue;

      for (int i = 0; i < nodes.Count; i++) {
        PathNode node = nodes[i];
        Vector2 step = new Vector2(node.Position.x - unitPos.x, node.Position.z - unitPos.z);
        float stepDist = step.magnitude;
        if (stepDist < 12f) continue;

        float alignment = Vector2.Dot(step / stepDist, toTarget);
        if (alignment < minAlignment) continue;

        float score = stepDist * (1.25f + alignment);
        if (score > bestScore) {
          bestScore = score;
          bestNode = node;
        }
      }

      return bestNode;
    }

    private bool DidUnitAttackRecently(AbstractActor attacker) {
      if (attacker == null || unit.LastTargetedPhaseNumberByAttackerGUID == null) return false;
      if (!unit.LastTargetedPhaseNumberByAttackerGUID.TryGetValue(attacker.GUID, out int lastPhase)) return false;
      int threshold = tree.GetBehaviorVariableValue(BehaviorVariableName.Int_RecentTargetThresholdPhases)?.IntVal ?? 5;
      return unit.Combat.TurnDirector.TotalElapsedPhases - lastPhase <= threshold;
    }

    private Vector3 ChooseCombatOrPathLookAt(Vector3 destPos, Vector3 defaultLookAt, bool isSprinting) {
      if (isSprinting || unit.Combat == null || unit.team == null) {
        return defaultLookAt;
      }

      float maxWeaponRange = 0f;
      if (unit.Weapons != null) {
        for (int i = 0; i < unit.Weapons.Count; i++) {
          Weapon w = unit.Weapons[i];
          if (w != null && w.CanFire && w.MaxRange > maxWeaponRange) {
            maxWeaponRange = w.MaxRange;
          }
        }
      }
      if (maxWeaponRange <= 0f) {
        return defaultLookAt;
      }

      float engageRangeSq = (maxWeaponRange + 90f) * (maxWeaponRange + 90f);
      AbstractActor bestRecentAttacker = null;
      float bestRecentDistSq = float.MaxValue;
      AbstractActor bestVisibleHostile = null;
      float bestVisibleDistSq = float.MaxValue;

      for (int i = 0; i < unit.Combat.AllActors.Count; i++) {
        AbstractActor candidate = unit.Combat.AllActors[i];
        if (candidate == null || candidate.IsDead || candidate.team == null) continue;
        if (!unit.Combat.HostilityMatrix.IsEnemy(unit.team.GUID, candidate.team.GUID)) continue;

        VisibilityLevel teamVis = unit.team.VisibilityToTarget(candidate);
        if (teamVis == VisibilityLevel.None) continue;

        float distSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(destPos, candidate.CurrentPosition);
        if (DidUnitAttackRecently(candidate) && distSq < bestRecentDistSq) {
          bestRecentDistSq = distSq;
          bestRecentAttacker = candidate;
        }
        if (distSq <= engageRangeSq && (teamVis >= VisibilityLevel.LOSFull || candidate.IsSensorLocked) && distSq < bestVisibleDistSq) {
          bestVisibleDistSq = distSq;
          bestVisibleHostile = candidate;
        }
      }

      AbstractActor lookTarget = bestRecentAttacker ?? bestVisibleHostile;
      if (lookTarget != null) {
        return EnsureValidLookAt(destPos, lookTarget.CurrentPosition, unit.CurrentPosition);
      }

      return defaultLookAt;
    }

    private bool HasActionableHostileInRange() {
      CombatGameState combat = unit.Combat;
      if (combat == null || unit.team == null) return false;

      bool wasAttackedRecently = tree.WasUnitTargetedRecently(unit);
      float maxDirectWeaponRange = 0f;
      float maxIndirectWeaponRange = 0f;
      if (unit.Weapons != null) {
        for (int i = 0; i < unit.Weapons.Count; i++) {
          Weapon w = unit.Weapons[i];
          if (w == null || !w.CanFire) continue;
          if (w.MaxRange > maxDirectWeaponRange) {
            maxDirectWeaponRange = w.MaxRange;
          }
          if (w.IndirectFireCapable && w.MaxRange > maxIndirectWeaponRange) {
            maxIndirectWeaponRange = w.MaxRange;
          }
        }
      }

      float walkDist = unit.MaxWalkDistance;
      float directThresholdSq = maxDirectWeaponRange > 0f ? (maxDirectWeaponRange + walkDist) * (maxDirectWeaponRange + walkDist) : 0f;
      float indirectThresholdSq = maxIndirectWeaponRange > 0f ? (maxIndirectWeaponRange + walkDist) * (maxIndirectWeaponRange + walkDist) : 0f;
      float closeThresholdSq = CLOSE_CONTACT_WALK_RANGE * CLOSE_CONTACT_WALK_RANGE;

      for (int i = 0; i < combat.AllActors.Count; i++) {
        AbstractActor candidate = combat.AllActors[i];
        if (candidate == null || candidate.IsDead || candidate.team == null) continue;
        if (!combat.HostilityMatrix.IsEnemy(unit.team.GUID, candidate.team.GUID)) continue;

        VisibilityLevel teamVis = unit.team.VisibilityToTarget(candidate);
        if (teamVis == VisibilityLevel.None) continue;

        Vector3 delta = candidate.CurrentPosition - unit.CurrentPosition;
        delta.y = 0f;
        float distSq = delta.sqrMagnitude;

        // If this unit was attacked recently, drop out of sprint whenever a hostile is within
        // weapon + walk range (even if not yet in starting-hex LOS) so it can return fire on the move.
        if (wasAttackedRecently && directThresholdSq > 0f && distSq <= directThresholdSq) {
          return true;
        }

        // Close-contact hostile around the corner: drop to walk even if only on sensors.
        if (distSq <= closeThresholdSq) {
          return true;
        }

        // Direct LOS from this unit within direct weapon + walk range.
        if (directThresholdSq > 0f && distSq <= directThresholdSq && unit.VisibilityToTargetUnit(candidate) >= VisibilityLevel.LOSFull) {
          return true;
        }

        // Indirect-fire weapon (LRM/mortar) with a team-spotted or sensor-locked target in range.
        if (indirectThresholdSq > 0f && distSq <= indirectThresholdSq && (teamVis >= VisibilityLevel.LOSFull || candidate.IsSensorLocked)) {
          return true;
        }
      }

      return false;
    }
  }
}
