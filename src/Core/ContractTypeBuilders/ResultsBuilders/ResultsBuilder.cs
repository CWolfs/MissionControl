using UnityEngine;

using Newtonsoft.Json.Linq;

using BattleTech;
using BattleTech.Designed;
using BattleTech.Framework;

using System;
using System.Collections.Generic;

using MissionControl.Result;
using MissionControl.AI;
using MissionControl.Data;
using MissionControl.Data.Refs;

namespace MissionControl.ContractTypeBuilders {
  public class ResultsBuilder {
    private ContractTypeBuilder contractTypeBuilder;
    private JArray resultsArray;
    private List<DesignResult> results;

    public ResultsBuilder(ContractTypeBuilder contractTypeBuilder, JArray resultsArray) {
      this.contractTypeBuilder = contractTypeBuilder;
      this.resultsArray = resultsArray;
    }

    public List<DesignResult> Build() {
      results = new List<DesignResult>();

      foreach (JObject result in resultsArray.Children<JObject>()) {
        BuildResult(result);
      }

      return results;
    }

    private void WarnOfDeprecation(string resultName) {
      Main.Logger.LogWarning($"[ResultsBuilder] DEPRECATION WARNING: Result {resultName} is deprecated. Read the changelog or documentation for updated usage. THIS RESULT TYPE WILL STOP WORKING IN A FUTURE RELEASE.");
    }

    private void BuildResult(JObject result) {
      string type = result["Type"].ToString();

      // update deprecated result types
      switch (type) {
        case "SetLanceEvasionTicksByTag": WarnOfDeprecation(type); type = "SetUnitEvasionTicksByTag"; break; // DEPRECATION VERSION: 1
        case "ModifyLanceEvasionTicksByTag": WarnOfDeprecation(type); type = "ModifyUnitEvasionTicksByTag"; break; // DEPRECATION VERSION: 1
        case "SetStateAtRandom": WarnOfDeprecation(type); type = "SetStatusAtRandom"; break; // DEPRECATION VERSION: 1
        case "SetState": WarnOfDeprecation(type); type = "SetStatus"; break; // DEPRECATION VERSION: 1
      }
      // end update

      switch (type) {
        case "ExecuteGameLogic": BuildExecuteResult(result); break;
        case "Dialogue": BuildDialogueResult(result); break;
        case "DialogueSequence": BuildDialogueSequenceResult(result); break;
        case "SetStatus": BuildSetStatusResult(result); break;
        case "SetStatusAtRandom": BuildSetStatusAtRandomResult(result); break;
        case "TagUnitsInRegion": BuildTagUnitsInRegionResult(result); break;
        case "SetTeamByTag": BuildSetTeamByTagResult(result); break;
        case "SetTeamByLanceSpawnerGuid": BuildSetTeamByLanceSpawnerGuidResult(result); break;
        case "SetIsObjectiveTargetByTag": BuildSetIsObjectiveTargetByTag(result); break;
        case "SetUnitsInRegionToBeTaggedObjectiveTargets": BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult(result); break;
        case "CompleteObjective": BuildCompleteObjectiveResult(result); break;
        case "SetTemporaryUnitPhaseInitiativeByTag": BuildSetTemporaryUnitPhaseInitiativeByTagResult(result); break;
        case "SetUnitEvasionTicksByTag": BuildSetUnitEvasionTicksByTagResult(result); break;
        case "ModifyUnitEvasionTicksByTag": BuildModifyUnitEvasionTicksByTagResult(result); break;
        case "CameraFocus": BuildCameraFocusResult(result); break;
        case "CameraShake": BuildCameraShakeResult(result); break;
        case "DestroyBuildingsAtLanceSpawns": BuildDestroyBuildingsAtLanceSpawnsResult(result); break;
        case "Delay": BuildDelayResult(result); break;
        case "IgnoreChunks": BuildIgnoreChunksResult(result); break;
        case "TriggerResultAtRandom": BuildTriggerResultAtRandomResult(result); break;
        case "DebugStatLogger": BuildDebugStatLoggerResult(result); break;
        case "DebugTagLogger": BuildDebugTagLoggerResult(result); break;
        case "SetStat": BuildSetStatResult(result); break;
        case "SetTag": BuildSetTagResult(result); break;
        case "PilotTags": BuildPilotTagsResult(result); break;
        case "MechTags": BuildMechTagsResult(result); break;
        case "SetAIPatrolRoute": BuildSetAIPatrolRouteResult(result); break;
        case "SetAIBehaviourTree": BuildSetAIBehaviourTreeResult(result); break;
        case "SwapTeams": BuildSwapTeamsResult(result); break;
        case "SetAllTeamsRelationship": BuildSetAllTeamsRelationshipResult(result); break;
        case "SetRelationship": BuildSetRelationshipResult(result); break;
        case "EndCombatRetreat": BuildEndCombatRetreatResult(result); break;
        case "AnimateDropship": BuildAnimateDropshipResult(result); break;
        case "Artillery": BuildArtilleryResult(result); break;
        case "ArtilleryByTag": BuildArtilleryByTagResult(result); break;
        case "MoveRegionToUnit": BuildMoveRegionToUnitResult(result); break;
        case "QueueNextContract": BuildQueueNextContractResult(result); break;
        default:
          Main.Logger.LogError($"[ResultsBuilder.{contractTypeBuilder.ContractTypeKey}] No valid result was built for '{type}'");
          break;
      }
    }

    private void BuildExecuteResult(JObject resultObject) {
      Main.LogDebug("[BuildExecuteResult] Building 'ExecuteGameLogic' result");
      string chunkGuid = (resultObject.ContainsKey("ChunkGuid")) ? resultObject["ChunkGuid"].ToString() : null;
      string encounterGuid = (resultObject.ContainsKey("EncounterGuid")) ? resultObject["EncounterGuid"].ToString() : null;

      ExecuteGameLogicResult result = ScriptableObject.CreateInstance<ExecuteGameLogicResult>();
      result.ChunkGuid = chunkGuid;
      result.EncounterGuid = encounterGuid;

      results.Add(result);
    }

    private void BuildDialogueResult(JObject resultObject) {
      Main.LogDebug("[BuildDialogueResult] Building 'Dialogue' result");
      string dialogueGuid = resultObject.ContainsKey("DialogueGuid") ? resultObject["DialogueGuid"].ToString() : null;
      string dialogueSequenceGuid = resultObject.ContainsKey("DialogueSequenceGuid") ? resultObject["DialogueSequenceGuid"].ToString() : null;
      bool isInterrupt = resultObject.ContainsKey("IsInterrupt") ? (bool)resultObject["IsInterrupt"] : true;

      DialogResult result = ScriptableObject.CreateInstance<DialogResult>();

      DialogueRef dialogueRef = new DialogueRef();
      dialogueRef.EncounterObjectGuid = dialogueGuid;

      DialogueSequenceRef dialogueSequenceRef = new DialogueSequenceRef();
      dialogueSequenceRef.EncounterObjectGuid = dialogueSequenceGuid;

      result.dialogueRef = dialogueRef;
      result.dialogueSequenceRef = dialogueSequenceRef;
      result.isInterrupt = isInterrupt;

      results.Add(result);
    }

