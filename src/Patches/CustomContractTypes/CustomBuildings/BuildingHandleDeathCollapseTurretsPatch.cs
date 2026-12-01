using System.Collections.Generic;

using BattleTech;

using Harmony;

using UnityEngine;

namespace MissionControl.Patches {
  public static class MountedTurretCollapseHelper {
    private const string COLLAPSED_STAT = "MC_CollapsedOnBuildingDeath";
    private const float MIN_ELEVATION_ABOVE_GROUND = 1.5f;
    private const float ROOF_HEIGHT_TOLERANCE = 3.0f;
    private const float RAYCAST_START_OFFSET = 1.5f;
    private const float RAYCAST_MAX_DISTANCE = 4.5f;

    public class MountedTurretCandidate {
      public Turret Turret;
      public Vector3 OriginalPosition;
    }

    public class CollapseContext {
      public string ObstructionGuid;
      public List<MountedTurretCandidate> Candidates = new List<MountedTurretCandidate>();
    }

    public static bool IsCollapsedTurret(Turret turret) {
      return turret != null
        && turret.StatCollection != null
        && turret.StatCollection.ContainsStatistic(COLLAPSED_STAT)
        && turret.StatCollection.GetValue<bool>(COLLAPSED_STAT);
    }

    private static void MarkCollapsedTurret(Turret turret) {
      if (turret == null || turret.StatCollection == null) return;
      if (turret.StatCollection.ContainsStatistic(COLLAPSED_STAT)) {
        turret.StatCollection.Set<bool>(COLLAPSED_STAT, true);
      } else {
        turret.StatCollection.AddStatistic<bool>(COLLAPSED_STAT, true);
      }
    }

    public static CollapseContext CaptureMountedTurretCandidates(BattleTech.Building building) {
      if (building == null || !building.IsFlaggedForDeath || building.HasHandledDeath || building.IsDropship()) {
        return null;
      }

      CombatGameState combat = building.Combat;
      if (combat == null || combat.IsLoadingFromSave || combat.MapMetaData == null) {
        return null;
      }

      ObstructionGameLogic obstruction = ObstructionGameLogic.GetObstructionFromBuilding(building, combat.ItemRegistry);
      string obstructionGuid = obstruction != null
        ? obstruction.encounterObjectGuid
        : ObstructionGameLogic.GetObstructionGuid(building.GUID);

      HashSet<MapEncounterLayerDataCell> occupiedCellSet = null;
      if (obstruction != null && obstruction.occupiedCells != null && obstruction.occupiedCells.Count > 0) {
        occupiedCellSet = new HashSet<MapEncounterLayerDataCell>(obstruction.occupiedCells);
      }

      Collider[] buildingColliders = building.GameRep != null
        ? building.GameRep.GetComponentsInChildren<Collider>(false)
        : null;

      List<AbstractActor> allActors = combat.AllActors;
      if (allActors == null) return null;

      CollapseContext context = new CollapseContext { ObstructionGuid = obstructionGuid };

      for (int i = 0; i < allActors.Count; i++) {
        Turret turret = allActors[i] as Turret;
        if (turret == null || turret.GameRep == null) continue;
        if (IsCollapsedTurret(turret)) continue;

        Vector3 turretPos = turret.GameRep.transform.position;
        float bareTerrainY = combat.MapMetaData.GetLerpedHeightAt(turretPos, terrainOnly: true);
        if (turretPos.y <= bareTerrainY + MIN_ELEVATION_ABOVE_GROUND) continue;

        if (!IsSupportedByBuilding(combat, turret, turretPos, obstructionGuid, occupiedCellSet, buildingColliders)) {
          continue;
        }

        context.Candidates.Add(new MountedTurretCandidate {
          Turret = turret,
          OriginalPosition = turretPos
        });
      }

      return context.Candidates.Count > 0 ? context : null;
    }

