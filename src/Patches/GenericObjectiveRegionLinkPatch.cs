using UnityEngine;

using Harmony;

using BattleTech;
using BattleTech.Framework;
using BattleTech.UI;

using MissionControl.EncounterNodes.Objectives;

namespace MissionControl.EncounterNodes.Objectives {
  /*
    Optional region link attached to objectives (Generic, DestroyXUnits, DefendXUnits) when
    "RegionGuid" is provided in JSONC. Attaches the region on ContractInitialize (for map
    highlighting / region flag), resolves GetBeaconPosition to the region's position, and
    provides an OnClick camera fallback when markUnitsWith != None has no detected target units yet
    (e.g. decoy sites or unspotted tagged buildings).
  */
  public class GenericObjectiveRegionLink : MonoBehaviour {
    public string RegionGuid;
  }
}

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(ObjectiveGameLogic), "ContractInitialize")]
  public static class GenericObjectiveContractInitializePatch {
    public static void Postfix(ObjectiveGameLogic __instance) {
      if (__instance == null || __instance.Combat == null || __instance.Combat.IsLoadingFromSave) return;

      GenericObjectiveRegionLink link = __instance.GetComponent<GenericObjectiveRegionLink>();
      if (link == null || string.IsNullOrWhiteSpace(link.RegionGuid)) return;

      RegionGameLogic region = __instance.Combat.ItemRegistry.GetItemByGUID<RegionGameLogic>(link.RegionGuid);
      if (region == null) {
        Main.Logger.LogWarning($"[GenericObjectiveContractInitializePatch] Region '{link.RegionGuid}' not found for Generic objective '{__instance.Name}'.");
        return;
      }

      __instance.transform.position = region.Position;
      RegionRef regionRef = new RegionRef { EncounterObjectGuid = link.RegionGuid };
      __instance.AttachRegionToObjective(regionRef);
    }
  }

  [HarmonyPatch(typeof(ObjectiveGameLogic), "GetBeaconPosition")]
  public static class GenericObjectiveGetBeaconPositionPatch {
    public static void Postfix(ObjectiveGameLogic __instance, ref Vector3 __result) {
      if (__instance == null || __instance.Combat == null) return;

      GenericObjectiveRegionLink link = __instance.GetComponent<GenericObjectiveRegionLink>();
      if (link == null || string.IsNullOrWhiteSpace(link.RegionGuid)) return;

      RegionGameLogic region = __instance.Combat.ItemRegistry.GetItemByGUID<RegionGameLogic>(link.RegionGuid);
      if (region == null) return;

      Vector3 position = region.Position;
      if (__instance.Combat.MapMetaData != null) {
        position.y = __instance.Combat.MapMetaData.GetLerpedHeightAt(position) + ObjectiveGameLogic.BEACON_OFFSET;
      }
      __result = position;
    }
  }

  [HarmonyPatch(typeof(CombatHUDObjectiveItem), "OnClick")]
  public static class ObjectiveItemOnClickRegionFallbackPatch {
    public static void Postfix(CombatHUDObjectiveItem __instance) {
      if (__instance == null || __instance.Objective == null) return;

      ObjectiveGameLogic objective = __instance.Objective;
      if (objective.markUnitsWith == ObjectiveMark.None) return;

      // Vanilla OnClick only pans to GetAverageUnitPosition when markUnitsWith != None and does
      // nothing if no matching units are detected yet (or on decoy sites with 0 tagged units).
      if (objective.GetAverageUnitPosition(true).HasValue) return;

      GenericObjectiveRegionLink link = objective.GetComponent<GenericObjectiveRegionLink>();
      if (link == null || string.IsNullOrWhiteSpace(link.RegionGuid)) return;

      if (CameraControl.Instance != null) {
        CameraControl.Instance.SetMovingToGroundPos(objective.GetBeaconPosition());
      }
    }
  }
}