    private void BuildDialogueSequenceResult(JObject resultObject) {
      Main.LogDebug("[BuildDialogueSequenceResult] Building 'DialogueSequence' result");
      string dialogueSequenceGuid = (resultObject.ContainsKey("DialogueSequenceGuid")) ? resultObject["DialogueSequenceGuid"].ToString() : null;

      DialogResult result = ScriptableObject.CreateInstance<DialogResult>();

      DialogueSequenceRef dialogueSequenceRef = new DialogueSequenceRef();
      dialogueSequenceRef.EncounterObjectGuid = dialogueSequenceGuid;

      result.dialogueSequenceRef = dialogueSequenceRef;

      results.Add(result);
    }

    private void BuildSetStatusResult(JObject resultObject) {
      Main.LogDebug("[BuildSetStatusResult] Building 'SetStatus' result");
      string encounterGuid = (resultObject.ContainsKey("EncounterGuid")) ? resultObject["EncounterGuid"].ToString() : null;

      string status = "Active";
      if (resultObject.ContainsKey("Status")) {
        status = resultObject["Status"].ToString();
      } else if (resultObject.ContainsKey("State")) {
        status = resultObject["State"].ToString();
      }

      EncounterObjectStatus statusType = (EncounterObjectStatus)Enum.Parse(typeof(EncounterObjectStatus), status);

      if (encounterGuid != null) {
        SetStatusResult result = ScriptableObject.CreateInstance<SetStatusResult>();
        result.EncounterGuid = encounterGuid;
        result.Status = statusType;

        results.Add(result);
      } else {
        Main.Logger.LogError("[BuildSetStatusResult] You have not provided an 'EncounterGuid' to SetStatus on");
      }
    }

    private void BuildSetStatusAtRandomResult(JObject resultObject) {
      Main.LogDebug("[BuildSetStatusAtRandomResult] Building 'SetStatusAtRandom' result");
      List<string> encounterGuids = (resultObject.ContainsKey("EncounterGuids")) ? resultObject["EncounterGuids"].ToObject<List<string>>() : null;
      string status = "Active";

      if (resultObject.ContainsKey("Status")) {
        status = resultObject["Status"].ToString();
      } else if (resultObject.ContainsKey("State")) {
        status = resultObject["State"].ToString();
      }

      EncounterObjectStatus statusType = (EncounterObjectStatus)Enum.Parse(typeof(EncounterObjectStatus), status);

      if (encounterGuids != null) {
        SetStatusAtRandomResult result = ScriptableObject.CreateInstance<SetStatusAtRandomResult>();
        result.EncounterGuids = encounterGuids;
        result.Status = statusType;

        results.Add(result);
      } else {
        Main.Logger.LogError("[BuildSetStatusAtRandomResult] You have not provided an 'EncounterGuids' to SetStatus on");
      }
    }

    private void BuildTagUnitsInRegionResult(JObject resultObject) {
      Main.LogDebug("[BuildTagUnitsInRegion] Building 'TagXUnitsInRegion' result");
      string regionGuid = resultObject.ContainsKey("RegionGuid") ? resultObject["RegionGuid"]?.ToString() : null;
      string unitType = resultObject.ContainsKey("UnitType") ? resultObject["UnitType"]?.ToString() : null;

      int numberOfUnits = 0;
      if (resultObject.ContainsKey("NumberOfUnits")) {
        JToken countToken = resultObject["NumberOfUnits"];
        if (countToken.Type == JTokenType.Integer) {
          numberOfUnits = (int)countToken;
        } else if (!int.TryParse(countToken?.ToString(), out numberOfUnits)) {
          Main.Logger.LogError($"[BuildTagUnitsInRegion] Invalid 'NumberOfUnits' value '{countToken}'. Skipping result.");
          return;
        }
      }

      string[] tags = ReadStringArray(resultObject, "Tags", "BuildTagUnitsInRegion");

      if (string.IsNullOrEmpty(regionGuid)) {
        Main.Logger.LogError("[BuildTagUnitsInRegion] You have not provided a 'RegionGuid' to BuildTagUnitsInRegion on");
        return;
      }

      if (string.IsNullOrEmpty(unitType)) {
        Main.Logger.LogError("[BuildTagUnitsInRegion] You have not provided a 'UnitType' to BuildTagUnitsInRegion on");
        return;
      }

      bool removeTags = resultObject.ContainsKey("RemoveTags") && (bool)resultObject["RemoveTags"];

      TagUnitsInRegionResult result = ScriptableObject.CreateInstance<TagUnitsInRegionResult>();
      result.RegionGuid = regionGuid;
      result.Type = unitType;
      result.NumberOfUnits = numberOfUnits;
      result.Tags = tags;
      result.RemoveTags = removeTags;

      results.Add(result);
    }

    private void BuildSetTeamByTagResult(JObject resultObject) {
      Main.LogDebug("[BuildSetTeamByTag] Building 'SetTeamByTag' result");
      string team = resultObject["Team"].ToString();
      string[] tags = ((JArray)resultObject["Tags"]).ToObject<string[]>();
      bool alertLance = resultObject.ContainsKey("AlertLance") ? (bool)resultObject["AlertLance"] : true;
      string[] applyTags = resultObject.ContainsKey("ApplyTags") ? ((JArray)resultObject["ApplyTags"]).ToObject<string[]>() : null;

      SetTeamByTagResult result = ScriptableObject.CreateInstance<SetTeamByTagResult>();
      result.Team = team;
      result.Tags = tags;
      result.AlertLance = alertLance;
      if (applyTags != null) result.ApplyTags = applyTags;

      results.Add(result);
    }

    private void BuildSetTeamByLanceSpawnerGuidResult(JObject resultObject) {
      Main.LogDebug("[BuildSetTeamByLanceSpawnerGuid] Building 'SetTeamByLanceSpawnerGuid' result");
      string team = resultObject["Team"].ToString();
      string lanceSpawnerGuid = resultObject["LanceSpawnerGuid"].ToString();
      bool alertLance = resultObject.ContainsKey("AlertLance") ? (bool)resultObject["AlertLance"] : true;
      string[] applyTags = resultObject.ContainsKey("ApplyTags") ? ((JArray)resultObject["ApplyTags"]).ToObject<string[]>() : null;

      SetTeamByLanceSpawnerGuidResult result = ScriptableObject.CreateInstance<SetTeamByLanceSpawnerGuidResult>();
      result.Team = team;
      result.LanceSpawnerGuid = lanceSpawnerGuid;
      result.AlertLance = alertLance;
      if (applyTags != null) result.ApplyTags = applyTags;

      results.Add(result);
    }

    private void BuildSetIsObjectiveTargetByTag(JObject resultObject) {
      Main.LogDebug("[BuildSetIsObjectiveTargetByTag] Building 'SetIsObjectiveTargetByTag' result");
      bool isObjectiveTarget = (bool)resultObject["IsObjectiveTarget"];
      string[] tags = ((JArray)resultObject["Tags"]).ToObject<string[]>();

      SetIsObjectiveTargetByTagResult result = ScriptableObject.CreateInstance<SetIsObjectiveTargetByTagResult>();
      result.IsObjectiveTarget = isObjectiveTarget;
      result.Tags = tags;

      results.Add(result);
    }

