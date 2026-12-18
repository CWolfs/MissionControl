using System;
using System.Collections.Generic;

using Harmony;
using Localize;
using UnityEngine;

using BattleTech;
using BattleTech.Designed;
using BattleTech.Framework;

using MissionControl.Data;
using MissionControl.EncounterNodes.Objectives;

namespace MissionControl.EncounterNodes.Objectives {
  /*
    Attached to a DestroyXUnitsObjective when CountMode == "AllMatchingUnits".
    Dynamically tracks all spawned units/buildings matching requiredTagsOnUnit so multi-wave,
    random-lane, Extended Lance, and understrength lance encounters all require wiping every
    matching target without hardcoding a unit count.

    Optionally gates completion on an Encounter-scoped integer stat (RequireEncounterStatKey ==
    RequireEncounterStatValue) so delayed reinforcement waves must arrive before the objective
    can succeed.
  */
  public class DestroyXUnitsAllMatchingLink : MonoBehaviour {
    public string RequireEncounterStatKey = "";
    public int RequireEncounterStatValue = 1;

    public bool HasRequiredStat => !string.IsNullOrWhiteSpace(RequireEncounterStatKey);

    public bool IsRequiredStatMet() {
      if (!HasRequiredStat) return true;

      StatCollection stats = StatsUtils.GetStats(Scope.Encounter);
      if (stats == null || !stats.ContainsStatistic(RequireEncounterStatKey)) return false;

      Statistic stat = stats.GetStatistic(RequireEncounterStatKey);
      if (stat == null) return false;

      if (stat.ValueType() == typeof(int)) {
        return stat.Value<int>() == RequireEncounterStatValue;
      }

      if (int.TryParse(stat.CurrentValue?.ToString(), out int parsedValue)) {
        return parsedValue == RequireEncounterStatValue;
      }

      return false;
    }
  }
}

namespace MissionControl.Patches {
  public static class DestroyXUnitsAllMatchingHelper {
    public static void RefreshActiveObjectives(CombatGameState combat, string filterStatKey = null) {
      if (combat == null || combat.IsLoadingFromSave) return;

      EncounterLayerData layerData = combat.EncounterLayerData ?? MissionControl.Instance.EncounterLayerData;
      if (layerData == null) return;

      DestroyXUnitsObjective[] objectives = layerData.GetComponentsInChildren<DestroyXUnitsObjective>();
      if (objectives == null || objectives.Length == 0) return;

      bool hasFilter = !string.IsNullOrWhiteSpace(filterStatKey);
      for (int i = 0; i < objectives.Length; i++) {
        DestroyXUnitsObjective objective = objectives[i];
        if (objective == null || objective.IsComplete || objective.IsState(EncounterObjectStatus.Finished)) continue;

        DestroyXUnitsAllMatchingLink link = objective.GetComponent<DestroyXUnitsAllMatchingLink>();
        if (link == null) continue;

        if (hasFilter && !string.Equals(link.RequireEncounterStatKey, filterStatKey, StringComparison.Ordinal)) {
          continue;
        }

        objective.QueueCheckObjective();
      }
    }
  }

  [HarmonyPatch(typeof(DestroyXUnitsObjective), "UpdateCounts")]
  public static class DestroyXUnitsObjectiveUpdateCountsPatch {
    public static void Postfix(DestroyXUnitsObjective __instance) {
      if (__instance == null || __instance.IsComplete) return;

      DestroyXUnitsAllMatchingLink link = __instance.GetComponent<DestroyXUnitsAllMatchingLink>();
      if (link == null) return;

      List<ICombatant> targetUnits = __instance.GetTargetUnits();
      __instance.numberOfUnitsToKill = targetUnits?.Count ?? 0;
    }
  }

  [HarmonyPatch(typeof(DestroyXUnitsObjective), "CheckForSuccess")]
  public static class DestroyXUnitsObjectiveCheckForSuccessPatch {
    public static void Postfix(DestroyXUnitsObjective __instance, ref bool __result) {
      if (!__result || __instance == null) return;

      DestroyXUnitsAllMatchingLink link = __instance.GetComponent<DestroyXUnitsAllMatchingLink>();
      if (link == null) return;

      List<ICombatant> targetUnits = __instance.GetTargetUnits();
      int totalTargets = targetUnits?.Count ?? 0;
      if (totalTargets <= 0 || __instance.killedUnitsSoFar < totalTargets || !link.IsRequiredStatMet()) {
        __result = false;
      }
    }
  }

  [HarmonyPatch(typeof(DestroyXUnitsObjective), "GetProgressText")]
  public static class DestroyXUnitsObjectiveGetProgressTextPatch {
    public static void Postfix(DestroyXUnitsObjective __instance, ref Text __result) {
      if (__instance == null || __instance.IsComplete) return;

      DestroyXUnitsAllMatchingLink link = __instance.GetComponent<DestroyXUnitsAllMatchingLink>();
      if (link == null) return;

      if (__instance.numberOfUnitsToKill <= 0) {
        __result = Text.Empty;
        return;
      }

      if (!link.IsRequiredStatMet() && __instance.killedUnitsSoFar >= __instance.numberOfUnitsToKill) {
        __result = new Text("Awaiting reinforcements");
      }
    }
  }
}
