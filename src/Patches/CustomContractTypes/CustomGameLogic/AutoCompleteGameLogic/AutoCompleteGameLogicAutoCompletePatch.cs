using System;

using Harmony;

using BattleTech;
using BattleTech.Framework;

using MissionControl.EncounterNodes.CombatStates;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(AutoCompleteGameLogic), "AutoComplete")]
  public static class AutoCompleteGameLogicAutoCompletePatch {
    static bool Prefix(AutoCompleteGameLogic __instance) {
      if (__instance == null) return true;

      if (__instance is MissionControlAutoCompleteGameLogic mcAutoComplete) {
        if (mcAutoComplete.HasFired) {
          Main.LogDebug($"[AutoCompleteGameLogicAutoCompletePatch] Autocomplete '{__instance.name}' has already fired. Ignoring repeat trigger.");
          return false;
        }
        mcAutoComplete.HasFired = true;
      }

      bool wantsDialogueOverride =
        __instance.overrideDialogueWhenAutoComplete &&
        !string.Equals(__instance.overrideAutoCompleteDialogueId, AutoCompleteGameLogic.NO_DIALOGUE, StringComparison.OrdinalIgnoreCase);

      if (wantsDialogueOverride) {
        DialogueGameLogic missionSuccessDialogue = __instance.Combat?.ItemRegistry?.GetItemByGUID<DialogueGameLogic>(DialogueGameLogic.missionSuccessDialogueGuid);
        if (missionSuccessDialogue == null) {
          Main.Logger.LogWarning(
            $"[AutoCompleteGameLogicAutoCompletePatch] Autocomplete '{__instance.name}' ({__instance.encounterObjectGuid}) requested dialogue override, " +
            $"but no mission success dialogue ({DialogueGameLogic.missionSuccessDialogueGuid}) is registered in combat. Disabling dialogue override to avoid a null reference."
          );
          __instance.overrideDialogueWhenAutoComplete = false;
        }
      }

      return true;
    }
  }
}