    private void BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult(JObject resultObject) {
      Main.LogDebug("[BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult] Building 'SetUnitsInRegionToBeTaggedObjectiveTargets' result");
      string regionGuid = resultObject.ContainsKey("RegionGuid") ? resultObject["RegionGuid"]?.ToString() : null;
      string unitType = resultObject.ContainsKey("UnitType") ? resultObject["UnitType"]?.ToString() : null;

      int numberOfUnits = 0;
      if (resultObject.ContainsKey("NumberOfUnits")) {
        JToken countToken = resultObject["NumberOfUnits"];
        if (countToken.Type == JTokenType.Integer) {
          numberOfUnits = (int)countToken;
        } else if (!int.TryParse(countToken?.ToString(), out numberOfUnits)) {
          Main.Logger.LogError($"[BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult] Invalid 'NumberOfUnits' value '{countToken}'. Skipping result.");
          return;
        }
        if (numberOfUnits < 0) {
          Main.Logger.LogError($"[BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult] Invalid negative 'NumberOfUnits' value '{numberOfUnits}'. Skipping result.");
          return;
        }
      }

      string team = resultObject.ContainsKey("Team") ? resultObject["Team"]?.ToString() : null;
      bool isObjectiveTarget = resultObject.ContainsKey("IsObjectiveTarget") ? (bool)resultObject["IsObjectiveTarget"] : true;
      string[] tags = ReadStringArray(resultObject, "Tags", "BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult");

      string[] excludedTags = null;
      if (resultObject.ContainsKey("ExcludedTags") && resultObject["ExcludedTags"] != null && resultObject["ExcludedTags"].Type != JTokenType.Null) {
        if (resultObject["ExcludedTags"] is not JArray excludedArray) {
          Main.Logger.LogError($"[BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult] 'ExcludedTags' must be an array of strings, got '{resultObject["ExcludedTags"]}'. Skipping result.");
          return;
        }
        excludedTags = ReadStringArray(resultObject, "ExcludedTags", "BuildSetUnitsInRegionToBeTaggedObjectiveTargetsResult");
      }

      if (string.IsNullOrEmpty(regionGuid)) {
        Main.Logger.LogError("[SetUnitsInRegionToBeTaggedObjectiveTargetsResult] You have not provided a 'RegionGuid' to SetUnitsInRegionToBeTaggedObjectiveTargets on");
        return;
      }

      if (string.IsNullOrEmpty(unitType) || string.IsNullOrEmpty(team)) {
        Main.Logger.LogError("[SetUnitsInRegionToBeTaggedObjectiveTargetsResult] Missing required 'UnitType' or 'Team'. Skipping result.");
        return;
      }

      SetUnitsInRegionToBeTaggedObjectiveTargetsResult result = ScriptableObject.CreateInstance<SetUnitsInRegionToBeTaggedObjectiveTargetsResult>();
      result.RegionGuid = regionGuid;
      result.Type = unitType;
      result.NumberOfUnits = numberOfUnits;
      result.Team = team;
      result.IsObjectiveTarget = isObjectiveTarget;
      result.Tags = tags;
      result.ExcludedTags = excludedTags;

      results.Add(result);
    }

    private void BuildCompleteObjectiveResult(JObject resultObject) {
      Main.LogDebug("[BuildCompleteObjectiveResult] Building 'CompleteObjectiveResult' result");
      string objectiveGuid = resultObject["ObjectiveGuid"].ToString();
      string completionTypeStr = (resultObject.ContainsKey("CompletionType")) ? resultObject["CompletionType"].ToString() : "Succeed";
      CompleteObjectiveType completionType = (CompleteObjectiveType)Enum.Parse(typeof(CompleteObjectiveType), completionTypeStr);

      if (objectiveGuid != null) {
        CompleteObjectiveResult result = ScriptableObject.CreateInstance<CompleteObjectiveResult>();
        ObjectiveRef objectiveRef = new ObjectiveRef();
        objectiveRef.EncounterObjectGuid = objectiveGuid;
        result.objectiveRef = objectiveRef;
        result.completeObjectiveType = completionType;

        results.Add(result);
      } else {
        Main.Logger.LogError("[BuildCompleteObjectiveResult] You have not provided an 'ObjectiveGuid' to CompleteObjectiveResult on");
      }
    }

    private void BuildSetTemporaryUnitPhaseInitiativeByTagResult(JObject resultObject) {
      Main.LogDebug("[BuildSetTemporaryUnitPhaseInitiativeByTagResult] Building 'SetTemporaryUnitPhaseInitiativeByTag' result");
      int initiative = (int)resultObject["Initiative"];
      string[] tags = ((JArray)resultObject["Tags"]).ToObject<string[]>();

      SetTemporaryUnitPhaseInitiativeByTagResult result = ScriptableObject.CreateInstance<SetTemporaryUnitPhaseInitiativeByTagResult>();
      result.Initiative = initiative;
      result.Tags = tags;

      results.Add(result);
    }

    private void BuildSetUnitEvasionTicksByTagResult(JObject resultObject) {
      Main.LogDebug("[BuildSetUnitEvasionTicksByTagResult] Building 'SetUnitEvasionTicksByTag' result");
      int amount = (int)resultObject["Amount"];
      string[] tags = ((JArray)resultObject["Tags"]).ToObject<string[]>();

      SetUnitEvasionTicksByTagResult result = ScriptableObject.CreateInstance<SetUnitEvasionTicksByTagResult>();
      result.Amount = amount;
      result.Tags = tags;

      results.Add(result);
    }

    private void BuildModifyUnitEvasionTicksByTagResult(JObject resultObject) {
      Main.LogDebug("[BuildModifyUnitEvasionTicksByTagResult] Building 'ModifyUnitEvasionTicksByTag' result");
      int amount = (int)resultObject["Amount"];
      string[] tags = ((JArray)resultObject["Tags"]).ToObject<string[]>();

      ModifyUnitEvasionTicksByTagResult result = ScriptableObject.CreateInstance<ModifyUnitEvasionTicksByTagResult>();
      result.Amount = amount;
      result.Tags = tags;

      results.Add(result);
    }

    private void BuildCameraFocusResult(JObject resultObject) {
      Main.LogDebug("[BuildCameraFocusResult] Building 'CameraFocus' result");
      string guid = resultObject["EncounterGuid"].ToString();
      string distanceStr = resultObject.ContainsKey("Distance") ? resultObject["Distance"].ToString() : "Medium";
      string heightStr = resultObject.ContainsKey("Height") ? resultObject["Height"].ToString() : "Default";
      float focusTime = resultObject.ContainsKey("FocusTime") ? (float)resultObject["FocusTime"] : -1;
      float focusRadius = resultObject.ContainsKey("FocusRadius") ? (float)resultObject["FocusRadius"] : -1;
      bool isInterrupt = resultObject.ContainsKey("IsInterrupt") ? (bool)resultObject["IsInterrupt"] : true;

      DialogCameraDistance distance = (DialogCameraDistance)Enum.Parse(typeof(DialogCameraDistance), distanceStr);
      DialogCameraHeight height = (DialogCameraHeight)Enum.Parse(typeof(DialogCameraHeight), heightStr);

      CameraResult result = ScriptableObject.CreateInstance<CameraResult>();

      EncounterObjectRef encounterObjectRef = new EncounterObjectRef();
      encounterObjectRef.EncounterObjectGuid = guid;

      result.cameraFocus = encounterObjectRef;
      result.cameraDistance = distance;
      result.cameraHeight = height;
      result.cameraFocusTime = focusTime;
      result.cameraFocusRadius = focusRadius;
      result.isInterrupt = isInterrupt;

      results.Add(result);
    }

