using Harmony;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;

using System.Linq;
using System.Collections.Generic;
using System.Reflection;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(SimGameState), "FilterActiveMaps")]
  public class SimGameStateFilterActiveMapsPatch {
    private static readonly MethodInfo GetValidParticipantsMethod = AccessTools.Method(typeof(SimGameState), "GetValidParticipants");
    private static readonly MethodInfo GetValidFactionMethod = AccessTools.Method(typeof(SimGameState), "GetValidFaction");
    private static readonly MethodInfo DoesContractMeetRequirementsMethod = AccessTools.Method(typeof(SimGameState), "DoesContractMeetRequirements");
    private static readonly MethodInfo GetSinglePlayerProceduralPlayableMapsMethod = AccessTools.Method(typeof(SimGameState), "GetSinglePlayerProceduralPlayableMaps");
    private static readonly MethodInfo DoesActiveFlashpointUseSameMapMethod = AccessTools.Method(typeof(SimGameState), "DoesActiveFlashpointUseSameMap");
    private static readonly FieldInfo MapDiscardPileField = AccessTools.Field(typeof(SimGameState), "mapDiscardPile");

    static void Postfix(SimGameState __instance, ref WeightedList<MapAndEncounters> activeMaps, List<Contract> currentContracts) {
      // Main.LogDebug($"[SimGameStateFilterActiveMapsPatch.Postfix] Running SimGameStateFilterActiveMapsPatch");
      FixActiveMapWeights(activeMaps);
      FilterOnMapsWithEncountersWithValidContractRequirements(__instance, activeMaps, currentContracts);

      if (activeMaps.Count <= 0) HandleLackOfContractsSituation(__instance, activeMaps, currentContracts);
      if (activeMaps.Count <= 0) HandleLackOfContractsSituation(__instance, activeMaps, currentContracts, false);
    }

    public static bool HasAnyDeterministicMapContractPair(SimGameState simGameState, StarSystem system, WeightedList<MapAndEncounters> playableMaps, Dictionary<int, List<ContractOverride>> potentialContracts) {
      if (simGameState == null || system == null || playableMaps == null || playableMaps.Count == 0 || potentialContracts == null || potentialContracts.Count == 0) {
        return false;
      }

      for (int i = 0; i < playableMaps.Count; i++) {
        if (HasDeterministicContractForMap(simGameState, system, playableMaps[i], potentialContracts)) {
          return true;
        }
      }

      return false;
    }

    private static bool IsVanillaSkippedEncounter(MapAndEncounters level, EncounterLayer_MDD encounterLayerMDD) {
      return level?.Map != null
        && string.Equals(level.Map.MapID, "mapGeneral_jumbledKarst_aDes", System.StringComparison.Ordinal)
        && string.Equals(encounterLayerMDD.Name, "encGeneral_ThreeWayBattle", System.StringComparison.Ordinal);
    }

    private static bool HasDeterministicContractForMap(SimGameState simGameState, StarSystem system, MapAndEncounters level, Dictionary<int, List<ContractOverride>> potentialContracts) {
      if (level == null || level.Encounters == null || potentialContracts == null) return false;

      HashSet<int> checkedContractTypeIds = new HashSet<int>();
      foreach (EncounterLayer_MDD encounterLayerMDD in level.Encounters) {
        if (encounterLayerMDD == null || encounterLayerMDD.ContractTypeRow == null) continue;
        if (IsVanillaSkippedEncounter(level, encounterLayerMDD)) continue;

        int contractTypeId = (int)encounterLayerMDD.ContractTypeRow.ContractTypeID;
        if (!checkedContractTypeIds.Add(contractTypeId)) continue;

        if (!potentialContracts.TryGetValue(contractTypeId, out List<ContractOverride> contractOverrides) || contractOverrides == null) continue;

        for (int j = 0; j < contractOverrides.Count; j++) {
          ContractOverride contractOverride = contractOverrides[j];
          if (contractOverride == null) continue;

          bool doesContractMeetReqs = (bool)DoesContractMeetRequirementsMethod.Invoke(simGameState, new object[] { system, level, contractOverride });
          if (doesContractMeetReqs) return true;
        }
      }

      return false;
    }

    private static bool HasValidContractForMap(SimGameState simGameState, StarSystem system, object validParticipants, MapAndEncounters level, Dictionary<int, List<ContractOverride>> potentialContracts) {
      if (level == null || level.Encounters == null || potentialContracts == null) return false;

      HashSet<int> checkedContractTypeIds = new HashSet<int>();
      foreach (EncounterLayer_MDD encounterLayerMDD in level.Encounters) {
        if (encounterLayerMDD == null || encounterLayerMDD.ContractTypeRow == null) continue;
        if (IsVanillaSkippedEncounter(level, encounterLayerMDD)) continue;

        int contractTypeId = (int)encounterLayerMDD.ContractTypeRow.ContractTypeID;
        if (!checkedContractTypeIds.Add(contractTypeId)) continue;

        if (!potentialContracts.TryGetValue(contractTypeId, out List<ContractOverride> contractOverrides) || contractOverrides == null) continue;

        for (int j = 0; j < contractOverrides.Count; j++) {
          ContractOverride contractOverride = contractOverrides[j];
          if (contractOverride == null) continue;

          bool doesContractMeetReqs = (bool)DoesContractMeetRequirementsMethod.Invoke(simGameState, new object[] { system, level, contractOverride });
          if (!doesContractMeetReqs) continue;

          bool doesContractHaveValidFactions = (bool)GetValidFactionMethod.Invoke(simGameState, new object[] { system, validParticipants, contractOverride.requirementList, null });
          if (!doesContractHaveValidFactions) continue;

          return true;
        }
      }

      return false;
    }

    private static void FixActiveMapWeights(WeightedList<MapAndEncounters> activeMaps) {
      foreach (MapAndEncounters level in activeMaps) {
        int indexOfLevelInActiveList = -1;
        int weight = level.Map.Weight;

        // Get index1 of element in the rootList
        List<MapAndEncounters> rootList = (List<MapAndEncounters>)Traverse.Create(activeMaps).Field("rootList").GetValue();
        int indexOfLevelInRootList = rootList.IndexOf(level);

        // Get index2 of element in activeList (if it contains it)
        List<MapAndEncounters> activeList = (List<MapAndEncounters>)Traverse.Create(activeMaps).Field("activeList").GetValue();
        if (activeList.Contains(level)) {
          indexOfLevelInActiveList = activeList.IndexOf(level);
        }

        // Set the weight in the rootWeights in index1 position
        List<int> rootWeights = (List<int>)Traverse.Create(activeMaps).Property("rootWeights").GetValue();
        rootWeights[indexOfLevelInRootList] = weight;

        // if index2 is >= 0, remove from index2 of activeWeights
        if (indexOfLevelInActiveList >= 0) {
          List<int> activeWeights = (List<int>)Traverse.Create(activeMaps).Property("activeWeights").GetValue();
          activeWeights[indexOfLevelInActiveList] = weight;
        }
      }
    }

    private static void FilterOnMapsWithEncountersWithValidContractRequirements(SimGameState simGameState, WeightedList<MapAndEncounters> activeMaps, List<Contract> currentContracts) {
      List<MapAndEncounters> mapsToRemove = new List<MapAndEncounters>();
      StarSystem system = MissionControl.Instance.System;
      Dictionary<int, List<ContractOverride>> potentialContracts = MissionControl.Instance.PotentialContracts;
      if (system == null || potentialContracts == null) return;

      object validParticipants = GetValidParticipantsMethod.Invoke(simGameState, new object[] { system });

      for (int i = 0; i < activeMaps.Count; i++) {
        MapAndEncounters level = activeMaps[i];
        if (!HasValidContractForMap(simGameState, system, validParticipants, level, potentialContracts)) {
          mapsToRemove.Add(level);
        }
      }

      // Remove maps that have no valid contracts due to failing requirements
      foreach (MapAndEncounters level in mapsToRemove) {
        activeMaps.Remove(level);
      }
    }

    private static void HandleLackOfContractsSituation(SimGameState simGameState, WeightedList<MapAndEncounters> activeMaps, List<Contract> currentContracts, bool filterOutRepeats = true) {
      StarSystem system = MissionControl.Instance.System;
      if (system == null) return;

      List<string> mapDiscardPile = (List<string>)MapDiscardPileField.GetValue(simGameState);
      mapDiscardPile.Clear();

      WeightedList<MapAndEncounters> playableMaps = (WeightedList<MapAndEncounters>)GetSinglePlayerProceduralPlayableMapsMethod.Invoke(null, new object[] { system });
      IEnumerable<int> source = from map in playableMaps select map.Map.Weight;
      WeightedList<MapAndEncounters> weightedList = new WeightedList<MapAndEncounters>(WeightedListType.WeightedRandom, playableMaps.ToList(), source.ToList<int>(), 0);

      activeMaps.AddRange(weightedList);

      if (filterOutRepeats) HandleContractRepeats(simGameState, activeMaps);
      FixActiveMapWeights(activeMaps);
      FilterOnMapsWithEncountersWithValidContractRequirements(simGameState, activeMaps, currentContracts);
    }

    private static void HandleContractRepeats(SimGameState simGameState, WeightedList<MapAndEncounters> activeMaps) {
      List<string> mapDiscardPile = (List<string>)MapDiscardPileField.GetValue(simGameState);

      for (int num = activeMaps.Count - 1; num >= 0; num--) {
        Map_MDD map = activeMaps[num].Map;
        bool doesActiveFlashpointUseSameMap = (bool)DoesActiveFlashpointUseSameMapMethod.Invoke(simGameState, new object[] { map.MapName });

        if (mapDiscardPile.Contains(map.MapID) || doesActiveFlashpointUseSameMap) {
          activeMaps.RemoveAt(num);
        }
      }
    }
  }
}