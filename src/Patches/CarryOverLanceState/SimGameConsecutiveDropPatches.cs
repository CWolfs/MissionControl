using System;
using System.Collections.Generic;

using Harmony;

using BattleTech;
using BattleTech.Framework;

using MissionControl.Rules;
using MissionControl.SaveSupport;

namespace MissionControl.Patches {
  public static class SimGameConsecutiveDropPatches {
    internal static LanceConfiguration BuildSurvivingLanceConfiguration(SimGameState simGame, Contract contract, LastLanceSnapshot snapshot) {
      if (simGame == null || contract == null || snapshot == null || snapshot.Mechs == null || snapshot.Mechs.Count == 0) return null;

      if (snapshot.SimGameDay != simGame.DaysPassed) {
        Main.Logger.Log($"[SimGameConsecutiveDrop] Skipping snapshot from day {snapshot.SimGameDay} (current day is {simGame.DaysPassed}).");
        return null;
      }

      string currentContractKey = LastLancePersistence.GetContractKey(contract);
      if (!string.IsNullOrEmpty(currentContractKey) && string.Equals(snapshot.SourceContractId, currentContractKey, StringComparison.Ordinal)) {
        Main.Logger.Log($"[SimGameConsecutiveDrop] Skipping self-referential snapshot from previous attempt at '{currentContractKey}'.");
        return null;
      }

      List<UnitSpawnPointOverride> slotOverrides = null;
      int declaredMaxUnits = 4;
      if (contract.Override != null) {
        if (contract.Override.maxNumberOfPlayerUnits > 0) {
          declaredMaxUnits = contract.Override.maxNumberOfPlayerUnits;
        }
        if (contract.Override.player1Team?.lanceOverrideList != null && contract.Override.player1Team.lanceOverrideList.Count > 0) {
          slotOverrides = contract.Override.player1Team.lanceOverrideList[0].unitSpawnPointOverrideList;
        }
      }

      // Collect resolved surviving units in snapshot order.
      List<SpawnableUnit> survivors = new List<SpawnableUnit>();
      HashSet<string> usedMechGuids = new HashSet<string>(StringComparer.Ordinal);
      HashSet<string> usedPilotIds = new HashSet<string>(StringComparer.Ordinal);

      for (int i = 0; i < snapshot.Mechs.Count; i++) {
        MechCarryOverState entry = snapshot.Mechs[i];
        if (entry == null || !entry.IsFieldableForConsecutiveDrop) {
          Main.Logger.Log($"[SimGameConsecutiveDrop] Excluding non-fieldable unit '{entry?.MechDefId}' / pilot '{entry?.PilotId}' from consecutive drop (MechDestroyed={entry?.IsMechDestroyed}, PilotUnavailable={entry?.IsPilotUnavailable}).");
          continue;
        }

        MechDef mechDef = FindActiveMech(simGame, entry.MechGuid, usedMechGuids);
        Pilot pilot = FindPilot(simGame, entry.PilotId, usedPilotIds);

        if (mechDef == null || mechDef.IsDestroyed) {
          Main.Logger.LogWarning($"[SimGameConsecutiveDrop] Could not resolve surviving active MechDef for GUID '{entry.MechGuid}' ('{entry.MechDefId}'). Skipping unit.");
          continue;
        }

        if (pilot == null || pilot.IsIncapacitated) {
          Main.Logger.LogWarning($"[SimGameConsecutiveDrop] Could not resolve surviving Pilot for ID '{entry.PilotId}'. Skipping unit.");
          continue;
        }

        usedMechGuids.Add(mechDef.GUID);
        usedPilotIds.Add(pilot.pilotDef.Description.Id);
        string teamGuid = !string.IsNullOrEmpty(entry.TeamGuid) ? entry.TeamGuid : EncounterRules.PLAYER_TEAM_ID;
        survivors.Add(new SpawnableUnit(teamGuid, mechDef, pilot.ToPilotDef(recordPilotStats: false)));
      }

      if (survivors.Count == 0) {
        Main.Logger.LogWarning("[SimGameConsecutiveDrop] No surviving units could be resolved from last-lance snapshot; falling back to vanilla lance selection.");
        return null;
      }

      // Respect the contract's declared maxNumberOfPlayerUnits (e.g. 1-unit solo missions).
      // For standard 4-unit contracts when BiggerDrops / CustomUnits dropped >4 surviving units,
      // allow expanding up to the survivor count (capped by available spawn slots if declared).
      int effectiveMaxSlots = declaredMaxUnits;
      if (declaredMaxUnits >= 4 && survivors.Count > declaredMaxUnits) {
        int spawnCapacity = (slotOverrides != null && slotOverrides.Count > 0) ? slotOverrides.Count : survivors.Count;
        effectiveMaxSlots = Math.Min(survivors.Count, Math.Max(declaredMaxUnits, spawnCapacity));
      }

      // Honour any scripted/locked slots in the destination contract (e.g. forced escort or forced Commander),
      // then fill remaining eligible slots up to effectiveMaxSlots with the surviving lance.
      Dictionary<int, SpawnableUnit> assignedBySlot = new Dictionary<int, SpawnableUnit>();
      HashSet<int> consumedSurvivorIndices = new HashSet<int>();

      if (slotOverrides != null) {
        int slotCount = Math.Min(effectiveMaxSlots, slotOverrides.Count);
        for (int i = 0; i < slotCount; i++) {
          UnitSpawnPointOverride slot = slotOverrides[i];
          if (slot == null) continue;

          bool hasForcedUnit = !string.IsNullOrEmpty(slot.unitDefId) && !string.Equals(slot.unitDefId, "mechDef_None", StringComparison.Ordinal);
          bool isForcedCommander = string.Equals(slot.pilotDefId, UnitSpawnPointGameLogic.PilotDef_Commander, StringComparison.Ordinal);

          if (isForcedCommander && !hasForcedUnit) {
            int commanderIdx = FindSurvivorByPilotId(survivors, simGame.Commander?.pilotDef?.Description?.Id, consumedSurvivorIndices);
            if (commanderIdx < 0) {
              Main.Logger.LogWarning("[SimGameConsecutiveDrop] Destination contract requires the Commander in a locked slot, but the Commander is unavailable; falling back to vanilla lance selection.");
              return null;
            }
            assignedBySlot[i] = survivors[commanderIdx];
            consumedSurvivorIndices.Add(commanderIdx);
          } else if (hasForcedUnit) {
            MechDef forcedMech = simGame.DataManager.MechDefs.Get(slot.unitDefId);
            if (forcedMech != null) {
              PilotDef forcedPilot = isForcedCommander
                ? simGame.Commander?.pilotDef
                : (!string.IsNullOrEmpty(slot.pilotDefId) && !slot.pilotDefId.Equals("pilotDef_InheritLance", StringComparison.OrdinalIgnoreCase)
                  ? simGame.DataManager.PilotDefs.Get(slot.pilotDefId)
                  : null);
              assignedBySlot[i] = new SpawnableUnit(EncounterRules.PLAYER_TEAM_ID, forcedMech, forcedPilot);
            }
          }
        }
      }

      int survivorCursor = 0;
      for (int slotIdx = 0; slotIdx < effectiveMaxSlots && survivorCursor < survivors.Count; slotIdx++) {
        if (assignedBySlot.ContainsKey(slotIdx)) continue;
        while (survivorCursor < survivors.Count && consumedSurvivorIndices.Contains(survivorCursor)) {
          survivorCursor++;
        }
        if (survivorCursor >= survivors.Count) break;

        assignedBySlot[slotIdx] = survivors[survivorCursor];
        consumedSurvivorIndices.Add(survivorCursor);
        survivorCursor++;
      }

      if (assignedBySlot.Count == 0) return null;

      LanceConfiguration config = new LanceConfiguration();
      for (int slotIdx = 0; slotIdx < effectiveMaxSlots; slotIdx++) {
        if (assignedBySlot.TryGetValue(slotIdx, out SpawnableUnit unit)) {
          config.AddUnit(unit);
        }
      }

      Main.Logger.Log($"[SimGameConsecutiveDrop] Built consecutive-drop lance with {assignedBySlot.Count} unit(s) (maxSlots={effectiveMaxSlots}) from '{snapshot.SourceContractId}'.");
      return config;
    }