    public static void CollapseUnsupportedTurrets(BattleTech.Building building, string attackerGUID, CollapseContext context) {
      if (building == null || !building.HasHandledDeath || context == null || context.Candidates.Count == 0) {
        return;
      }

      CombatGameState combat = building.Combat;
      if (combat == null || combat.IsLoadingFromSave || combat.MapMetaData == null) {
        return;
      }

      string killerGuid = attackerGUID ?? string.Empty;

      for (int i = 0; i < context.Candidates.Count; i++) {
        MountedTurretCandidate candidate = context.Candidates[i];
        Turret turret = candidate.Turret;
        if (turret == null || IsCollapsedTurret(turret)) continue;

        float survivingSurfaceY = GetHighestSurvivingSurfaceY(combat, candidate.OriginalPosition, context.ObstructionGuid);

        // Only collapse if the turret actually lost its supporting surface at its original mounting height
        if (candidate.OriginalPosition.y <= survivingSurfaceY + MIN_ELEVATION_ABOVE_GROUND) continue;

        Main.LogDebug($"[MountedTurretCollapse] Supporting building '{building.DisplayName}' ({building.GUID}) collapsed under turret '{turret.DisplayName}' ({turret.GUID}, HasHandledDeath={turret.HasHandledDeath}, y={candidate.OriginalPosition.y:F1} -> surface={survivingSurfaceY:F1})");

        if (!turret.HasHandledDeath) {
          if (turret.IsFlaggedForDeath) {
            // Preserve an existing pending death (e.g. same-attack direct kill credit); TurretRepresentationHandleDeathCollapsePatch hides and drops it right after death VFX plays
            MarkCollapsedTurret(turret);
            continue;
          }

          turret.FlagForDeath("Supporting Building Destroyed", DeathMethod.CenterTorsoDestruction, DamageType.Weapon, 1, -1, killerGuid, isSilent: false);
          turret.HandleDeath(killerGuid);

          if (!turret.HasHandledDeath) continue;
        }

        MarkCollapsedTurret(turret);
        HideCollapsedTurret(turret, candidate.OriginalPosition, survivingSurfaceY);
      }
    }