    private void BuildCameraShakeResult(JObject resultObject) {
      Main.LogDebug("[BuildCameraShakeResult] Building 'CameraShake' result");

      float shakeStrength = resultObject.ContainsKey("ShakeStrength") ? (float)resultObject["ShakeStrength"] : 100;
      float shakeDuration = resultObject.ContainsKey("ShakeDuration") ? (float)resultObject["ShakeDuration"] : 1;
      string audioEventDefID = resultObject.ContainsKey("AudioEventDefId") ? resultObject["AudioEventDefId"].ToString() : "";
      string audioEventEntry = resultObject.ContainsKey("AudioEventEntry") ? resultObject["AudioEventEntry"].ToString() : "";

      CustomCameraShakeResult result = ScriptableObject.CreateInstance<CustomCameraShakeResult>();
      result.ShakeStrength = shakeStrength;
      result.ShakeDuration = shakeDuration;
      result.AudioEventDefID = audioEventDefID;
      result.AudioEventEntry = audioEventEntry;

      results.Add(result);
    }

    private void BuildDestroyBuildingsAtLanceSpawnsResult(JObject resultObject) {
      Main.LogDebug("[BuildDestroyBuildingsAtLanceSpawnsResult] Building 'DestroyBuildingsAtLanceSpawns' result");
      string guid = resultObject["LanceSpawnerGuid"].ToString();
      float radius = resultObject.ContainsKey("Radius") ? (float)resultObject["Radius"] : 48;

      DestroyBuildingsAtLanceSpawnsResult result = ScriptableObject.CreateInstance<DestroyBuildingsAtLanceSpawnsResult>();
      result.LanceSpawnerGuid = guid;
      result.Radius = radius;

      results.Add(result);
    }

    private void BuildDelayResult(JObject resultObject) {
      Main.LogDebug("[BuildDelayResult] Building 'Delay' result");
      string name = resultObject.ContainsKey("Name") ? resultObject["Name"].ToString() : "Unnamed Delay Result";
      float time = resultObject.ContainsKey("Time") ? (float)resultObject["Time"] : -1;
      int rounds = resultObject.ContainsKey("Rounds") ? (int)resultObject["Rounds"] : -1;
      int phases = resultObject.ContainsKey("Phases") ? (int)resultObject["Phases"] : -1;

      // Skip If Trigger Type & Execution
      JObject skipIfTrigger = resultObject.ContainsKey("SkipIf") ? (JObject)resultObject["SkipIf"] : null;
      string skipIfType = "WatchFromContractStart";
      string skipIfExecution = "ImmediateOnSuccess";

      if (skipIfTrigger != null) {
        skipIfType = skipIfTrigger.ContainsKey("Type") ? skipIfTrigger["Type"].ToString() : "WatchFromContractStart";
        skipIfExecution = skipIfTrigger.ContainsKey("Execution") ? skipIfTrigger["Execution"].ToString() : "ImmediateOnSuccess";
      }

      JArray childResultsArray = (JArray)resultObject["Results"];
      JArray childResultsIfSkippedArray = resultObject.ContainsKey("ResultsIfSkipped") ? (JArray)resultObject["ResultsIfSkipped"] : null;

      List<DesignResult> createdChildResults = new List<DesignResult>();
      ResultsBuilder childResultsBuilder = new ResultsBuilder(this.contractTypeBuilder, childResultsArray);
      createdChildResults = childResultsBuilder.Build();

      List<DesignResult> createdChildResultsIfSkipped = new List<DesignResult>();
      if (childResultsIfSkippedArray != null) {
        ResultsBuilder childResultsIfSkippedBuilder = new ResultsBuilder(this.contractTypeBuilder, childResultsIfSkippedArray);
        createdChildResultsIfSkipped = childResultsIfSkippedBuilder.Build();
      }

      DelayResult result = ScriptableObject.CreateInstance<DelayResult>();
      result.Name = name;
      result.Time = time;
      result.Rounds = rounds;
      result.Phases = phases;
      result.Results = createdChildResults;
      result.ResultsIfSkipped = createdChildResultsIfSkipped;
      result.SkipIfExecution = skipIfExecution;
      MissionControl.Instance.DelayResults.Add(result);

      // Build SkipIf triggers
      if (skipIfTrigger != null && skipIfTrigger.ContainsKey("Triggers")) {
        JArray childSkipIfTriggersArray = (JArray)skipIfTrigger["Triggers"];
        foreach (JObject skipIfTriggerObject in childSkipIfTriggersArray.Children<JObject>()) {
          GenericTriggerBuilder genericTrigger = new GenericTriggerBuilder(this.contractTypeBuilder, skipIfTriggerObject, "DelaySkipIfTrigger");
          ActivateDelayTriggerResult triggerResult = ScriptableObject.CreateInstance<ActivateDelayTriggerResult>();
          triggerResult.DelayResult = result;
          triggerResult.Type = "SkipIf";
          genericTrigger.Results = new List<DesignResult>() { triggerResult };

          result.AddSkipIfTrigger(skipIfType, genericTrigger.BuildTrigger());
        }
      }

      // Build Complete Early triggers
      if (resultObject.ContainsKey("CompleteEarlyTriggers")) {
        JArray completeEarlyTriggersArray = (JArray)resultObject["CompleteEarlyTriggers"];
        foreach (JObject completeEarlyTriggerObject in completeEarlyTriggersArray.Children<JObject>()) {
          GenericTriggerBuilder genericTrigger = new GenericTriggerBuilder(this.contractTypeBuilder, completeEarlyTriggerObject, "DelayCompleteEarlyTrigger");
          ActivateDelayTriggerResult triggerResult = ScriptableObject.CreateInstance<ActivateDelayTriggerResult>();
          triggerResult.DelayResult = result;
          triggerResult.Type = "CompleteEarly";
          genericTrigger.Results = new List<DesignResult>() { triggerResult };

          result.CompleteEarlyTriggers.Add(genericTrigger.BuildTrigger());
        }
      }

      // Build Cancel triggers
      if (resultObject.ContainsKey("CancelTriggers")) {
        JArray cancelTriggersArray = (JArray)resultObject["CancelTriggers"];
        foreach (JObject cancelTriggerObject in cancelTriggersArray.Children<JObject>()) {
          GenericTriggerBuilder genericTrigger = new GenericTriggerBuilder(this.contractTypeBuilder, cancelTriggerObject, "DelayCancelTrigger");
          ActivateDelayTriggerResult triggerResult = ScriptableObject.CreateInstance<ActivateDelayTriggerResult>();
          triggerResult.DelayResult = result;
          triggerResult.Type = "Cancel";
          genericTrigger.Results = new List<DesignResult>() { triggerResult };

          result.CancelTriggers.Add(genericTrigger.BuildTrigger());
        }
      }

      results.Add(result);
    }

    private void BuildIgnoreChunksResult(JObject resultObject) {
      Main.LogDebug("[BuildIgnoreChunksResult] Building 'IgnoreChunks' result");
      List<string> encounterGuids = (resultObject.ContainsKey("EncounterGuids")) ? resultObject["EncounterGuids"].ToObject<List<string>>() : null;

      if (encounterGuids != null) {
        IgnoreChunksResult result = ScriptableObject.CreateInstance<IgnoreChunksResult>();
        result.EncounterGuids = encounterGuids;

        results.Add(result);
      } else {
        Main.Logger.LogError("[BuildIgnoreChunksResult] You have not provided an 'EncounterGuids' to Ignore");
      }
    }

