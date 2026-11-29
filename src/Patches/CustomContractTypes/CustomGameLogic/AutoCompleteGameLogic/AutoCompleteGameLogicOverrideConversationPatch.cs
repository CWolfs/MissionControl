using System;

using Harmony;

using BattleTech;
using BattleTech.Framework;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(AutoCompleteGameLogic), "OverrideConversation")]
  public static class AutoCompleteGameLogicOverrideConversationPatch {
    static bool Prefix(AutoCompleteGameLogic __instance, ref bool __result) {
      if (__instance == null) return true;
      if (string.Equals(__instance.overrideAutoCompleteDialogueId, AutoCompleteGameLogic.NO_DIALOGUE, StringComparison.OrdinalIgnoreCase)) {
        return true;
      }

      CombatGameState combat = __instance.Combat;
      if (combat == null) return true;

      string dialogueId = string.IsNullOrEmpty(__instance.overrideAutoCompleteDialogueId)
        ? DialogueGameLogic.autoCompleteDialogueBucketDefId
        : __instance.overrideAutoCompleteDialogueId;

      DialogueGameLogic dialogue = combat.ItemRegistry?.GetItemByGUID<DialogueGameLogic>(dialogueId);
      if (dialogue != null) {
        return true;
      }

      if (combat.DataManager?.DialogBucketDefs != null && combat.DataManager.DialogBucketDefs.Exists(dialogueId)) {
        return true;
      }

      Main.Logger.LogError(
        $"[AutoCompleteGameLogicOverrideConversationPatch] Autocomplete '{__instance.name}' ({__instance.encounterObjectGuid}) " +
        $"could not resolve overrideAutoCompleteDialogueId '{dialogueId}' as a DialogueGameLogic GUID or DialogBucketDef ID. " +
        "Disabling dialogue override to prevent contract initialisation failure."
      );
      __instance.overrideDialogueWhenAutoComplete = false;
      __instance.overrideAutoCompleteDialogueId = AutoCompleteGameLogic.NO_DIALOGUE;
      __result = false;
      return false;
    }
  }
}
