using Harmony;

using BattleTech;
using BattleTech.Framework;

using System.Collections.Generic;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(SimGameState), "GetSinglePlayerProceduralContractOverrides")]
  public class SimGameStateGetSinglePlayerProceduralContractOverridesPatch {
    static void Postfix(ref Dictionary<int, List<ContractOverride>> __result) {
      if (__result == null || __result.Count == 0 || !ContractTypeExclusions.HasActiveExclusions()) return;

      bool disableCustom = ContractTypeExclusions.IsCustomContractTypesDisabled();
      HashSet<string> excludedNames = ContractTypeExclusions.GetExcludedNameSet();
      HashSet<int> excludedIds = ContractTypeExclusions.ResolveExcludedContractTypeIds(disableCustom, excludedNames);

      List<int> keysToRemove = null;
      foreach (KeyValuePair<int, List<ContractOverride>> entry in __result) {
        if (ContractTypeExclusions.IsExcluded(entry.Key, entry.Value, excludedIds, disableCustom, excludedNames)) {
          if (keysToRemove == null) keysToRemove = new List<int>();
          keysToRemove.Add(entry.Key);
        }
      }

      if (keysToRemove == null) return;

      for (int i = 0; i < keysToRemove.Count; i++) {
        __result.Remove(keysToRemove[i]);
      }

      Main.LogDebug($"[SimGameStateGetSinglePlayerProceduralContractOverridesPatch] Removed {keysToRemove.Count} excluded contract type(s) from procedural contract overrides.");
    }
  }
}