    private void BuildTriggerResultAtRandomResult(JObject resultObject) {
      Main.LogDebug("[BuildTriggerResultAtRandomResult] Building 'TriggerResultAtRandom' result");
      JArray childResultsArray = (JArray)resultObject["Results"];

      List<DesignResult> createdChildResults = new List<DesignResult>();
      ResultsBuilder childResultsBuilder = new ResultsBuilder(this.contractTypeBuilder, childResultsArray);
      createdChildResults = childResultsBuilder.Build();

      TriggerResultAtRandomResult result = ScriptableObject.CreateInstance<TriggerResultAtRandomResult>();
      result.Results = createdChildResults;

      results.Add(result);
    }

    private void BuildDebugStatLoggerResult(JObject resultObject) {
      Main.LogDebug("[BuildDebugStatLoggerResult] Building 'BuildDebugStatLogger' result");
      string scopeRaw = resultObject["Scope"].ToString();
      Scope scope = (Scope)Enum.Parse(typeof(Scope), scopeRaw);

      string key = resultObject.ContainsKey("Key") ? resultObject["Key"].ToString() : "All";

      DebugStatLoggerResult result = ScriptableObject.CreateInstance<DebugStatLoggerResult>();
      result.Scope = scope;
      result.Key = key;

      results.Add(result);
    }

    private void BuildDebugTagLoggerResult(JObject resultObject) {
      Main.LogDebug("[BuildDebugTagLoggerResult] Building 'BuildDebugTagLogger' result");
      string scopeRaw = resultObject["Scope"].ToString();
      Scope scope = (Scope)Enum.Parse(typeof(Scope), scopeRaw);

      string key = resultObject.ContainsKey("Key") ? resultObject["Key"].ToString() : "All";

      DebugTagLoggerResult result = ScriptableObject.CreateInstance<DebugTagLoggerResult>();
      result.Scope = scope;
      result.Key = key;

      results.Add(result);
    }

    private void BuildSetStatResult(JObject resultObject) {
      Main.LogDebug("[BuildSetStatResult] Building 'BuildSetStat' result");
      string scopeRaw = resultObject["Scope"].ToString();
      Scope scope = (Scope)Enum.Parse(typeof(Scope), scopeRaw);

      string key = resultObject["Key"].ToString();

      string dataTypeRaw = resultObject["DataType"].ToString();
      DataType dataType = (DataType)Enum.Parse(typeof(DataType), dataTypeRaw);

      string operationRaw = resultObject["Operation"].ToString();
      StatOperation operation = (StatOperation)Enum.Parse(typeof(StatOperation), operationRaw);

      string value = resultObject.ContainsKey("Value") ? resultObject["Value"].ToString() : "";

      SetStatResult result = ScriptableObject.CreateInstance<SetStatResult>();
      result.Scope = scope;
      result.Key = key;
      result.DataType = dataType;
      result.Operation = operation;
      result.Value = value;

      results.Add(result);
    }

    private void BuildSetTagResult(JObject resultObject) {
      Main.LogDebug("[BuildSetTagResult] Building 'BuildSetTag' result");
      string scopeRaw = resultObject["Scope"].ToString();
      Scope scope = (Scope)Enum.Parse(typeof(Scope), scopeRaw);

      string operationRaw = resultObject["Operation"].ToString();
      TagOperation operation = (TagOperation)Enum.Parse(typeof(TagOperation), operationRaw);

      string tag = resultObject["Tag"].ToString();

      SetTagResult result = ScriptableObject.CreateInstance<SetTagResult>();
      result.Scope = scope;
      result.Operation = operation;
      result.Tag = tag;

      results.Add(result);
    }

    private void BuildPilotTagsResult(JObject resultObject) {
      Main.LogDebug("[BuildPilotTagsResult] Building 'PilotTags' result");
      string[] targetTags = ReadStringArray(resultObject, "TargetTags", "BuildPilotTagsResult");

      string pilotId = resultObject.ContainsKey("PilotId") ? resultObject["PilotId"].ToString() : "";
      string regionGuid = resultObject.ContainsKey("RegionGuid") ? resultObject["RegionGuid"].ToString() : "";

      string team = "Player1";
      if (resultObject.ContainsKey("Team")) {
        string teamRaw = resultObject["Team"]?.ToString()?.Trim() ?? "";
        team = string.IsNullOrEmpty(teamRaw) ? "Any" : teamRaw;
      }

      bool aliveOnly = false;
      if (resultObject.ContainsKey("AliveOnly")) {
        if (resultObject["AliveOnly"].Type == JTokenType.Boolean) {
          aliveOnly = (bool)resultObject["AliveOnly"];
        } else if (!bool.TryParse(resultObject["AliveOnly"].ToString(), out aliveOnly)) {
          Main.Logger.LogWarning($"[BuildPilotTagsResult] Invalid 'AliveOnly' value '{resultObject["AliveOnly"]}'. Defaulting to false.");
          aliveOnly = false;
        }
      }

      PilotTargetType targetType = PilotTargetType.EncounterTags;
      if (resultObject.ContainsKey("TargetType")) {
        string targetTypeRaw = resultObject["TargetType"].ToString();
        if (!Enum.TryParse(targetTypeRaw, true, out targetType) || !Enum.IsDefined(typeof(PilotTargetType), targetType)) {
          Main.Logger.LogError($"[BuildPilotTagsResult] Invalid 'TargetType' value '{targetTypeRaw}'. Skipping result.");
          return;
        }
      } else if (!string.IsNullOrEmpty(pilotId) && targetTags.Length == 0) {
        targetType = PilotTargetType.PilotId;
      } else if (!string.IsNullOrEmpty(regionGuid) && targetTags.Length == 0) {
        targetType = PilotTargetType.Region;
      }

      EventUnitRole eventUnitRole = EventUnitRole.AffectedUnit;
      if (resultObject.ContainsKey("EventUnitRole")) {
        string eventUnitRoleRaw = resultObject["EventUnitRole"].ToString();
        if (!string.IsNullOrWhiteSpace(eventUnitRoleRaw)) {
          if (!Enum.TryParse(eventUnitRoleRaw, true, out eventUnitRole) || !Enum.IsDefined(typeof(EventUnitRole), eventUnitRole)) {
            Main.Logger.LogWarning($"[BuildPilotTagsResult] Invalid 'EventUnitRole' value '{eventUnitRoleRaw}'. Defaulting to AffectedUnit.");
            eventUnitRole = EventUnitRole.AffectedUnit;
          }
        }
      }

      TagOperation operation = TagOperation.Add;
      if (resultObject.ContainsKey("Operation")) {
        string operationRaw = resultObject["Operation"].ToString();
        if (!Enum.TryParse(operationRaw, true, out operation) || !Enum.IsDefined(typeof(TagOperation), operation)) {
          Main.Logger.LogError($"[BuildPilotTagsResult] Invalid 'Operation' value '{operationRaw}'. Skipping result.");
          return;
        }
      }

      string[] tags = ReadStringArray(resultObject, "Tags", "BuildPilotTagsResult");

      PilotTagsResult result = ScriptableObject.CreateInstance<PilotTagsResult>();
      result.TargetType = targetType;
      result.EventUnitRole = eventUnitRole;
      result.RegionGuid = regionGuid;
      result.Team = team;
      result.TargetTags = targetTags;
      result.PilotId = pilotId;
      result.AliveOnly = aliveOnly;
      result.Operation = operation;
      result.Tags = tags;

      results.Add(result);
    }

