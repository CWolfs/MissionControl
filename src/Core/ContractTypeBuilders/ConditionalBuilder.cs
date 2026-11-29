using UnityEngine;

using System;
using System.Linq;
using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using BattleTech;
using BattleTech.Framework;
using BattleTech.Designed;

using MissionControl.Data;
using MissionControl.Conditional;

using HBS.Collections;

namespace MissionControl.ContractTypeBuilders {
  public class ConditionalBuilder {
    private ContractTypeBuilder contractTypeBuilder;
    private JArray conditionalsObject;
    private GenericCompoundConditional conditionals;
    private List<EncounterConditionalBox> conditionalList;

    public ConditionalBuilder(ContractTypeBuilder contractTypeBuilder, JArray conditionalsObject) {
      this.contractTypeBuilder = contractTypeBuilder;
      this.conditionalsObject = conditionalsObject;
    }

    public GenericCompoundConditional Build() {
      conditionalList = new List<EncounterConditionalBox>();
      conditionals = ScriptableObject.CreateInstance<GenericCompoundConditional>();

      foreach (JObject conditionalObject in conditionalsObject.Children<JObject>()) {
        BuildConditional(conditionalObject);
      }

      conditionals.conditionalList = conditionalList.ToArray();
      return conditionals;
    }

    public List<DesignConditional> BuildAsDesignConditionals() {
      conditionalList = new List<EncounterConditionalBox>();

      foreach (JObject conditionalObject in conditionalsObject.Children<JObject>()) {
        BuildConditional(conditionalObject);
      }

      return conditionalList.Select(conditional => conditional.CargoVTwo).ToList();
    }

    private void BuildConditional(JObject conditionalObject) {
      string type = conditionalObject["Type"].ToString();
      string contractTypeKey = (this.contractTypeBuilder != null) ? contractTypeBuilder.ContractTypeKey : "Result";
      // v2 upgrade path: Remove 'Conditional' from type of Conditionals.
      if (type.EndsWith("Conditional")) type = type.Substring(0, type.LastIndexOf("Conditional"));

      switch (type) {
        case "AlwaysTrue": BuildAlwaysTrueConditional(conditionalObject); break;
        case "ObjectiveStatus": BuildObjectiveStatusConditional(conditionalObject); break;
        case "ObjectiveStatuses": BuildObjectStatusesConditional(conditionalObject); break;
        case "EncounterObjectMatchesState": BuildEncounterObjectMatchesStateConditional(conditionalObject); break;
        case "DialogueMatches": BuildDialogueMatchesConditional(conditionalObject); break;
        case "DialoguePageIndexMatches": BuildDialoguePageIndexMatchesConditional(conditionalObject); break;
        case "DialogueSequenceMatches": BuildDialogueSequenceMatchesConditional(conditionalObject); break;
        case "Region": BuildRegionConditional(conditionalObject); break;
        case "RegionOccupyStatus": BuildRegionOccupyStatusConditional(conditionalObject); break;
        case "EvaluateStat": BuildEvaluateStatConditional(conditionalObject); break;
        case "EvaluateTag": BuildEvaluateTagConditional(conditionalObject); break;
        case "EvaluateReflectedValue": BuildEvaluateReflectedValueConditional(conditionalObject); break;
        case "CanUnitsSeeTargetUnits": BuildCanUnitsSeeTargetUnitsConditional(conditionalObject); break;
        case "CheckTimerObjective": BuildCheckTimerObjectiveConditional(conditionalObject); break;
        case "DefendXUnitsStatus": BuildDefendXUnitsStatusConditional(conditionalObject); break;
        case "ObjectInvolved": BuildObjectInvolvedConditional(conditionalObject); break;
        case "SeeWhoIsAlive": BuildSeeWhoIsAliveConditional(conditionalObject); break;
        case "TimerStatus": BuildTimerStatusConditional(conditionalObject); break;
        case "WhoDied": BuildWhoDiedConditional(conditionalObject); break;
        case "WhoKilled": BuildWhoKilledConditional(conditionalObject); break;
        case "LanceVisibleToPlayer": BuildLanceVisibleToPlayerConditional(conditionalObject); break;
        case "PlayerTonnage": BuildPlayerTonnageConditional(conditionalObject); break;
        case "TonnageByTag": BuildTonnageByTagConditional(conditionalObject); break;
        case "TagsOnUnitDefs": BuildTagsOnUnitDefsConditional(conditionalObject); break;
        default:
          Main.Logger.LogError($"[ChunkTypeBuilder.{contractTypeKey}] No valid conditional was built for '{type}'");
          break;
      }
    }