    private static int FindSurvivorByPilotId(List<SpawnableUnit> survivors, string pilotId, HashSet<int> consumed) {
      if (string.IsNullOrEmpty(pilotId)) return -1;
      for (int i = 0; i < survivors.Count; i++) {
        if (consumed.Contains(i)) continue;
        if (string.Equals(survivors[i].Pilot?.Description?.Id, pilotId, StringComparison.Ordinal)) {
          return i;
        }
      }
      return -1;
    }

    private static MechDef FindActiveMech(SimGameState simGame, string mechGuid, HashSet<string> usedMechGuids) {
      if (simGame?.ActiveMechs == null || string.IsNullOrEmpty(mechGuid)) return null;

      foreach (MechDef mechDef in simGame.ActiveMechs.Values) {
        if (mechDef != null && !usedMechGuids.Contains(mechDef.GUID) && string.Equals(mechDef.GUID, mechGuid, StringComparison.Ordinal)) {
          return mechDef;
        }
      }
      return null;
    }

    private static Pilot FindPilot(SimGameState simGame, string pilotId, HashSet<string> usedPilotIds) {
      if (simGame == null || string.IsNullOrEmpty(pilotId) || usedPilotIds.Contains(pilotId)) return null;

      if (simGame.Commander != null && simGame.Commander.pilotDef != null
        && string.Equals(simGame.Commander.pilotDef.Description.Id, pilotId, StringComparison.Ordinal)) {
        return simGame.Commander;
      }

      if (simGame.PilotRoster != null) {
        for (int i = 0; i < simGame.PilotRoster.Count; i++) {
          Pilot pilot = simGame.PilotRoster[i];
          if (pilot?.pilotDef != null && string.Equals(pilot.pilotDef.Description.Id, pilotId, StringComparison.Ordinal)) {
            return pilot;
          }
        }
      }

      return null;
    }
  }

