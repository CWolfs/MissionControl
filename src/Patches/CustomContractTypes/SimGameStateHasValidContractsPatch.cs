using Harmony;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;

using System.Collections.Generic;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(SimGameState), "HasValidContracts")]
  public class SimGameStateHasValidContractsPatch {
    static void Postfix(SimGameState __instance, object diffRange, Dictionary<int, List<ContractOverride>> potentialContracts, ref bool __result) {
      MissionControl.Instance.PotentialContracts = potentialContracts;

      WeightedList<MapAndEncounters> playableMaps = MissionControl.Instance.PlayableMaps;
      MissionControl.Instance.PlayableMaps = null;

      if (!__result || !ContractTypeExclusions.HasActiveExclusions() || playableMaps == null) return;

      if (!SimGameStateFilterActiveMapsPatch.HasAnyDeterministicMapContractPair(__instance, MissionControl.Instance.System, playableMaps, potentialContracts)) {
        object minDiff = diffRange != null ? Traverse.Create(diffRange).Field("MinDifficultyClamped").GetValue() : "?";
        object maxDiff = diffRange != null ? Traverse.Create(diffRange).Field("MaxDifficultyClamped").GetValue() : "?";
        Main.Logger.LogWarning($"[SimGameStateHasValidContractsPatch] No valid map/contract combinations remain for system '{MissionControl.Instance.System?.Name ?? "Unknown"}' (difficulty {minDiff}..{maxDiff}) after applying contract type exclusions. Skipping contract generation for this pass.");
        __result = false;
      }
    }
  }
}