    public static void HideCollapsedTurret(Turret turret, Vector3? originalPos, float? dropToY) {
      if (turret == null || !turret.HasHandledDeath) return;

      TurretRepresentation turretRep = turret.GameRep;
      if (turretRep == null) return;

      // Detach tracked persistent VFX (such as deadMechLoop smoke) before stopping so AutoPoolObject
      // keeps ticking and pooled particle renderers are never disabled or orphaned under a hidden root
      if (turretRep.persistentVFXParticles != null && turretRep.persistentVFXParticles.Count > 0) {
        List<string> vfxKeys = new List<string>(turretRep.persistentVFXParticles.Keys);
        for (int i = 0; i < vfxKeys.Count; i++) {
          string key = vfxKeys[i];
          if (turretRep.persistentVFXParticles.TryGetValue(key, out List<ParticleSystem> systems) && systems != null) {
            for (int j = 0; j < systems.Count; j++) {
              ParticleSystem ps = systems[j];
              if (ps == null) continue;
              ps.transform.SetParent(null, true);
              ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
          }
          turretRep.StopManualPersistentVFX(key);
        }
      }

      // Disable turret-owned mesh renderers and colliders without touching any pooled VFX objects
      Renderer[] renderers = turretRep.GetComponentsInChildren<Renderer>(true);
      for (int i = 0; i < renderers.Length; i++) {
        Renderer renderer = renderers[i];
        if (renderer == null || renderer is ParticleSystemRenderer) continue;
        if (renderer.GetComponentInParent<AutoPoolObject>() != null) continue;
        renderer.enabled = false;
      }

      Collider[] colliders = turretRep.GetComponentsInChildren<Collider>(true);
      for (int i = 0; i < colliders.Length; i++) {
        Collider col = colliders[i];
        if (col == null) continue;
        if (col.GetComponentInParent<AutoPoolObject>() != null) continue;
        col.enabled = false;
      }

      if (turretRep.VisibleObject != null) {
        turretRep.VisibleObject.SetActive(false);
      }

      if (dropToY.HasValue) {
        Vector3 anchor = originalPos ?? turretRep.transform.position;
        DropTurretPosition(turret, anchor, dropToY.Value);
      }
    }

    public static void EnforceHiddenAfterVisibilityChange(TurretRepresentation turretRep) {
      if (turretRep == null) return;
      Turret turret = turretRep.parentTurret;
      if (!IsCollapsedTurret(turret) || !turret.HasHandledDeath) return;

      if (turretRep.VisibleObject != null && turretRep.VisibleObject.activeSelf) {
        turretRep.VisibleObject.SetActive(false);
      }
      if (turretRep.mainCollider != null && turretRep.mainCollider.enabled) {
        turretRep.mainCollider.enabled = false;
      }
    }

    private static void DropTurretPosition(Turret turret, Vector3 anchorPos, float dropToY) {
      Vector3 droppedPos = new Vector3(anchorPos.x, dropToY, anchorPos.z);
      turret.CurrentPosition = droppedPos;
      if (turret.GameRep != null) {
        turret.GameRep.transform.position = droppedPos;
        turret.GameRep.SetBlipPositionRotation(droppedPos, turret.GameRep.transform.rotation);
      }
    }

    private static bool IsSupportedByBuilding(
      CombatGameState combat,
      Turret turret,
      Vector3 turretPos,
      string obstructionGuid,
      HashSet<MapEncounterLayerDataCell> occupiedCellSet,
      Collider[] buildingColliders) {
      // 1. Direct match against vanilla's recorded supporting building GUID
      if (!string.IsNullOrEmpty(turret.standingOnBuildingGuid) &&
          ObstructionGameLogic.GuidsMatchObjectOrRep(turret.standingOnBuildingGuid, obstructionGuid)) {
        return true;
      }

      // 2. Cell-level match: check the highest enabled building hit at or below the turret's mounting height
      MapTerrainDataCell terrainCell = combat.MapMetaData.GetCellAt(turretPos);
      MapEncounterLayerDataCell encounterCell = terrainCell != null ? terrainCell.MapEncounterLayerDataCell : null;
      if (encounterCell != null && encounterCell.buildingList != null && encounterCell.buildingList.Count > 0) {
        BuildingRaycastHit highestSupportingHit = null;
        float highestY = float.MinValue;

        for (int i = 0; i < encounterCell.buildingList.Count; i++) {
          BuildingRaycastHit hit = encounterCell.buildingList[i];
          if (hit == null || !hit.enabled) continue;
          if (hit.buildingHeight > turretPos.y + ROOF_HEIGHT_TOLERANCE) continue;
          if (hit.buildingHeight > highestY) {
            highestY = hit.buildingHeight;
            highestSupportingHit = hit;
          }
        }

        if (highestSupportingHit != null) {
          if (ObstructionGameLogic.GuidsMatchObjectOrRep(highestSupportingHit.buildingGuid, obstructionGuid)) {
            return turretPos.y <= highestSupportingHit.buildingHeight + ROOF_HEIGHT_TOLERANCE;
          }
          // Another enabled building owns the top surface directly under this turret
          if (turretPos.y <= highestSupportingHit.buildingHeight + ROOF_HEIGHT_TOLERANCE) {
            return false;
          }
        }
      }

      // 3. Fallback: downward raycast at the turret's exact XZ against this building's own intact colliders
      if (buildingColliders != null && buildingColliders.Length > 0) {
        Ray downRay = new Ray(new Vector3(turretPos.x, turretPos.y + RAYCAST_START_OFFSET, turretPos.z), Vector3.down);
        for (int i = 0; i < buildingColliders.Length; i++) {
          Collider col = buildingColliders[i];
          if (col == null || !col.enabled || col.isTrigger) continue;
          if (col.Raycast(downRay, out RaycastHit hit, RAYCAST_MAX_DISTANCE)) {
            if (turretPos.y >= hit.point.y - 1.0f && turretPos.y <= hit.point.y + ROOF_HEIGHT_TOLERANCE) {
              return true;
            }
          }
        }
      }

      // 4. Final fallback if weapon damage already began collapsing colliders before HandleDeath: exact occupied cell match
      if (occupiedCellSet != null && encounterCell != null && occupiedCellSet.Contains(encounterCell)) {
        return true;
      }

      return false;
    }

    public static float GetHighestSurvivingSurfaceY(CombatGameState combat, Vector3 originalPos, string destroyedObstructionGuid) {
      float surfaceY = combat.MapMetaData.GetLerpedHeightAt(originalPos, terrainOnly: true);

      MapTerrainDataCell terrainCell = combat.MapMetaData.GetCellAt(originalPos);
      MapEncounterLayerDataCell encounterCell = terrainCell != null ? terrainCell.MapEncounterLayerDataCell : null;
      if (encounterCell == null || encounterCell.buildingList == null) {
        return surfaceY;
      }

      // Inspect ALL surviving enabled building hits (including real buildings) below the original mount height
      for (int i = 0; i < encounterCell.buildingList.Count; i++) {
        BuildingRaycastHit hit = encounterCell.buildingList[i];
        if (hit == null || !hit.enabled) continue;
        if (!string.IsNullOrEmpty(destroyedObstructionGuid) &&
            ObstructionGameLogic.GuidsMatchObjectOrRep(hit.buildingGuid, destroyedObstructionGuid)) {
          continue;
        }
        if (hit.buildingHeight <= originalPos.y + MIN_ELEVATION_ABOVE_GROUND && hit.buildingHeight > surfaceY) {
          surfaceY = hit.buildingHeight;
        }
      }

      return surfaceY;
    }
  }