    private void BuildMechTagsResult(JObject resultObject) {
      Main.LogDebug("[BuildMechTagsResult] Building 'MechTags' result");
      string[] targetTags = ReadStringArray(resultObject, "TargetTags", "BuildMechTagsResult");
      string mechDefId = resultObject.ContainsKey("MechDefId") ? resultObject["MechDefId"]?.ToString() ?? "" : "";
      string regionGuid = resultObject.ContainsKey("RegionGuid") ? resultObject["RegionGuid"]?.ToString() ?? "" : "";

      string team = "Player1";
      if (resultObject.ContainsKey("Team")) {
        string teamRaw = resultObject["Team"]?.ToString()?.Trim() ?? "";
        team = string.IsNullOrEmpty(teamRaw) ? "Any" : teamRaw;
      }

      bool aliveOnly = true;
      if (resultObject.ContainsKey("AliveOnly")) {
        if (resultObject["AliveOnly"].Type == JTokenType.Boolean) {
          aliveOnly = (bool)resultObject["AliveOnly"];
        } else if (!bool.TryParse(resultObject["AliveOnly"].ToString(), out aliveOnly)) {
          Main.Logger.LogWarning($"[BuildMechTagsResult] Invalid 'AliveOnly' value '{resultObject["AliveOnly"]}'. Defaulting to true.");
          aliveOnly = true;
        }
      }

      MechTargetType targetType = MechTargetType.EncounterTags;
      if (resultObject.ContainsKey("TargetType")) {
        string targetTypeRaw = resultObject["TargetType"]?.ToString() ?? "";
        if (!Enum.TryParse(targetTypeRaw, true, out targetType) || !Enum.IsDefined(typeof(MechTargetType), targetType)) {
          Main.Logger.LogError($"[BuildMechTagsResult] Invalid 'TargetType' value '{targetTypeRaw}'. Skipping result.");
          return;
        }
      } else if (!string.IsNullOrEmpty(mechDefId) && targetTags.Length == 0) {
        targetType = MechTargetType.MechDefId;
      } else if (!string.IsNullOrEmpty(regionGuid) && targetTags.Length == 0) {
        targetType = MechTargetType.Region;
      }

      EventUnitRole eventUnitRole = EventUnitRole.AffectedUnit;
      if (resultObject.ContainsKey("EventUnitRole")) {
        string eventUnitRoleRaw = resultObject["EventUnitRole"]?.ToString() ?? "";
        if (!string.IsNullOrWhiteSpace(eventUnitRoleRaw)) {
          if (!Enum.TryParse(eventUnitRoleRaw, true, out eventUnitRole) || !Enum.IsDefined(typeof(EventUnitRole), eventUnitRole)) {
            Main.Logger.LogWarning($"[BuildMechTagsResult] Invalid 'EventUnitRole' value '{eventUnitRoleRaw}'. Defaulting to AffectedUnit.");
            eventUnitRole = EventUnitRole.AffectedUnit;
          }
        }
      }

      TagOperation operation = TagOperation.Add;
      if (resultObject.ContainsKey("Operation")) {
        string operationRaw = resultObject["Operation"]?.ToString() ?? "";
        if (!Enum.TryParse(operationRaw, true, out operation) || !Enum.IsDefined(typeof(TagOperation), operation)) {
          Main.Logger.LogError($"[BuildMechTagsResult] Invalid 'Operation' value '{operationRaw}'. Skipping result.");
          return;
        }
      }

      string[] tags = ReadStringArray(resultObject, "Tags", "BuildMechTagsResult");

      MechTagsResult result = ScriptableObject.CreateInstance<MechTagsResult>();
      result.TargetType = targetType;
      result.EventUnitRole = eventUnitRole;
      result.RegionGuid = regionGuid;
      result.Team = team;
      result.TargetTags = targetTags;
      result.MechDefId = mechDefId;
      result.AliveOnly = aliveOnly;
      result.Operation = operation;
      result.Tags = tags;

      results.Add(result);
    }

    private static string[] ReadStringArray(JObject resultObject, string fieldName, string caller) {
      if (!resultObject.ContainsKey(fieldName)) return Array.Empty<string>();

      if (resultObject[fieldName] is not JArray array) {
        Main.Logger.LogWarning($"[{caller}] '{fieldName}' must be an array of strings. Using empty list.");
        return Array.Empty<string>();
      }

      List<string> values = new List<string>();
      foreach (JToken element in array) {
        if (element.Type == JTokenType.String) {
          values.Add(element.ToString());
        } else {
          Main.Logger.LogWarning($"[{caller}] Ignoring non-string element '{element}' in '{fieldName}'.");
        }
      }

      return values.ToArray();
    }

    private void BuildSetAIPatrolRouteResult(JObject resultObject) {
      Main.LogDebug("[BuildSetAIPatrolRoute] Building 'BuildSetAIPatrolRoute' result");
      string unitGroupTypeRaw = resultObject["UnitGroupType"].ToString();
      UnitGroupType unitGroupType = (UnitGroupType)Enum.Parse(typeof(UnitGroupType), unitGroupTypeRaw);

      string unitTypeGUID = resultObject["UnitTypeGuid"].ToString();
      string routeGUID = resultObject["RouteGuid"].ToString();
      bool followForward = (bool)resultObject["FollowForward"];
      bool shouldSprint = (bool)resultObject["ShouldSprint"];
      bool startAtClosestPoint = (bool)resultObject["StartAtClosestPoint"];

      SetAIPatrolRouteResult result = ScriptableObject.CreateInstance<SetAIPatrolRouteResult>();
      result.UnitGroupType = unitGroupType;
      result.UnitTypeGUID = unitTypeGUID;
      result.RouteGUID = routeGUID;
      result.FollowForward = followForward;
      result.ShouldSprint = shouldSprint;
      result.StartAtClosestPoint = startAtClosestPoint;

      results.Add(result);
    }

    private void BuildSetAIBehaviourTreeResult(JObject resultObject) {
      Main.LogDebug("[BuildSetAIBehaviourTree] Building 'BuildSetAIBehaviourTree' result");
      string unitGroupTypeRaw = resultObject["UnitGroupType"]?.ToString();
      if (string.IsNullOrWhiteSpace(unitGroupTypeRaw) || !Enum.TryParse(unitGroupTypeRaw, out UnitGroupType unitGroupType) || !Enum.IsDefined(typeof(UnitGroupType), unitGroupType)) {
        Main.Logger.LogError($"[BuildSetAIBehaviourTree.{contractTypeBuilder.ContractTypeKey}] Invalid UnitGroupType '{unitGroupTypeRaw ?? "<null>"}'. Ignoring result.");
        return;
      }

      string unitTypeGUID = resultObject["UnitTypeGuid"]?.ToString()?.Trim();
      if (string.IsNullOrWhiteSpace(unitTypeGUID)) {
        Main.Logger.LogError($"[BuildSetAIBehaviourTree.{contractTypeBuilder.ContractTypeKey}] Missing UnitTypeGuid for UnitGroupType '{unitGroupType}'. Ignoring result.");
        return;
      }
      string behaviourTreeRaw = resultObject["BehaviourTree"]?.ToString();
      if (!CustomBehaviourTreeRegistry.TryParseBehaviourTree(behaviourTreeRaw, out BehaviorTreeIDEnum behaviourTree)) {
        Main.Logger.LogError($"[BuildSetAIBehaviourTree.{contractTypeBuilder.ContractTypeKey}] Invalid BehaviourTree '{behaviourTreeRaw ?? "<null>"}'. Ignoring result.");
        return;
      }

      SetAIBehaviourTreeResult result = ScriptableObject.CreateInstance<SetAIBehaviourTreeResult>();
      result.UnitGroupType = unitGroupType;
      result.UnitTypeGUID = unitTypeGUID;
      result.BehaviourTree = behaviourTree;

      results.Add(result);
    }

