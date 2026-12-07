using UnityEngine;

using Newtonsoft.Json.Linq;

using System;
using System.Collections.Generic;
using System.Linq;

using BattleTech;
using BattleTech.AutoCompleteClasses;
using BattleTech.Framework;

using MissionControl.EncounterFactories;
using MissionControl.EncounterNodes.CombatStates;

namespace MissionControl.ContractTypeBuilders {
  public class CombatStateBuilder : NodeBuilder {
    private ContractTypeBuilder contractTypeBuilder;
    private JObject state;

    private GameObject parent;
    private string name;
    private string subType;
    private string guid;

    public CombatStateBuilder(ContractTypeBuilder contractTypeBuilder, GameObject parent, JObject state) {
      this.contractTypeBuilder = contractTypeBuilder;
      this.state = state;

      this.parent = parent;
      this.name = state["Name"].ToString();
      this.subType = state["SubType"].ToString();
      this.guid = (state.ContainsKey("Guid") && state["Guid"].Type != JTokenType.Null && !string.IsNullOrEmpty(state["Guid"].ToString()))
        ? state["Guid"].ToString()
        : Guid.NewGuid().ToString();
    }

    public override void Build() {
      switch (subType) {
        case "DisablePilotDeath": BuildDisablePilotDeath(parent, state, name, guid); break;
        case "Autocomplete": BuildAutocomplete(parent, state, name, guid); break;
        case "CarryOverLanceState": BuildCarryOverLanceState(parent, state, name, guid); break;
        default: Main.LogDebug($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] No support for sub-type '{subType}'. Check for spelling mistakes."); break;
      }
    }

    private void BuildDisablePilotDeath(GameObject parent, JObject state, string name, string guid) {
      bool disableInjuries = state.ContainsKey("DisableInjuries") ? (bool)state["DisableInjuries"] : false;

      CombatStateFactory.CreateDisablePilotDeath(parent, name, guid, disableInjuries);
    }

    private void BuildCarryOverLanceState(GameObject parent, JObject state, string name, string guid) {
      bool keepArmour = ReadBool(state, "KeepArmour", true);
      bool keepStructureAndLimbs = ReadBool(state, "KeepStructureAndLimbs", true);
      bool keepComponentDamage = ReadBool(state, "KeepComponentDamage", true);
      bool keepAmmo = ReadBool(state, "KeepAmmo", true);
      bool keepHeat = ReadBool(state, "KeepHeat", false);
      bool keepPilotInjuries = ReadBool(state, "KeepPilotInjuries", true);
      bool onlyIfSameDay = ReadBool(state, "OnlyIfSameDay", true);

      CarryOverLanceStateGameLogic carryOver = CombatStateFactory.CreateCarryOverLanceState(
        parent,
        name,
        guid,
        keepArmour,
        keepStructureAndLimbs,
        keepComponentDamage,
        keepAmmo,
        keepHeat,
        keepPilotInjuries,
        onlyIfSameDay
      );

      // Register immediately only when the entire ancestor chunk hierarchy starts Active,
      // so player lance spawning (which can run before this chunk's OnEnterActive depending
      // on hierarchy order) sees it while inactive/finished/conditional chunks still defer to OnEnterActive.
      bool allAncestorsStartActive = true;
      if (parent != null) {
        EncounterChunkGameLogic[] ancestorChunks = parent.GetComponentsInParent<EncounterChunkGameLogic>(true);
        for (int i = 0; i < ancestorChunks.Length; i++) {
          if (ancestorChunks[i] != null && ancestorChunks[i].startingStatus != EncounterObjectStatus.Active) {
            allAncestorsStartActive = false;
            break;
          }
        }
      }
      if (allAncestorsStartActive) {
        MissionControl.Instance.ActiveCarryOverLanceState = carryOver;
      }
    }

