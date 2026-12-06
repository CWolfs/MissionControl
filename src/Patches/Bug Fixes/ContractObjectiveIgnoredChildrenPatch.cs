using BattleTech;
using BattleTech.Framework;

using Harmony;

namespace MissionControl.Patches {
  internal static class SecondaryContractObjectiveGuard {
    public static void IgnoreIfAllChildrenIgnored(ContractObjectiveGameLogic contractObjective) {
      if (contractObjective == null || contractObjective.primary || contractObjective.forDisplayPurposesOnly) {
        return;
      }

      if (contractObjective.CurrentObjectiveStatus != ObjectiveStatus.Active) {
        return;
      }

      if (contractObjective.objectiveRefList == null || contractObjective.objectiveRefList.Count == 0) {
        return;
      }

      CombatGameState combat = contractObjective.Combat ?? UnityGameInstance.BattleTechGame?.Combat;
      if (combat?.ItemRegistry == null) {
        return;
      }

      for (int i = 0; i < contractObjective.objectiveRefList.Count; i++) {
        string guid = contractObjective.objectiveRefList[i]?.EncounterObjectGuid;
        if (string.IsNullOrEmpty(guid)) return;

        ObjectiveGameLogic child = combat.ItemRegistry.GetItemByGUID<ObjectiveGameLogic>(guid);
        if (child == null) return;

        if (child.CurrentObjectiveStatus != ObjectiveStatus.Ignored) {
          return;
        }
      }

      Main.LogDebug($"[SecondaryContractObjectiveGuard] Ignoring secondary ContractObjective '{contractObjective.title}' because all {contractObjective.objectiveRefList.Count} linked objective(s) are Ignored.");
      contractObjective.IgnoreObjective();
    }

    public static bool HasIncompletePrimaryContractObjective(CombatGameState combat) {
      EncounterLayerData layerData = combat?.EncounterLayerData ?? MissionControl.Instance.EncounterLayerData;
      ContractObjectiveGameLogic[] contractObjectives = layerData?.contractObjectiveGameLogicList;
      if (contractObjectives == null) return false;

      for (int i = 0; i < contractObjectives.Length; i++) {
        ContractObjectiveGameLogic co = contractObjectives[i];
        if (co != null && co.IsIncompletePrimaryObjectiveForLocalPlayer) {
          return true;
        }
      }

      return false;
    }
  }

  [HarmonyPatch(typeof(EncounterLayerData), "OnEnterActive")]
  public static class EncounterLayerDataOnEnterActiveIgnoreUnusedSecondaryObjectivesPatch {
    public static void Postfix(EncounterLayerData __instance) {
      if (__instance == null) return;

      ContractObjectiveGameLogic[] contractObjectives = __instance.contractObjectiveGameLogicList;
      if (contractObjectives == null) return;

      for (int i = 0; i < contractObjectives.Length; i++) {
        SecondaryContractObjectiveGuard.IgnoreIfAllChildrenIgnored(contractObjectives[i]);
      }
    }
  }

  [HarmonyPatch(typeof(ContractObjectiveGameLogic), "CheckForSuccess")]
  public static class ContractObjectiveGameLogicCheckForSuccessPatch {
    public static void Postfix(ContractObjectiveGameLogic __instance, ref bool __result) {
      if (!__result || __instance == null || __instance.primary || __instance.forDisplayPurposesOnly) {
        return;
      }

      if (__instance.objectiveRefList == null || __instance.objectiveRefList.Count == 0) {
        return;
      }

      CombatGameState combat = __instance.Combat ?? UnityGameInstance.BattleTechGame?.Combat;
      if (combat?.ItemRegistry == null) {
        return;
      }

      int ignoredCount = 0;
      int requiredCount = 0;
      int requiredActuallySucceededCount = 0;
      int requiredPendingMissionSuccessCount = 0;
      int anyActuallySucceededCount = 0;

      for (int i = 0; i < __instance.objectiveRefList.Count; i++) {
        string guid = __instance.objectiveRefList[i]?.EncounterObjectGuid;
        if (string.IsNullOrEmpty(guid)) return;

        ObjectiveGameLogic child = combat.ItemRegistry.GetItemByGUID<ObjectiveGameLogic>(guid);
        if (child == null) return;

        ObjectiveStatus status = child.CurrentObjectiveStatus;
        if (status == ObjectiveStatus.Ignored) {
          ignoredCount++;
        } else if (status == ObjectiveStatus.Succeeded) {
          anyActuallySucceededCount++;
        }

        if (child.IsRequiredForContractObjective) {
          requiredCount++;
          if (status == ObjectiveStatus.Succeeded) {
            requiredActuallySucceededCount++;
          } else if (status != ObjectiveStatus.Ignored && child.completeOnMissionSuccess) {
            requiredPendingMissionSuccessCount++;
          }
        }
      }

      if (ignoredCount == __instance.objectiveRefList.Count) {
        Main.LogDebug($"[ContractObjectiveGameLogicCheckForSuccessPatch] Secondary ContractObjective '{__instance.title}' has all {ignoredCount} linked objective(s) Ignored; marking Ignored instead of Succeeded.");
        __instance.IgnoreObjective();
        __result = false;
        return;
      }

      if (requiredPendingMissionSuccessCount > 0 &&
          SecondaryContractObjectiveGuard.HasIncompletePrimaryContractObjective(combat)) {
        // Prevent FailObjective timers or defend-forever children (completeOnMissionSuccess=true) from prematurely
        // succeeding a secondary ContractObjective while the mission is still in progress.
        __result = false;
        return;
      }

      if (requiredCount == 0 && anyActuallySucceededCount == 0) {
        __result = false;
      }
    }
  }
}
