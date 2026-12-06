using System.Collections.Generic;
using UnityEngine;

using BattleTech;

namespace MissionControl.AI {
  /*
    Wraps vanilla MoveAlongRouteNode for BreakthroughAITree:
    - If SetPatrolRoute already set Bool_RouteShouldSprint = true, honours sprinting as configured.
    - If Bool_RouteShouldSprint = false and the unit can sprint, automatically sprints while out of
      actionable combat contact so columns close across empty ground quickly instead of spending
      multiple turns walking behind cover unable to shoot.
    - Drops back to walking as soon as a hostile is either:
        1. In this unit's own direct LOS within direct weapon range + walk distance,
        2. Spotted (team LOS or sensor locked) within an indirect-fire weapon's range + walk distance, or
        3. Sensor-detected within close-contact ambush range (240 m).
    - If vanilla MoveAlongRouteNode returns Failure while the unit still has movement available and
      has not completed its route (e.g. a blocking unit sits on the direct long-range path through a
      choke point), falls back to a greedy step over the already-built sampled pathing grid to skirt
      around the blocker and keep making progress toward the next waypoint.
    - Always restores the unit-local Bool_RouteShouldSprint variable in a finally block so state
      never leaks across turns or save/load.
  */
  public class BreakthroughMoveAlongRouteNode : LeafBehaviorNode {
    private const float CLOSE_CONTACT_WALK_RANGE = 240f;

    private readonly MoveAlongRouteNode innerMoveAlongRoute;

    public BreakthroughMoveAlongRouteNode(string name, BehaviorTree tree, AbstractActor unit) : base(name, tree, unit) {
      innerMoveAlongRoute = new MoveAlongRouteNode(name + "_inner", tree, unit);
    }

    public override BehaviorTreeResults Tick() {
      if (unit == null || tree == null) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      BehaviorVariableValue effectiveSprint = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteShouldSprint);
      bool configuredSprint = effectiveSprint != null && effectiveSprint.BoolVal;
      bool autoSprint = !configuredSprint && unit.CanSprint && !HasActionableHostileInRange();
      bool useSprint = (configuredSprint || autoSprint) && unit.CanSprint;

      BehaviorTreeResults result;
      if (!autoSprint) {
        result = innerMoveAlongRoute.Tick();
      } else {
        BehaviorVariableValue previousLocal = tree.unitBehaviorVariables.GetVariable(BehaviorVariableName.Bool_RouteShouldSprint);
        try {
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteShouldSprint, new BehaviorVariableValue(true));
          result = innerMoveAlongRoute.Tick();
        } finally {
          if (previousLocal != null) {
            tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteShouldSprint, previousLocal);
          } else {
            tree.unitBehaviorVariables.RemoveVariable(BehaviorVariableName.Bool_RouteShouldSprint);
          }
        }
      }

      if (result != null && result.nodeState == BehaviorNodeState.Failure && !unit.HasMovedThisRound) {
        BehaviorVariableValue completedLocal = tree.unitBehaviorVariables.GetVariable(BehaviorVariableName.Bool_RouteCompleted);
        if (completedLocal == null || !completedLocal.BoolVal) {
          BehaviorTreeResults fallback = TryGreedyAdvanceTowardRoute(useSprint);
          if (fallback != null) {
            return fallback;
          }
        }
      }

      return result ?? new BehaviorTreeResults(BehaviorNodeState.Failure);
    }

    private BehaviorTreeResults TryGreedyAdvanceTowardRoute(bool isSprinting) {
      if (unit.Pathing == null || unit.Pathing.CurrentGrid == null || !unit.Pathing.ArePathGridsComplete) {
        return null;
      }

      BehaviorVariableValue routeGuidVar = tree.GetBehaviorVariableValue(BehaviorVariableName.String_RouteGUID);
      if (routeGuidVar == null || string.IsNullOrEmpty(routeGuidVar.StringVal)) {
        return null;
      }

      RouteGameLogic route = RoutingUtil.FindRouteByGUID(tree, routeGuidVar.StringVal);
      if (route == null || route.routePointList == null || route.routePointList.Length == 0) {
        return null;
      }

      int pointCount = route.routePointList.Length;
      int targetIdx = tree.GetBehaviorVariableValue(BehaviorVariableName.Int_RouteTargetPoint)?.IntVal ?? 0;
      if (targetIdx < 0) targetIdx = 0;
      if (targetIdx >= pointCount) targetIdx = pointCount - 1;

      bool goingForward = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteFollowingForward)?.BoolVal ?? true;
      float waypointRadius = tree.GetBehaviorVariableValue(BehaviorVariableName.Float_RouteWaypointRadius)?.FloatVal ?? 48f;

      // Advance past waypoints already reached if we are sitting within waypointRadius.
      Vector3 unitPos = unit.CurrentPosition;
      int visitedWaypoints = 0;
      while (visitedWaypoints < pointCount && AIUtil.Get2DDistanceBetweenVector3s(unitPos, route.routePointList[targetIdx].Position) <= waypointRadius) {
        visitedWaypoints++;
        if (route.routeTransitType == RouteTransitType.OneWay) {
          int nextIdx = targetIdx + (goingForward ? 1 : -1);
          if (nextIdx < 0 || nextIdx >= pointCount) {
            tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Bool_RouteCompleted, new BehaviorVariableValue(true));
            return null;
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

      Vector3 targetPos = route.routePointList[targetIdx].Position;
      float currentDistSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(unitPos, targetPos);

      float throttle = tree.GetBehaviorVariableValue(BehaviorVariableName.Float_PatrolRouteThrottlePercentage)?.FloatVal ?? 100f;
      float maxCost = unit.Pathing.MaxCost * throttle / 100f;
      string stayInsideRegionGuid = RegionUtil.StayInsideRegionGUID(unit);

      List<PathNode> nodes = unit.Pathing.CurrentGrid.GetSampledPathNodes();
      if (nodes == null || nodes.Count == 0) {
        return null;
      }

      PathNode bestNode = null;
      float bestDistSq = currentDistSq - 1f; // require strict progress closer to the waypoint

      for (int i = 0; i < nodes.Count; i++) {
        PathNode node = nodes[i];
        if (node == null || node.CostToThisNode > maxCost) continue;
        if ((node.Position - unitPos).sqrMagnitude < 1f) continue;
        if (!string.IsNullOrEmpty(stayInsideRegionGuid) && !RegionUtil.PointInRegion(unit.Combat, node.Position, stayInsideRegionGuid)) continue;

        float distSq = AIUtil.Get2DSquaredDistanceBetweenVector3s(node.Position, targetPos);
        if (distSq < bestDistSq) {
          bestDistSq = distSq;
          bestNode = node;
        }
      }

      if (bestNode == null) {
        return null;
      }

      // Do not commit Bool_RouteCompleted before movement executes; the next tick will evaluate completion against observed position.
      Main.LogDebug($"[BreakthroughMoveAlongRouteNode] Fallback step for blocked unit '{unit.DisplayName}' toward waypoint {targetIdx} (sprint={isSprinting})");
      BehaviorTreeResults fallbackResult = new BehaviorTreeResults(BehaviorNodeState.Success);
      fallbackResult.orderInfo = new MovementOrderInfo(bestNode.Position, targetPos) {
        IsSprinting = isSprinting
      };
      fallbackResult.debugOrderString = $"{name}: fallback dest:{bestNode.Position} sprint:{isSprinting}";
      return fallbackResult;
    }

    private bool HasActionableHostileInRange() {
      CombatGameState combat = unit.Combat;
      if (combat == null || unit.team == null) return false;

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