  [HarmonyPatch(typeof(BattleTech.Building), "HandleDeath")]
  public static class BuildingHandleDeathCollapseTurretsPatch {
    static void Prefix(BattleTech.Building __instance, ref MountedTurretCollapseHelper.CollapseContext __state) {
      __state = MountedTurretCollapseHelper.CaptureMountedTurretCandidates(__instance);
    }

    static void Postfix(BattleTech.Building __instance, string attackerGUID, MountedTurretCollapseHelper.CollapseContext __state) {
      MountedTurretCollapseHelper.CollapseUnsupportedTurrets(__instance, attackerGUID, __state);
    }
  }

  [HarmonyPatch(typeof(Turret), "InitGameRep")]
  public static class TurretInitGameRepCollapsePatch {
    static void Postfix(Turret __instance) {
      if (MountedTurretCollapseHelper.IsCollapsedTurret(__instance) && __instance.HasHandledDeath) {
        MountedTurretCollapseHelper.HideCollapsedTurret(__instance, null, null);
      }
    }
  }

  [HarmonyPatch(typeof(TurretRepresentation), "HandleDeath")]
  public static class TurretRepresentationHandleDeathCollapsePatch {
    static void Postfix(TurretRepresentation __instance) {
      Turret turret = __instance?.parentTurret;
      if (MountedTurretCollapseHelper.IsCollapsedTurret(turret) && turret.HasHandledDeath) {
        CombatGameState combat = turret.Combat;
        float? dropToY = null;
        if (combat != null && combat.MapMetaData != null && !combat.IsLoadingFromSave) {
          Vector3 pos = __instance.transform.position;
          float surfaceY = MountedTurretCollapseHelper.GetHighestSurvivingSurfaceY(combat, pos, null);
          if (pos.y > surfaceY + 1.5f) {
            dropToY = surfaceY;
          }
        }
        MountedTurretCollapseHelper.HideCollapsedTurret(turret, null, dropToY);
      }
    }
  }

  [HarmonyPatch(typeof(PilotableActorRepresentation), "OnPlayerVisibilityChanged")]
  public static class PilotableActorRepresentationVisibilityCollapsedTurretPatch {
    static void Postfix(PilotableActorRepresentation __instance) {
      if (__instance is TurretRepresentation turretRep) {
        MountedTurretCollapseHelper.EnforceHiddenAfterVisibilityChange(turretRep);
      }
    }
  }
}
