using UnityEngine;

using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;

using BattleTech;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public abstract class SpawnLogic : SceneManipulationLogic {

    private int ADJACENT_NODE_LIMITED = 20;
    private HashSet<Vector3> checkedAdjacentPoints = new HashSet<Vector3>();
    private int BAILOUT_MAX = 2;
    private int bailoutCount = 0;
    private Vector3 originalOrigin = Vector3.zero;

    public SpawnLogic(EncounterRules encounterRules) : base(encounterRules) { }

    protected bool IsSpawnValid(GameObject spawnPoint, GameObject checkTarget) {
      return IsSpawnValid(spawnPoint, checkTarget.transform.position.GetClosestHexLerpedPointOnGrid());
    }

    public Vector3 GetClosestValidPathFindingHex(GameObject originGo, Vector3 origin, string identifier, int radius = 3) {
      return GetClosestValidPathFindingHex(originGo, origin, identifier, Vector3.zero, radius);
    }

    public Vector3 GetClosestValidPathFindingHex(GameObject originGo, Vector3 origin, string identifier, Vector3 pathfindingTarget, int radius = 3) {
      TryGetClosestValidPathFindingHex(originGo, origin, identifier, pathfindingTarget, out Vector3 validPosition, radius);
      return validPosition;
    }

    public bool TryGetClosestValidPathFindingHex(GameObject originGo, Vector3 origin, string identifier, Vector3 pathfindingTarget, out Vector3 validPosition, int radius = 3) {
      return TryGetClosestValidPathFindingHex(originGo, origin, identifier, pathfindingTarget, out validPosition, out _, radius);
    }

    public bool TryGetClosestValidPathFindingHex(GameObject originGo, Vector3 origin, string identifier, Vector3 pathfindingTarget, out Vector3 validPosition, out bool usedOriginalTarget, int radius = 3) {
      Main.LogDebug($"[GetClosestValidPathFindingHex] About to process with origin '{origin}'");
      if (originalOrigin == Vector3.zero) originalOrigin = origin;

      // If no valid pathfinds can be made then the pathfind target or origin might be bad
      // Get a new point for both relatively close to the original points to test against and try again.
      if (radius > 12) {
        if (bailoutCount >= BAILOUT_MAX) {
          validPosition = originalOrigin.GetClosestHexLerpedPointOnGrid();
          usedOriginalTarget = false;
          Main.LogDebugWarning($"[GetClosestValidPathFindingHex] No valid points found. Returning original origin with fixed height of '{validPosition}'");
          checkedAdjacentPoints.Clear();
          bailoutCount = 0;
          originalOrigin = Vector3.zero;
          return false;
        } else {
          bailoutCount++;
          Main.LogDebugWarning($"[GetClosestValidPathFindingHex] No valid points found. Casting net out to another location'");
          radius = 3;
          // Clear previous-target reachability rejections because the pathfinding target is changing
          checkedAdjacentPoints.Clear();

          Vector3 effectiveTarget = (pathfindingTarget == Vector3.zero && EncounterRules.SpawnerPlayerLanceGo != null)
            ? EncounterRules.SpawnerPlayerLanceGo.transform.position.GetClosestHexLerpedPointOnGrid()
            : pathfindingTarget;
          Vector3 randomPositionFromBadPathfindTarget = SceneUtils.GetRandomPositionWithinBounds(effectiveTarget, 96);
          Main.LogDebugWarning($"[GetClosestValidPathFindingHex] New location to test for pathfind target is '{randomPositionFromBadPathfindTarget}'");

          pathfindingTarget = randomPositionFromBadPathfindTarget;
        }
      }

      Vector3 validOrigin = PathfindFromPointToSpawn(originGo, origin, radius, identifier, pathfindingTarget, out bool abortedBadTarget);

      if (validOrigin == Vector3.zero) {
        int nextRadius = abortedBadTarget ? 100 : (radius * 2);
        Main.LogDebugWarning($"[GetClosestValidPathFindingHex] No valid points found. Expanding search radius from radius '{radius}' to '{nextRadius}'");
        bool found = TryGetClosestValidPathFindingHex(originGo, origin, identifier, pathfindingTarget, out validPosition, out usedOriginalTarget, nextRadius);
        checkedAdjacentPoints.Clear();
        return found;
      }

      Main.LogDebug($"[GetClosestValidPathFindingHex] Returning final point '{validOrigin}'");
      usedOriginalTarget = (bailoutCount == 0);
      checkedAdjacentPoints.Clear();
      bailoutCount = 0;
      originalOrigin = Vector3.zero;
      validPosition = validOrigin;
      return true;
    }

    private Vector3 PathfindFromPointToSpawn(GameObject originGo, Vector3 origin, int radius, string identifier, Vector3 pathfindingTarget, out bool abortedBadTarget) {
      abortedBadTarget = false;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
      Vector3 originOnGrid = origin.GetClosestHexLerpedPointOnGrid();

      // TODO: If the SpawnerPlayerLanceGo's closest hex point is in an inaccessible location - this will cause infinite loading issues
      // TODO: Need to find a reliably accessible location (hard to do in a proc-genned setup)
      Vector3 pathfindingPoint = (pathfindingTarget == Vector3.zero) ?
        EncounterRules.SpawnerPlayerLanceGo.transform.position.GetClosestHexLerpedPointOnGrid()
      : pathfindingTarget.GetClosestHexLerpedPointOnGrid();

      Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Using pathfinding point '{pathfindingPoint}'");

      if (!PathFinderManager.Instance.IsSpawnValid(originGo, originOnGrid, pathfindingPoint, UnitType.Mech, identifier)) {
        List<Vector3> adjacentPointsOnGrid = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(originOnGrid, radius);
        Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Adjacent point count is '{adjacentPointsOnGrid.Count}'");

        List<Vector3> candidates = new List<Vector3>(adjacentPointsOnGrid.Count);
        for (int i = 0; i < adjacentPointsOnGrid.Count; i++) {
          Vector3 point = adjacentPointsOnGrid[i];
          if (checkedAdjacentPoints.Contains(point)) continue;
          if (!encounterLayerData.IsInEncounterBounds(point)) continue;
          candidates.Add(point);
        }

        Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Removed already checked points & out of bounds points. Adjacent point count is now '{candidates.Count}'");

        candidates.Shuffle();

        int count = 0;
        for (int i = 0; i < candidates.Count; i++) {
          if (count > ADJACENT_NODE_LIMITED) {
            Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Adjacent point count limited exceeded (random selection of {ADJACENT_NODE_LIMITED} / {candidates.Count}). Bailing.");
            break;
          }

          Vector3 point = candidates[i];
          Vector3 validPoint = point.GetClosestHexLerpedPointOnGrid();
          checkedAdjacentPoints.Add(point);

          if (validPoint.IsTooCloseToAnotherSpawn(originGo)) continue;
          if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, validPoint)) continue;

          Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Testing an adjacent point of '{validPoint}'");
          if (PathFinderManager.Instance.IsSpawnValid(originGo, validPoint, pathfindingPoint, UnitType.Mech, identifier)) {
            return validPoint;
          }

          bool isBadPathfindTest = PathFinderManager.Instance.IsProbablyABadPathfindTest(pathfindingPoint);
          if (isBadPathfindTest) {
            Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Estimated this is a bad pathfind setup so trying something new.");
            abortedBadTarget = true;
            break;
          }

          count++;
        }

        return Vector3.zero;
      } else {
        Main.LogDebug($"[PathfindFromPointToPlayerSpawn] Spawn has been found valid by pathfinding '{originOnGrid}'");
      }

      return originOnGrid;
    }

    protected bool IsSpawnValid(GameObject spawnPoint, Vector3 checkTargetPosition) {
      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;

      Vector3 spawnPointPosition = spawnPoint.transform.position.GetClosestHexLerpedPointOnGrid();
      Vector3 checkTarget = checkTargetPosition.GetClosestHexLerpedPointOnGrid();

      if (!PathFinderManager.Instance.IsSpawnValid(spawnPoint, spawnPointPosition, checkTarget, UnitType.Mech, spawnPoint.name)) {
        Main.LogDebug($"[IsSpawnValid] [Spawn point {spawnPoint.name}] Spawn path at '{spawnPointPosition}' to check target ({checkTarget}) is blocked. Select a new spawn point");
        return false;
      }

      return true;
    }
  }
}