    private void BuildSwapTeamsResult(JObject resultObject) {
      Main.LogDebug("[BuildSwapTeams] Building 'BuildSwapTeams' result");
      string team1GUID = resultObject["Team1Guid"].ToString();
      string team2GUID = resultObject["Team2Guid"].ToString();

      SwapTeamsResult result = ScriptableObject.CreateInstance<SwapTeamsResult>();
      result.Team1GUID = team1GUID;
      result.Team2GUID = team2GUID;

      results.Add(result);
    }

    private void BuildSetAllTeamsRelationshipResult(JObject resultObject) {
      Main.LogDebug("[BuildSetAllTeamsFriendly] Building 'BuildSetAllTeamsRelationship' result");
      bool enabled = (bool)resultObject["Enabled"];
      string relationship = resultObject["Relationship"].ToString();

      SetAllTeamsRelationshipResult result = ScriptableObject.CreateInstance<SetAllTeamsRelationshipResult>();
      result.Enabled = enabled;
      result.Relationship = relationship;

      results.Add(result);
    }

    private void BuildSetRelationshipResult(JObject resultObject) {
      Main.LogDebug("[BuildSetRelationship] Building 'SetRelationship' result");

      string[] teams = resultObject.ContainsKey("Teams") ? ((JArray)resultObject["Teams"]).ToObject<string[]>() : null;
      string relationship = resultObject["Relationship"].ToString();
      string targetTeam = resultObject["TargetTeam"].ToString();

      SetRelationshipResult result = ScriptableObject.CreateInstance<SetRelationshipResult>();
      if (teams != null) result.Teams = teams;
      result.Relationship = relationship;
      result.TargetTeam = targetTeam;

      results.Add(result);
    }

    private void BuildEndCombatRetreatResult(JObject resultObject) {
      Main.LogDebug("[BuildEndCombatRetreat] Building 'BuildEndCombatRetreat' result");
      string effortOverrideRaw = resultObject["EffortOverride"].ToString();
      ContractRetreatEffort effortOverride = (ContractRetreatEffort)Enum.Parse(typeof(ContractRetreatEffort), effortOverrideRaw);

      EndCombatRetreatResult result = ScriptableObject.CreateInstance<EndCombatRetreatResult>();
      result.EffortOverride = effortOverride;

      results.Add(result);
    }

    private void BuildAnimateDropshipResult(JObject resultObject) {
      Main.LogDebug("[BuildAnimateDropship] Building 'BuildAnimateDropship' result");
      string dropshipLandingSpotGUID = resultObject["DropshipLandingSpotGUID"].ToString();
      string animateCommandRaw = resultObject["AnimationType"].ToString();

      CustomDropshipLandingSpotRef dropshipLandingSpotRef = new CustomDropshipLandingSpotRef();
      dropshipLandingSpotRef.EncounterObjectGuid = dropshipLandingSpotGUID;

      CustomAnimateDropshipResult.DropshipAnimateCommand animationType = (CustomAnimateDropshipResult.DropshipAnimateCommand)Enum.Parse(typeof(CustomAnimateDropshipResult.DropshipAnimateCommand), animateCommandRaw);

      CustomAnimateDropshipResult result = ScriptableObject.CreateInstance<CustomAnimateDropshipResult>();
      result.DropshipLandingSpotRef = dropshipLandingSpotRef;
      result.AnimationType = animationType;

      results.Add(result);
    }

    private void BuildArtilleryResult(JObject resultObject) {
      Main.LogDebug("[BuildArtilleryResult] Building 'Artillery' result");
      string name = resultObject.ContainsKey("Name") ? resultObject["Name"].ToString() : "Unnamed Artillery";
      string description = resultObject.ContainsKey("Description") ? resultObject["Description"].ToString() : "";
      List<string> regionIDs = resultObject.ContainsKey("RegionIDs") ? resultObject["RegionIDs"].ToObject<List<string>>() : new List<string>();
      bool shotsFireAtAllRegions = resultObject.ContainsKey("ShotsFireAtAllRegions") ? (bool)resultObject["ShotsFireAtAllRegions"] : true;
      int damage = resultObject.ContainsKey("Damage") ? (int)resultObject["Damage"] : 0;
      int heatDamage = resultObject.ContainsKey("HeatDamage") ? (int)resultObject["HeatDamage"] : 0;
      int stabilityDamage = resultObject.ContainsKey("StabilityDamage") ? (int)resultObject["StabilityDamage"] : 0;

      string artilleryVFXTypeStr = resultObject.ContainsKey("ArtilleryVFXType") ? resultObject["ArtilleryVFXType"].ToString() : "ArtilleryShellBarrage";
      ArtilleryVFXType artilleryVFXType = (ArtilleryVFXType)Enum.Parse(typeof(ArtilleryVFXType), artilleryVFXTypeStr);

      ArtilleryResult result = ScriptableObject.CreateInstance<ArtilleryResult>();
      result.Name = name;
      result.Description = description;
      result.RegionIDs = regionIDs;
      result.ShotsFireAtAllRegions = shotsFireAtAllRegions;
      result.Damage = damage;
      result.HeatDamage = heatDamage;
      result.StabilityDamage = stabilityDamage;
      result.ArtilleryVFXType = artilleryVFXType;

      results.Add(result);
    }

