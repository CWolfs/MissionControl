using BattleTech;
using BattleTech.Data;

using Harmony;

using UnityEngine;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(RegionGameLogic), "EncounterResume")]
  public static class RegionGameLogicEncounterResumePatch {
    static void Prefix(RegionGameLogic __instance) {
      if (__instance != null && __instance.TryGetSavedReposition(out Vector3 savedPos)) {
        Main.LogDebug($"[RegionGameLogicEncounterResumePatch] Restoring moved Region '{__instance.name}' ({__instance.encounterObjectGuid}) to ({savedPos.x:F1}, {savedPos.y:F1}, {savedPos.z:F1}).");
        __instance.RepositionTo(savedPos, updateActors: false, persistTag: false);
      }
    }
  }
}