    private void BuildAutocomplete(GameObject parent, JObject state, string name, string guid) {
      List<string> watchedObjectiveGuids = ReadGuidList(state, "WatchedObjectiveGuids");
      List<string> objectivesToCompleteGuids = ReadGuidList(state, "ObjectivesToCompleteGuids");
      ObjectiveStatusEvaluationType triggerOnStatus = ReadEnum(state, "TriggerOnStatus", ObjectiveStatusEvaluationType.Success, ObjectiveStatusEvaluationType.INVALID_UNSET, name);
      CompleteObjectiveType completeObjectiveType = ReadEnum(state, "CompleteObjectiveType", CompleteObjectiveType.Succeed, CompleteObjectiveType.INVALID_UNSET, name);
      bool completeAllOtherObjectives = ReadBool(state, "CompleteAllOtherObjectives", true);
      bool completeSilently = ReadBool(state, "CompleteSilently", true);
      bool overrideDialogueWhenAutoComplete = ReadBool(state, "OverrideDialogueWhenAutoComplete", false);
      string overrideDialogueGuid = ReadString(state, "OverrideDialogueGuid", "");
      bool overwriteMissionCompleteDialogue = ReadBool(state, "OverwriteMissionCompleteDialogue", true);

      MissionControlAutoCompleteGameLogic autoComplete = CombatStateFactory.CreateAutoComplete(
        parent,
        name,
        guid,
        overrideDialogueWhenAutoComplete,
        overrideDialogueGuid,
        overwriteMissionCompleteDialogue
      );

      contractTypeBuilder.RegisterPostChunkBuildAction(() => PopulateAutoCompleteReferences(
        autoComplete,
        name,
        watchedObjectiveGuids,
        triggerOnStatus,
        completeAllOtherObjectives,
        objectivesToCompleteGuids,
        completeObjectiveType,
        completeSilently,
        overrideDialogueWhenAutoComplete,
        overrideDialogueGuid
      ));
    }