  [HarmonyPatch(typeof(SimGameState), "CompleteLanceConfigurationPrep")]
  public static class SimGameStateCompleteLanceConfigurationPrepConsecutiveDropPatch {
    [HarmonyPriority(Priority.Low)]
    public static bool Prefix(SimGameState __instance) {
      Contract contract = __instance.HasTravelContract ? __instance.ActiveTravelContract : __instance.SelectedContract;
      if (contract == null) return true;

      // Vanilla SimGameState.OnContractReady(config) ONLY uses the supplied LanceConfiguration when
      // _selectedContractForced || contract.Override.disableLanceConfiguration; otherwise it calls
      // FillContractLance() on the Lance Configurator UI. Never bypass the configurator on an unforced
      // configurable launch (e.g. a manual retry from a contracts board).
      bool isForcedContract = Traverse.Create(__instance).Field("_selectedContractForced").GetValue<bool>();
      if (!isForcedContract && contract.CanLanceConfigure) return true;

      bool hasExplicitContractSetting = contract.GetExtraField<bool>(LastLancePersistence.IMMEDIATE_CONSECUTIVE_DROP_FIELD, false);
      string currentContractKey = LastLancePersistence.GetContractKey(contract);
      string expectedContractId = LastLancePersistence.GetExpectedConsecutiveContractId(__instance);
      bool matchesExpectedDestination = string.IsNullOrEmpty(expectedContractId)
        || string.Equals(expectedContractId, currentContractKey, StringComparison.Ordinal);

      bool tagAppliesToThisContract = LastLancePersistence.HasConsecutiveDropTag(__instance) && matchesExpectedDestination;
      if (!hasExplicitContractSetting && !tagAppliesToThisContract) return true;

      LastLanceSnapshot snapshot = LastLancePersistence.Load(__instance);
      LanceConfiguration carryOverConfig = SimGameConsecutiveDropPatches.BuildSurvivingLanceConfiguration(__instance, contract, snapshot);
      if (carryOverConfig == null) {
        // Release the consecutive-drop hand-off when falling back to vanilla Lance Configuration
        // so repair/training notifications aren't left suppressed.
        if (tagAppliesToThisContract) {
          LastLancePersistence.ClearConsecutiveDropTag(__instance);
          LastLancePersistence.ClearExpectedConsecutiveContractId(__instance);
        }
        return true;
      }

      LastLancePersistence.SetConsumedConsecutiveContractId(__instance, currentContractKey);
      LastLancePersistence.ClearExpectedConsecutiveContractId(__instance);
      __instance.OnContractReady(carryOverConfig);
      __instance.RoomManager.SetOptionsHamburgerButtonActive(active: false);
      return false;
    }
  }

  [HarmonyPatch(typeof(SimGameState), "ShowMechRepairsNeededNotif")]
  public static class SimGameStateShowMechRepairsNeededNotifConsecutiveDropPatch {
    public static bool Prefix(SimGameState __instance) {
      if (LastLancePersistence.HasConsecutiveDropTag(__instance)) {
        Main.LogDebug("[SimGameConsecutiveDrop] Suppressing MechRepairsNeeded notification while immediate consecutive drop is pending.");
        return false;
      }
      return true;
    }
  }

  [HarmonyPatch(typeof(SimGameState), "ShowMechWarriorTrainingNotif")]
  public static class SimGameStateShowMechWarriorTrainingNotifConsecutiveDropPatch {
    public static bool Prefix(SimGameState __instance) {
      if (LastLancePersistence.HasConsecutiveDropTag(__instance)) {
        Main.LogDebug("[SimGameConsecutiveDrop] Suppressing MechWarriorTraining notification while immediate consecutive drop is pending.");
        return false;
      }
      return true;
    }
  }

  [HarmonyPatch(typeof(SimGameState), "OnDayPassed")]
  public static class SimGameStateOnDayPassedConsecutiveDropPatch {
    public static void Postfix(SimGameState __instance) {
      if (LastLancePersistence.HasConsecutiveDropTag(__instance)) {
        Main.Logger.Log("[SimGameConsecutiveDrop] Day passed on the Argo while 'mc_immediate_consecutive_drop' was still set; clearing stale tag.");
        LastLancePersistence.ClearConsecutiveDropTag(__instance);
        LastLancePersistence.ClearConsumedConsecutiveContractId(__instance);
        LastLancePersistence.ClearExpectedConsecutiveContractId(__instance);
      }
    }
  }
}
