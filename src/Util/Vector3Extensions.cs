using UnityEngine;

using BattleTech;

public static class Vector3Extensions {
  public static Vector3 Flattened(this Vector3 vector) {
    return new Vector3(vector.x, 0f, vector.z);
  }

  public static float DistanceFlat(this Vector3 origin, Vector3 destination) {
    return Vector3.Distance(origin.Flattened(), destination.Flattened());
  }

  public static Vector3 GetClosestHexLerpedPointOnGrid(this Vector3 origin) {
    CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
    if (combatState == null || combatState.HexGrid == null || combatState.MapMetaData == null) return origin;
    Vector3 originOnGrid = combatState.HexGrid.GetClosestPointOnGrid(origin);
    originOnGrid.y = combatState.MapMetaData.GetLerpedHeightAt(originOnGrid);
    return originOnGrid;
  }

  public static Vector3 GetLerpedHeightAt(this Vector3 origin, bool terrainOnly = false) {
    CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
    origin.y = combatState.MapMetaData.GetLerpedHeightAt(origin, terrainOnly);
    return origin;
  }

  public static bool IsTooCloseToAnotherSpawn(this Vector3 position, GameObject ignoreGo = null) {
    EncounterLayerData encounterLayerData = MissionControl.MissionControl.Instance.EncounterLayerData;
    if (encounterLayerData == null) return false;

    UnitSpawnPointGameLogic[] unitSpawns = MissionControl.PathFinderManager.GetUnitSpawnPointsForOccupancyCheck(encounterLayerData);
    const float minDistSqr = 13f * 13f;

    Transform layerTransform = encounterLayerData.transform;
    for (int i = 0; i < unitSpawns.Length; i++) {
      UnitSpawnPointGameLogic unitSpawn = unitSpawns[i];
      if (unitSpawn == null || !unitSpawn.gameObject.activeInHierarchy || !unitSpawn.transform.IsChildOf(layerTransform)) continue;

      // Guard: Ignore the object that the position originated from
      if ((ignoreGo != null) && (unitSpawn.gameObject == ignoreGo)) {
        continue;
      }

      Vector3 delta = unitSpawn.transform.position - position;
      if (delta.sqrMagnitude < minDistSqr) {
        MissionControl.Main.LogDebug($"[IsTooCloseToAnotherSpawn] Too close to another spawn. Focus target is '{position}' and checked against '{unitSpawn.transform.position}'");
        return true;
      }
    }

    return false;
  }
}