    private void PopulateAutoCompleteReferences(
      MissionControlAutoCompleteGameLogic autoComplete,
      string nodeName,
      List<string> watchedObjectiveGuids,
      ObjectiveStatusEvaluationType triggerOnStatus,
      bool completeAllOtherObjectives,
      List<string> objectivesToCompleteGuids,
      CompleteObjectiveType completeObjectiveType,
      bool completeSilently,
      bool overrideDialogueWhenAutoComplete,
      string overrideDialogueGuid
    ) {
      if (autoComplete == null || contractTypeBuilder.EncounterLayerGo == null) return;

      ObjectiveGameLogic[] allObjectives = contractTypeBuilder.EncounterLayerGo.GetComponentsInChildren<ObjectiveGameLogic>(true);
      Dictionary<string, ObjectiveGameLogic> objectivesByGuid = new Dictionary<string, ObjectiveGameLogic>(StringComparer.Ordinal);
      for (int i = 0; i < allObjectives.Length; i++) {
        ObjectiveGameLogic obj = allObjectives[i];
        if (obj != null && !string.IsNullOrEmpty(obj.encounterObjectGuid) && !objectivesByGuid.ContainsKey(obj.encounterObjectGuid)) {
          objectivesByGuid[obj.encounterObjectGuid] = obj;
        }
      }

      HashSet<string> watchedSet = new HashSet<string>(StringComparer.Ordinal);
      List<string> missingWatchedGuids = new List<string>();
      for (int i = 0; i < watchedObjectiveGuids.Count; i++) {
        string watchedGuid = watchedObjectiveGuids[i];
        if (!watchedSet.Add(watchedGuid)) continue;

        if (!objectivesByGuid.TryGetValue(watchedGuid, out ObjectiveGameLogic watchedObj)) {
          missingWatchedGuids.Add(watchedGuid);
          continue;
        }

        TriggeringObjectiveStatus triggering = new TriggeringObjectiveStatus();
        triggering.objective = new ObjectiveRef {
          EncounterObjectGuid = watchedGuid,
          encounterObject = watchedObj
        };
        triggering.objectiveStatus = triggerOnStatus;
        autoComplete.triggeringObjectiveList.Add(triggering);
      }

      // Fail closed if any configured watched objective is missing or if no watchers were configured.
      // Otherwise either an empty list (which vanilla evaluates as true) or a partial subset could
      // auto-complete the mission prematurely.
      if (missingWatchedGuids.Count > 0 || autoComplete.triggeringObjectiveList.Count == 0) {
        if (missingWatchedGuids.Count > 0) {
          Main.Logger.LogError($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Autocomplete '{nodeName}' references unresolved watched Objective GUID(s): {string.Join(", ", missingWatchedGuids)}. Removing Autocomplete node to prevent premature mission completion.");
        } else {
          Main.Logger.LogError($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Autocomplete '{nodeName}' has no valid watched objectives. Removing Autocomplete node to prevent premature mission completion.");
        }
        UnityEngine.Object.DestroyImmediate(autoComplete.gameObject);
        return;
      }

      HashSet<string> addedCompleteGuids = new HashSet<string>(StringComparer.Ordinal);
      if (completeAllOtherObjectives) {
        for (int i = 0; i < allObjectives.Length; i++) {
          ObjectiveGameLogic obj = allObjectives[i];
          if (obj == null || string.IsNullOrEmpty(obj.encounterObjectGuid)) continue;
          if (watchedSet.Contains(obj.encounterObjectGuid)) continue;
          if (!addedCompleteGuids.Add(obj.encounterObjectGuid)) continue;

          AddAutoCompleteTarget(autoComplete, obj, completeObjectiveType, completeSilently);
        }
      } else {
        for (int i = 0; i < objectivesToCompleteGuids.Count; i++) {
          string targetGuid = objectivesToCompleteGuids[i];
          if (!addedCompleteGuids.Add(targetGuid)) continue;

          if (!objectivesByGuid.TryGetValue(targetGuid, out ObjectiveGameLogic targetObj)) {
            Main.Logger.LogError($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Autocomplete '{nodeName}' references unresolved target Objective GUID '{targetGuid}'. Skipping target.");
            continue;
          }

          AddAutoCompleteTarget(autoComplete, targetObj, completeObjectiveType, completeSilently);
        }
      }

      if (overrideDialogueWhenAutoComplete && !string.IsNullOrEmpty(overrideDialogueGuid)) {
        DialogueSequenceGameLogic[] sequences = contractTypeBuilder.EncounterLayerGo.GetComponentsInChildren<DialogueSequenceGameLogic>(true);
        bool pointsToSequence = sequences.Any(s => s != null && string.Equals(s.encounterObjectGuid, overrideDialogueGuid, StringComparison.Ordinal));
        if (pointsToSequence) {
          Main.Logger.LogError($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Autocomplete '{nodeName}' OverrideDialogueGuid '{overrideDialogueGuid}' points to a Dialogue Sequence, which BattleTech's AutoComplete cannot play. Disabling dialogue override.");
          autoComplete.overrideDialogueWhenAutoComplete = false;
          autoComplete.overrideAutoCompleteDialogueId = AutoCompleteGameLogic.NO_DIALOGUE;
        }
      }

      Main.LogDebug($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Built Autocomplete '{nodeName}' watching {autoComplete.triggeringObjectiveList.Count} objective(s) ({triggerOnStatus}) -> completing {autoComplete.completeObjectiveList.Count} objective(s) ({completeObjectiveType}).");
    }

    private static void AddAutoCompleteTarget(AutoCompleteGameLogic autoComplete, ObjectiveGameLogic targetObj, CompleteObjectiveType completeType, bool completeSilently) {
      AutoCompleteObjective entry = new AutoCompleteObjective();
      entry.objectiveRef = new ObjectiveRef {
        EncounterObjectGuid = targetObj.encounterObjectGuid,
        encounterObject = targetObj
      };
      entry.completeObjectiveType = completeType;
      entry.completeSilently = completeSilently;
      autoComplete.completeObjectiveList.Add(entry);
    }

    private static bool ReadBool(JObject obj, string propertyName, bool fallback) {
      return obj != null && obj.ContainsKey(propertyName) && obj[propertyName].Type != JTokenType.Null
        ? (bool)obj[propertyName]
        : fallback;
    }

    private static string ReadString(JObject obj, string propertyName, string fallback) {
      return obj != null && obj.ContainsKey(propertyName) && obj[propertyName].Type != JTokenType.Null
        ? obj[propertyName].ToString().Trim()
        : fallback;
    }

    private TEnum ReadEnum<TEnum>(JObject obj, string propertyName, TEnum fallback, TEnum invalidValue, string nodeName) where TEnum : struct {
      string raw = ReadString(obj, propertyName, fallback.ToString());
      if (!Enum.TryParse(raw, true, out TEnum parsed) || !Enum.IsDefined(typeof(TEnum), parsed) || EqualityComparer<TEnum>.Default.Equals(parsed, invalidValue)) {
        Main.Logger.LogWarning($"[CombatStateBuilder.{contractTypeBuilder.ContractTypeKey}] Invalid {propertyName} '{raw}' on Autocomplete '{nodeName}'. Defaulting to {fallback}.");
        return fallback;
      }
      return parsed;
    }

    private static List<string> ReadGuidList(JObject obj, string propertyName) {
      List<string> results = new List<string>();
      if (obj == null || !obj.ContainsKey(propertyName)) return results;
      JToken token = obj[propertyName];
      if (token is JArray array) {
        for (int i = 0; i < array.Count; i++) {
          if (array[i].Type == JTokenType.String) {
            string val = array[i].ToString().Trim();
            if (!string.IsNullOrEmpty(val)) results.Add(val);
          }
        }
      }
      return results;
    }
  }
}