    private void BuildAlwaysTrueConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildAlwaysTrueConditional] Building 'AlwaysTrue' conditional");
      AlwaysTrueConditional conditional = ScriptableObject.CreateInstance<AlwaysTrueConditional>();
      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildObjectiveStatusConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildObjectiveStatusConditional] Building 'ObjectiveStatus' conditional");
      string guid = conditionalObject["Guid"].ToString();
      string status = conditionalObject["Status"].ToString();
      ObjectiveStatusEvaluationType statusType = (ObjectiveStatusEvaluationType)Enum.Parse(typeof(ObjectiveStatusEvaluationType), status);
      ObjectiveStatusConditional conditional = ScriptableObject.CreateInstance<ObjectiveStatusConditional>();

      ObjectiveRef objectiveRef = new ObjectiveRef();
      objectiveRef.EncounterObjectGuid = guid;

      conditional.objective = objectiveRef;
      conditional.objectiveStatus = statusType;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildObjectStatusesConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildObjectStatusesConditional] Building 'ObjectStatuses' conditional");
      bool notInContractObjectivesAreSuccesses = conditionalObject.ContainsKey("NotInContractObjectivesAreSuccesses") ? (bool)conditionalObject["NotInContractObjectivesAreSuccesses"] : true;
      JArray statusesArray = (JArray)conditionalObject["Statuses"];
      Dictionary<string, ObjectiveStatusEvaluationType> statuses = new Dictionary<string, ObjectiveStatusEvaluationType>();

      foreach (JObject status in statusesArray.Children<JObject>()) {
        string childGuid = status["Guid"].ToString();
        string childStatus = status["Status"].ToString();
        ObjectiveStatusEvaluationType childStatusType = (ObjectiveStatusEvaluationType)Enum.Parse(typeof(ObjectiveStatusEvaluationType), childStatus);
        statuses.Add(childGuid, childStatusType);
      }

      ObjectiveStatusesConditional conditional = ScriptableObject.CreateInstance<ObjectiveStatusesConditional>();
      conditional.NotInContractObjectivesAreSuccesses = notInContractObjectivesAreSuccesses;
      conditional.Statuses = statuses;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildEncounterObjectMatchesStateConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildEncounterObjectMatchesStateConditional] Building 'EncounterObjectMatchesState' conditional");
      string guid = conditionalObject["Guid"].ToString();
      string status = conditionalObject["Status"].ToString();
      EncounterObjectStatus statusType = (EncounterObjectStatus)Enum.Parse(typeof(EncounterObjectStatus), status);
      EncounterObjectMatchesStateConditional conditional = ScriptableObject.CreateInstance<EncounterObjectMatchesStateConditional>();

      conditional.EncounterGuid = guid;
      conditional.State = statusType;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildDialogueMatchesConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildDialogueMatchesConditional] Building 'DialogueMatches' conditional");
      string guid = conditionalObject["DialogueGuid"].ToString();
      DialogueMatchesConditional conditional = ScriptableObject.CreateInstance<DialogueMatchesConditional>();

      DialogueRef dialogueRef = new DialogueRef();
      dialogueRef.EncounterObjectGuid = guid;

      conditional.dialogue = dialogueRef;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildDialoguePageIndexMatchesConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildDialoguePageIndexMatchesConditional] Building 'DialoguePageIndexMatches' conditional");
      string guid = conditionalObject["DialogueGuid"].ToString();
      int index = (int)conditionalObject["PageIndex"];

      DialoguePageIndexMatchesConditional conditional = ScriptableObject.CreateInstance<DialoguePageIndexMatchesConditional>();

      DialogueRef dialogueRef = new DialogueRef();
      dialogueRef.EncounterObjectGuid = guid;

      conditional.dialogue = dialogueRef;
      conditional.conversationIndex = index;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildDialogueSequenceMatchesConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildDialogueSequenceMatchesConditional] Building 'DialogueMatches' conditional");
      string guid = conditionalObject["DialogueSequenceGuid"].ToString();
      DialogueSequenceMatchesConditional conditional = ScriptableObject.CreateInstance<DialogueSequenceMatchesConditional>();

      DialogueSequenceRef dialogueSequenceRef = new DialogueSequenceRef();
      dialogueSequenceRef.EncounterObjectGuid = guid;

      conditional.dialogueSequence = dialogueSequenceRef;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildRegionConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildRegionConditional] Building 'BuildRegion' conditional");
      string regionGuid = conditionalObject.ContainsKey("RegionGuid") ? conditionalObject["RegionGuid"].ToString() : null;
      string movementTypeRaw = conditionalObject["MovementType"].ToString();
      List<string> regionTags = conditionalObject.ContainsKey("RegionTags") ? conditionalObject["RegionTags"].ToObject<List<string>>() : new List<string>();
      List<string> unitTags = conditionalObject.ContainsKey("UnitTags") ? conditionalObject["UnitTags"].ToObject<List<string>>() : new List<string>();

      RegionConditional conditional = ScriptableObject.CreateInstance<RegionConditional>();

      if (regionGuid != null) {
        RegionRef regionRef = new RegionRef();
        regionRef.EncounterObjectGuid = regionGuid;
        conditional.exactRegion = regionRef;
      }

      RegionMovementType movementType = (RegionMovementType)Enum.Parse(typeof(RegionMovementType), movementTypeRaw);
      conditional.regionMovementType = movementType;

      conditional.regionTagSet.AddRange(regionTags);
      conditional.actingUnitTagSet.AddRange(unitTags);

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildRegionOccupyStatusConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildRegionOccupyStatusConditional] Building 'BuildRegionOccupyStatus' conditional");
      string regionGuid = conditionalObject.ContainsKey("RegionGuid") ? conditionalObject["RegionGuid"].ToString() : null;
      string lanceSpawnerGuid = conditionalObject.ContainsKey("LanceSpawnerGuid") ? conditionalObject["LanceSpawnerGuid"].ToString() : null;
      List<string> unitTags = conditionalObject.ContainsKey("UnitTags") ? conditionalObject["UnitTags"].ToObject<List<string>>() : null;
      string evaluationTypeRaw = conditionalObject["EvaluationType"].ToString();

      RegionOccupyStatusConditional conditional = ScriptableObject.CreateInstance<RegionOccupyStatusConditional>();

      if (regionGuid != null) {
        RegionRef regionRef = new RegionRef();
        regionRef.EncounterObjectGuid = regionGuid;
        conditional.region = regionRef;
      }

      if (lanceSpawnerGuid != null) {
        LanceSpawnerRef lanceSpawnerRef = new LanceSpawnerRef();
        lanceSpawnerRef.EncounterObjectGuid = lanceSpawnerGuid;
        conditional.requiredLance = lanceSpawnerRef;
      }

      RegionOccupationEvaluationType evaluationType = (RegionOccupationEvaluationType)Enum.Parse(typeof(RegionOccupationEvaluationType), evaluationTypeRaw);
      conditional.regionOccupation = evaluationType;

      if (unitTags?.Count > 0) {
        conditional.requiredTagsOnUnit = new TagSet(unitTags.ToArray());
      } else {
        conditional.requiredTagsOnUnit = new TagSet();
      }

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildEvaluateStatConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildEvaluateStatConditional] Building 'BuildEvaluateStat' conditional");
      string scope = conditionalObject["Scope"].ToString();
      string key = conditionalObject["Key"].ToString();
      string dataType = conditionalObject["DataType"].ToString();
      string operation = conditionalObject["Operation"].ToString();
      string value = conditionalObject["Value"].ToString();

      EvaluateStatConditional conditional = ScriptableObject.CreateInstance<EvaluateStatConditional>();
      conditional.Scope = scope;
      conditional.Key = key;
      conditional.DataType = (DataType)Enum.Parse(typeof(DataType), dataType);
      conditional.Operation = (EvaluateOperation)Enum.Parse(typeof(EvaluateOperation), operation);
      conditional.Value = value;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildEvaluateTagConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildEvaluateTagConditional] Building 'BuildEvaluateTag' conditional");
      string scope = conditionalObject["Scope"].ToString();
      string operation = conditionalObject["Operation"].ToString();
      string tag = conditionalObject["Tag"].ToString();

      EvaluateTagConditional conditional = ScriptableObject.CreateInstance<EvaluateTagConditional>();
      conditional.Scope = scope;
      conditional.Operation = (ExistsOperation)Enum.Parse(typeof(ExistsOperation), operation);
      conditional.Tag = tag;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildEvaluateReflectedValueConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildEvaluateReflectedValueConditional] Building 'BuildEvaluateReflectedValue' conditional");
      string fieldToCheck = conditionalObject["Field"].ToString();
      string valueOfFieldToCheckEquality = conditionalObject["Value"].ToString();

      EvaluateReflectedValueConditional conditional = ScriptableObject.CreateInstance<EvaluateReflectedValueConditional>();
      conditional.FieldToCheck = fieldToCheck;
      conditional.ValueOfFieldToCheckEquality = valueOfFieldToCheckEquality;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildCanUnitsSeeTargetUnitsConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildCanUnitsSeeTargetUnitsConditional] Building 'CanUnitsSeeTargetUnits' conditional");
      List<string> spotterTags = conditionalObject.ContainsKey("SpotterTags") ? conditionalObject["SpotterTags"].ToObject<List<string>>() : null;
      List<string> targetTags = conditionalObject.ContainsKey("TargetTags") ? conditionalObject["TargetTags"].ToObject<List<string>>() : null;

      CanUnitsSeeTargetUnitsConditional conditional = ScriptableObject.CreateInstance<CanUnitsSeeTargetUnitsConditional>();

      if (spotterTags != null && spotterTags.Count > 0) {
        conditional.requiredTagsOnSpotterUnits = new TagSet(spotterTags.ToArray());
      } else {
        conditional.requiredTagsOnSpotterUnits = new TagSet();
      }

      if (targetTags != null && targetTags.Count > 0) {
        conditional.requiredTagsOnTargetUnits = new TagSet(targetTags.ToArray());
      } else {
        conditional.requiredTagsOnTargetUnits = new TagSet();
      }

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildCheckTimerObjectiveConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildCheckTimerObjectiveConditional] Building 'CheckTimerObjective' conditional");
      string objectiveGUID = conditionalObject["ObjectiveGuid"].ToString();
      int durationRemaining = (int)conditionalObject["DurationRemaining"];

      CheckTimerObjectiveConditional conditional = ScriptableObject.CreateInstance<CheckTimerObjectiveConditional>();

      ObjectiveRef objectiveRef = new ObjectiveRef();
      objectiveRef.EncounterObjectGuid = objectiveGUID;

      conditional.objective = objectiveRef;

      conditional.isDurationRemaining = durationRemaining;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildDefendXUnitsStatusConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildDefendXUnitsStatusConditional] Building 'DefendXUnitsStatus' conditional");
      string objectiveGUID = conditionalObject["ObjectiveGuid"].ToString();
      int xOffset = (int)conditionalObject["XOffset"];
      string operation = conditionalObject["Operation"].ToString();

      DefendXUnitsObjectiveRef objectiveRef = new DefendXUnitsObjectiveRef();
      objectiveRef.EncounterObjectGuid = objectiveGUID;

      DefendXUnitsStatusConditional conditional = ScriptableObject.CreateInstance<DefendXUnitsStatusConditional>();
      conditional.defendXUnitsObjective = objectiveRef;
      conditional.relativeComparison = xOffset;
      conditional.comparisonOperator = (Operator)Enum.Parse(typeof(Operator), operation);

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildObjectInvolvedConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildObjectInvolvedConditional] Building 'ObjectInvolved' conditional");
      string involvedObjectGUID = conditionalObject.ContainsKey("InvolvedObjectGuid") ? conditionalObject["InvolvedObjectGuid"].ToString() : null;
      List<string> involvedObjectTags = conditionalObject.ContainsKey("InvolvedObjectTags") ? conditionalObject["InvolvedObjectTags"].ToObject<List<string>>() : null;

      ObjectInvolvedConditional conditional = ScriptableObject.CreateInstance<ObjectInvolvedConditional>();

      EncounterObjectRef encounterObjectRef = new EncounterObjectRef();
      encounterObjectRef.EncounterObjectGuid = involvedObjectGUID;

      conditional.involvedObject = encounterObjectRef;

      if (involvedObjectTags?.Count > 0) {
        conditional.involvedObjectRequiredTags = new TagSet(involvedObjectTags.ToArray());
      } else {
        conditional.involvedObjectRequiredTags = new TagSet();
      }

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildSeeWhoIsAliveConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildSeeWhoIsAliveConditional] Building 'SeeWhoIsAlive' conditional");
      List<string> unitTags = conditionalObject.ContainsKey("UnitTags") ? conditionalObject["UnitTags"].ToObject<List<string>>() : null;
      string operation = conditionalObject["Operation"].ToString();
      int numberAlive = (int)conditionalObject["NumberAlive"];

      SeeWhoIsAliveConditional conditional = ScriptableObject.CreateInstance<SeeWhoIsAliveConditional>();

      if (unitTags != null && unitTags.Count > 0) {
        conditional.requiredTagsOnUnit = new TagSet(unitTags.ToArray());
      } else {
        conditional.requiredTagsOnUnit = new TagSet();
      }

      conditional.comparisson = (Operator)Enum.Parse(typeof(Operator), operation);
      conditional.numberOfAlive = numberAlive;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildTimerStatusConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildTimerStatusConditional] Building 'TimerStatus' conditional");
      string objectiveGUID = conditionalObject["ObjectiveGuid"].ToString();
      string status = conditionalObject["TimerStatus"].ToString();

      TimerObjectiveRef objectiveRef = new TimerObjectiveRef();
      objectiveRef.EncounterObjectGuid = objectiveGUID;

      TimerStatusConditional conditional = ScriptableObject.CreateInstance<TimerStatusConditional>();
      conditional.timerObjective = objectiveRef;
      conditional.timerStatus = (TimerStatusType)Enum.Parse(typeof(TimerStatusType), status);

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildWhoDiedConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildWhoDiedConditional] Building 'WhoDied' conditional");
      List<string> killedUnitTags = conditionalObject.ContainsKey("KilledUnitTags") ? conditionalObject["KilledUnitTags"].ToObject<List<string>>() : null;

      WhoDiedConditional conditional = ScriptableObject.CreateInstance<WhoDiedConditional>();

      if (killedUnitTags != null && killedUnitTags.Count > 0) {
        conditional.killedUnitTagSet = new TagSet(killedUnitTags.ToArray());
      } else {
        conditional.killedUnitTagSet = new TagSet();
      }

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildWhoKilledConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildWhoKilledConditional] Building 'WhoKilled' conditional");
      List<string> killingUnitTags = conditionalObject.ContainsKey("KillingUnitTags") ? conditionalObject["KillingUnitTags"].ToObject<List<string>>() : null;

      WhoKilliedConditional conditional = ScriptableObject.CreateInstance<WhoKilliedConditional>();

      if (killingUnitTags != null && killingUnitTags.Count > 0) {
        conditional.killingUnitTagSet = new TagSet(killingUnitTags.ToArray());
      } else {
        conditional.killingUnitTagSet = new TagSet();
      }

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildLanceVisibleToPlayerConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildLanceVisibleToPlayerConditional] Building 'LanceVisibleToPlayer' conditional");
      string targetLanceGuid = conditionalObject.ContainsKey("TargetLanceGuid") ? conditionalObject["TargetLanceGuid"].ToString() : null;
      if (targetLanceGuid == null && conditionalObject.ContainsKey("LanceGuid")) targetLanceGuid = conditionalObject["LanceGuid"].ToString();

      if (string.IsNullOrEmpty(targetLanceGuid)) {
        Main.Logger.LogError("[BuildLanceVisibleToPlayerConditional] You have not provided a 'TargetLanceGuid' or 'LanceGuid'.");
        return;
      }

      LanceVisibleToPlayerConditional conditional = ScriptableObject.CreateInstance<LanceVisibleToPlayerConditional>();
      conditional.TargetLanceGuid = targetLanceGuid;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildPlayerTonnageConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildPlayerTonnageConditional] Building 'PlayerTonnage' conditional");
      string operation = conditionalObject["Operation"].ToString();
      float tonnageValue = (float)conditionalObject["TonnageValue"];
      bool onlyAliveUnits = conditionalObject.ContainsKey("OnlyAliveUnits") ? (bool)conditionalObject["OnlyAliveUnits"] : true;
      bool includeAllies = conditionalObject.ContainsKey("IncludeAllies") ? (bool)conditionalObject["IncludeAllies"] : false;

      PlayerTonnageConditional conditional = ScriptableObject.CreateInstance<PlayerTonnageConditional>();
      conditional.Operation = (TonnageOperation)Enum.Parse(typeof(TonnageOperation), operation);
      conditional.TonnageValue = tonnageValue;
      conditional.OnlyAliveUnits = onlyAliveUnits;
      conditional.IncludeAllies = includeAllies;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildTonnageByTagConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildTonnageByTagConditional] Building 'TonnageByTag' conditional");

      string[] tags = ReadStringArray(conditionalObject, "Tags");
      string operationRaw = conditionalObject.ContainsKey("Operation") ? conditionalObject["Operation"]?.ToString() : "GreaterThanOrEqualTo";
      if (!Enum.TryParse(operationRaw, true, out TonnageOperation operation) || !Enum.IsDefined(typeof(TonnageOperation), operation)) {
        Main.Logger.LogError($"[BuildTonnageByTagConditional] Invalid Operation '{operationRaw}'. Skipping conditional.");
        return;
      }

      float tonnageValue = 0f;
      if (conditionalObject.ContainsKey("TonnageValue") && conditionalObject["TonnageValue"].Type != JTokenType.Null) {
        tonnageValue = (float)conditionalObject["TonnageValue"];
      } else if (conditionalObject.ContainsKey("Tonnage") && conditionalObject["Tonnage"].Type != JTokenType.Null) {
        tonnageValue = (float)conditionalObject["Tonnage"];
      }

      bool onlyAliveUnits = true;
      if (conditionalObject.ContainsKey("OnlyAliveUnits") && conditionalObject["OnlyAliveUnits"].Type != JTokenType.Null) {
        onlyAliveUnits = (bool)conditionalObject["OnlyAliveUnits"];
      } else if (conditionalObject.ContainsKey("OnlyAlive") && conditionalObject["OnlyAlive"].Type != JTokenType.Null) {
        onlyAliveUnits = (bool)conditionalObject["OnlyAlive"];
      }

      TonnageByTagConditional conditional = ScriptableObject.CreateInstance<TonnageByTagConditional>();
      conditional.Tags = tags;
      conditional.Operation = operation;
      conditional.TonnageValue = tonnageValue;
      conditional.OnlyAliveUnits = onlyAliveUnits;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private void BuildTagsOnUnitDefsConditional(JObject conditionalObject) {
      Main.LogDebug("[BuildTagsOnUnitDefsConditional] Building 'TagsOnUnitDefs' conditional");

      string lanceSpawnerGuid = conditionalObject.ContainsKey("LanceSpawnerGuid") && conditionalObject["LanceSpawnerGuid"].Type != JTokenType.Null
        ? conditionalObject["LanceSpawnerGuid"].ToString().Trim()
        : "";
      string[] tags = ReadStringArray(conditionalObject, "Tags");
      string[] unitDefTags = ReadStringArray(conditionalObject, "UnitDefTags");

      UnitDefTagsTargetType targetType;
      if (conditionalObject.ContainsKey("TargetType") && conditionalObject["TargetType"].Type != JTokenType.Null) {
        string targetTypeRaw = conditionalObject["TargetType"].ToString();
        if (!Enum.TryParse(targetTypeRaw, true, out targetType) || !Enum.IsDefined(typeof(UnitDefTagsTargetType), targetType)) {
          Main.Logger.LogError($"[BuildTagsOnUnitDefsConditional] Invalid TargetType '{targetTypeRaw}'. Skipping conditional.");
          return;
        }
      } else {
        targetType = !string.IsNullOrEmpty(lanceSpawnerGuid) && tags.Length == 0
          ? UnitDefTagsTargetType.LanceSpawner
          : UnitDefTagsTargetType.Tags;
      }

      string matchModeRaw = conditionalObject.ContainsKey("MatchMode") && conditionalObject["MatchMode"].Type != JTokenType.Null
        ? conditionalObject["MatchMode"].ToString()
        : "All";
      if (!Enum.TryParse(matchModeRaw, true, out TagMatchMode matchMode) || !Enum.IsDefined(typeof(TagMatchMode), matchMode)) {
        Main.Logger.LogError($"[BuildTagsOnUnitDefsConditional] Invalid MatchMode '{matchModeRaw}'. Skipping conditional.");
        return;
      }

      bool onlyAliveUnits = conditionalObject.ContainsKey("OnlyAliveUnits") && conditionalObject["OnlyAliveUnits"].Type != JTokenType.Null
        ? (bool)conditionalObject["OnlyAliveUnits"]
        : true;
      bool requireAllUnitsToMatch = conditionalObject.ContainsKey("RequireAllUnitsToMatch") && conditionalObject["RequireAllUnitsToMatch"].Type != JTokenType.Null
        ? (bool)conditionalObject["RequireAllUnitsToMatch"]
        : false;

      TagsOnUnitDefsConditional conditional = ScriptableObject.CreateInstance<TagsOnUnitDefsConditional>();
      conditional.TargetType = targetType;
      conditional.LanceSpawnerGuid = lanceSpawnerGuid;
      conditional.Tags = tags;
      conditional.OnlyAliveUnits = onlyAliveUnits;
      conditional.MatchMode = matchMode;
      conditional.RequireAllUnitsToMatch = requireAllUnitsToMatch;
      conditional.UnitDefTags = unitDefTags;

      conditionalList.Add(new EncounterConditionalBox(conditional));
    }

    private static string[] ReadStringArray(JObject obj, string propertyName) {
      if (obj == null || !obj.ContainsKey(propertyName)) return Array.Empty<string>();
      JToken token = obj[propertyName];
      if (token is JArray array) {
        return array
          .Where(t => t.Type == JTokenType.String)
          .Select(t => t.ToString().Trim())
          .Where(s => !string.IsNullOrEmpty(s))
          .ToArray();
      }
      if (token != null && token.Type == JTokenType.String) {
        string single = token.ToString().Trim();
        return string.IsNullOrEmpty(single) ? Array.Empty<string>() : new[] { single };
      }
      return Array.Empty<string>();
    }
  }
}
