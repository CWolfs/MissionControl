using Harmony;

using BattleTech;
using BattleTech.Data;

using System.Collections.Generic;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(SimGameState), "GetSinglePlayerProceduralPlayableMaps")]
  public class SimGameStateGetSinglePlayerProceduralPlayableMapsPatch {
    static void Postfix(ref WeightedList<MapAndEncounters> __result) {
      if (__result == null || __result.Count == 0 || !ContractTypeExclusions.HasActiveExclusions()) return;

      bool disableCustom = ContractTypeExclusions.IsCustomContractTypesDisabled();
      HashSet<string> excludedNames = ContractTypeExclusions.GetExcludedNameSet();
      HashSet<int> excludedIds = ContractTypeExclusions.ResolveExcludedContractTypeIds(disableCustom, excludedNames);

      bool preserveWeights = (__result.Type & WeightedListType.WeightedRandom) != 0;
      List<int> originalWeights = preserveWeights ? Traverse.Create(__result).Property("rootWeights").GetValue() as List<int> : null;
      bool useOriginalWeights = originalWeights != null && originalWeights.Count == __result.Count;
      List<MapAndEncounters> filteredMaps = new List<MapAndEncounters>(__result.Count);
      List<int> filteredWeights = preserveWeights ? new List<int>(__result.Count) : null;
      bool anyModified = false;
      int removedLayersCount = 0;
      int removedMapsCount = 0;

      for (int i = 0; i < __result.Count; i++) {
        MapAndEncounters original = __result[i];
        if (original == null) continue;

        int mapWeight = useOriginalWeights ? originalWeights[i] : (original.Map != null ? original.Map.Weight : 1);
        EncounterLayer_MDD[] encounters = original.Encounters;
        if (encounters == null || encounters.Length == 0) {
          filteredMaps.Add(original);
          if (filteredWeights != null) filteredWeights.Add(mapWeight);
          continue;
        }

        bool mapHasExcludedLayer = false;
        for (int j = 0; j < encounters.Length; j++) {
          if (ContractTypeExclusions.IsExcluded(encounters[j], excludedIds, disableCustom, excludedNames)) {
            mapHasExcludedLayer = true;
            break;
          }
        }

        if (!mapHasExcludedLayer) {
          filteredMaps.Add(original);
          if (filteredWeights != null) filteredWeights.Add(mapWeight);
          continue;
        }

        anyModified = true;
        MapAndEncounters rebuilt = new MapAndEncounters(original.Map);
        EncounterLayer_MDD originalActive = original.HasActiveEncounter ? original.ActiveEncounter : null;
        EncounterLayer_MDD survivingActive = null;
        int survivingCount = 0;

        for (int j = 0; j < encounters.Length; j++) {
          EncounterLayer_MDD encounter = encounters[j];
          if (encounter == null) continue;

          if (ContractTypeExclusions.IsExcluded(encounter, excludedIds, disableCustom, excludedNames)) {
            removedLayersCount++;
            continue;
          }

          rebuilt.AddEncounter(encounter);
          survivingCount++;

          if (originalActive != null && survivingActive == null && (ReferenceEquals(encounter, originalActive) || encounter.EncounterLayerGUID == originalActive.EncounterLayerGUID)) {
            survivingActive = encounter;
          }
        }

        if (survivingCount == 0) {
          removedMapsCount++;
          continue;
        }

        if (survivingActive != null) {
          rebuilt.ActiveEncounter = survivingActive;
        }

        filteredMaps.Add(rebuilt);
        if (filteredWeights != null) filteredWeights.Add(mapWeight);
      }

      if (!anyModified) return;

      __result = filteredWeights != null
        ? new WeightedList<MapAndEncounters>(__result.Type, filteredMaps, filteredWeights)
        : new WeightedList<MapAndEncounters>(__result.Type, filteredMaps);
      Main.LogDebug($"[SimGameStateGetSinglePlayerProceduralPlayableMapsPatch] Stripped {removedLayersCount} excluded encounter layer(s) and omitted {removedMapsCount} map(s) with no remaining encounters.");
    }
  }
}