    private void BuildArtilleryByTagResult(JObject resultObject) {
      Main.LogDebug("[BuildArtilleryByTagResult] Building 'ArtilleryByTag' result");
      string name = resultObject.ContainsKey("Name") ? resultObject["Name"].ToString() : "Unnamed Artillery by Tag";
      string description = resultObject.ContainsKey("Description") ? resultObject["Description"].ToString() : "";
      string[] targetTags = resultObject.ContainsKey("TargetTags") ? resultObject["TargetTags"].ToObject<string[]>() : Array.Empty<string>();
      bool shotsFireAtAllTargets = resultObject.ContainsKey("ShotsFireAtAllTargets") ? (bool)resultObject["ShotsFireAtAllTargets"] : true;
      float chanceToHit = resultObject.ContainsKey("ChanceToHit") ? (float)resultObject["ChanceToHit"] : 1.0f;
      int damage = resultObject.ContainsKey("Damage") ? (int)resultObject["Damage"] : 0;
      int heatDamage = resultObject.ContainsKey("HeatDamage") ? (int)resultObject["HeatDamage"] : 0;
      int stabilityDamage = resultObject.ContainsKey("StabilityDamage") ? (int)resultObject["StabilityDamage"] : 0;

      string artilleryVFXTypeStr = resultObject.ContainsKey("ArtilleryVFXType") ? resultObject["ArtilleryVFXType"].ToString() : "ArtilleryShellBarrage";
      ArtilleryVFXType artilleryVFXType = (ArtilleryVFXType)Enum.Parse(typeof(ArtilleryVFXType), artilleryVFXTypeStr);

      string targetPriorityStr = resultObject.ContainsKey("TargetPriority") ? resultObject["TargetPriority"].ToString() : "None";
      ArtilleryTargetPriority targetPriority = (ArtilleryTargetPriority)Enum.Parse(typeof(ArtilleryTargetPriority), targetPriorityStr);

      float splashRange = resultObject.ContainsKey("SplashRange") ? (float)resultObject["SplashRange"] : 0f;
      bool splashRequiresTags = resultObject.ContainsKey("SplashRequiresTags") ? (bool)resultObject["SplashRequiresTags"] : false;
      float vfxScale = resultObject.ContainsKey("VFXScale") ? (float)resultObject["VFXScale"] : 1f;

      ArtilleryByTagResult result = ScriptableObject.CreateInstance<ArtilleryByTagResult>();
      result.Name = name;
      result.Description = description;
      result.TargetTags = targetTags;
      result.ShotsFireAtAllTargets = shotsFireAtAllTargets;
      result.ChanceToHit = chanceToHit;
      result.Damage = damage;
      result.HeatDamage = heatDamage;
      result.StabilityDamage = stabilityDamage;
      result.ArtilleryVFXType = artilleryVFXType;
      result.TargetPriority = targetPriority;
      result.SplashRange = splashRange;
      result.SplashRequiresTags = splashRequiresTags;
      result.VFXScale = vfxScale;

      results.Add(result);
    }

    private void BuildMoveRegionToUnitResult(JObject resultObject) {
      Main.LogDebug("[BuildMoveRegionToUnitResult] Building 'MoveRegionToUnit' result");
      string regionGuid = resultObject.ContainsKey("RegionGuid") ? resultObject["RegionGuid"].ToString() : "";

      string targetTypeStr = resultObject.ContainsKey("TargetType") ? resultObject["TargetType"].ToString() : "EncounterTags";
      if (!Enum.TryParse(targetTypeStr, true, out MoveRegionTargetType targetType)) {
        Main.Logger.LogWarning($"[BuildMoveRegionToUnitResult] Invalid TargetType '{targetTypeStr}', defaulting to EncounterTags.");
        targetType = MoveRegionTargetType.EncounterTags;
      }

      string[] targetTags = resultObject.ContainsKey("TargetTags") ? resultObject["TargetTags"].ToObject<string[]>() : Array.Empty<string>();
      bool mustMatchAllTags = !resultObject.ContainsKey("MustMatchAllTags") || (bool)resultObject["MustMatchAllTags"];
      string team = resultObject.ContainsKey("Team") ? resultObject["Team"].ToString() : "Player1";

      string selectionModeStr = resultObject.ContainsKey("SelectionMode") ? resultObject["SelectionMode"].ToString() : "Random";
      if (!Enum.TryParse(selectionModeStr, true, out MoveRegionSelectionMode selectionMode)) {
        Main.Logger.LogWarning($"[BuildMoveRegionToUnitResult] Invalid SelectionMode '{selectionModeStr}', defaulting to Random.");
        selectionMode = MoveRegionSelectionMode.Random;
      }

      bool aliveOnly = !resultObject.ContainsKey("AliveOnly") || (bool)resultObject["AliveOnly"];
      float offsetRadius = resultObject.ContainsKey("OffsetRadius") ? Mathf.Max(0f, (float)resultObject["OffsetRadius"]) : 0f;

      MoveRegionToUnitResult result = ScriptableObject.CreateInstance<MoveRegionToUnitResult>();
      result.RegionGuid = regionGuid;
      result.TargetType = targetType;
      result.TargetTags = targetTags ?? Array.Empty<string>();
      result.MustMatchAllTags = mustMatchAllTags;
      result.Team = team;
      result.SelectionMode = selectionMode;
      result.AliveOnly = aliveOnly;
      result.OffsetRadius = offsetRadius;

      results.Add(result);
    }

    private void BuildQueueNextContractResult(JObject resultObject) {
      Main.LogDebug("[BuildQueueNextContractResult] Building 'QueueNextContract' result");
      string contractOverrideId = resultObject.ContainsKey("ContractOverrideId") && resultObject["ContractOverrideId"].Type != JTokenType.Null
        ? resultObject["ContractOverrideId"].ToString().Trim()
        : "";
      string targetFaction = resultObject.ContainsKey("TargetFaction") && resultObject["TargetFaction"].Type != JTokenType.Null
        ? resultObject["TargetFaction"].ToString().Trim()
        : "";
      string employerFaction = resultObject.ContainsKey("EmployerFaction") && resultObject["EmployerFaction"].Type != JTokenType.Null
        ? resultObject["EmployerFaction"].ToString().Trim()
        : "";
      string targetAllyFaction = resultObject.ContainsKey("TargetAllyFaction") && resultObject["TargetAllyFaction"].Type != JTokenType.Null
        ? resultObject["TargetAllyFaction"].ToString().Trim()
        : "";
      string employerAllyFaction = resultObject.ContainsKey("EmployerAllyFaction") && resultObject["EmployerAllyFaction"].Type != JTokenType.Null
        ? resultObject["EmployerAllyFaction"].ToString().Trim()
        : "";
      string neutralToAllFaction = resultObject.ContainsKey("NeutralToAllFaction") && resultObject["NeutralToAllFaction"].Type != JTokenType.Null
        ? resultObject["NeutralToAllFaction"].ToString().Trim()
        : "";
      string hostileToAllFaction = resultObject.ContainsKey("HostileToAllFaction") && resultObject["HostileToAllFaction"].Type != JTokenType.Null
        ? resultObject["HostileToAllFaction"].ToString().Trim()
        : "";
      bool ignoreBiomes = !resultObject.ContainsKey("IgnoreBiomes") || (bool)resultObject["IgnoreBiomes"];
      bool immediateConsecutiveDrop = !resultObject.ContainsKey("ImmediateConsecutiveDrop") || (bool)resultObject["ImmediateConsecutiveDrop"];
      bool onlyOnVictory = !resultObject.ContainsKey("OnlyOnVictory") || (bool)resultObject["OnlyOnVictory"];
      bool inheritDifficulty = !resultObject.ContainsKey("InheritDifficulty") || (bool)resultObject["InheritDifficulty"];
      int difficultyOffset = resultObject.ContainsKey("DifficultyOffset") && resultObject["DifficultyOffset"].Type != JTokenType.Null
        ? (int)resultObject["DifficultyOffset"]
        : 0;

      QueueNextContractResult result = ScriptableObject.CreateInstance<QueueNextContractResult>();
      result.ContractOverrideId = contractOverrideId;
      result.TargetFaction = targetFaction;
      result.EmployerFaction = employerFaction;
      result.TargetAllyFaction = targetAllyFaction;
      result.EmployerAllyFaction = employerAllyFaction;
      result.NeutralToAllFaction = neutralToAllFaction;
      result.HostileToAllFaction = hostileToAllFaction;
      result.IgnoreBiomes = ignoreBiomes;
      result.ImmediateConsecutiveDrop = immediateConsecutiveDrop;
      result.OnlyOnVictory = onlyOnVictory;
      result.InheritDifficulty = inheritDifficulty;
      result.DifficultyOffset = difficultyOffset;

      results.Add(result);
    }
  }
}