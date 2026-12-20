using UnityEngine;

using System;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Framework;

using MissionControl.Messages;
using MissionControl.Result;
using MissionControl.Conditional;
using MissionControl.EncounterFactories;

using Newtonsoft.Json.Linq;

namespace MissionControl.ContractTypeBuilders {
  public class ContractTypeBuilder {
    public JObject ContractTypeBuild { get; set; }
    public GameObject EncounterLayerGo { get; set; }
    public string ContractTypeKey { get; set; } = "UNSET";

    private readonly List<Action> postBuildChunkActions = new List<Action>();

    public void RegisterPostChunkBuildAction(Action action) {
      if (action != null) postBuildChunkActions.Add(action);
    }

    private const string TEAMS_ID = "Teams";
    private const string PLOTS_ID = "Plots";
    private const string CHUNKS_ID = "Chunks";
    private const string TRIGGERS_ID = "Triggers";
    private const string GLOBAL_DATA_ID = "GlobalData";
    private const string PROPS_ID = "Props";
    private const string PROP_GROUPS_ID = "PropGroups";

    private const string CONTRACT_OBJECTIVES_ID = "ContractObjectives";
    private const string BUILDINGS_ID = "Buildings";
    private const string STRUCTURES_ID = "Structures";
    private const string DESTRUCTIBLE_GROUPS_ID = "DestructibleGroups";

    public ContractTypeBuilder(GameObject encounterLayerGo, JObject contractTypeBuild, string contractTypeNameHint = null) {
      this.ContractTypeBuild = contractTypeBuild;
      this.EncounterLayerGo = encounterLayerGo;

      if (contractTypeBuild?["Key"] == null) {
        string nameHint = contractTypeNameHint ?? "<unknown>";
        string layerHint = encounterLayerGo?.name ?? "<unknown>";
        string encounterLayerIdHint = (string)contractTypeBuild?["EncounterLayerId"] ?? "<not set>";

        Main.Logger.LogError(
          $"[ContractTypeBuilder] Contract type build JSON is missing required 'Key' field. " +
          $"ContractType (from DataManager registration) = '{nameHint}'. " +
          $"EncounterLayer GameObject = '{layerHint}'. " +
          $"EncounterLayerId in JSON = '{encounterLayerIdHint}'. " +
          $"Check the common.jsonc / map-specific JSONC for this contract type."
        );
        throw new System.ArgumentException(
          $"Contract type build JSON is missing required 'Key' field (contractType='{nameHint}', encounterLayer='{layerHint}')."
        );
      }

      ContractTypeKey = contractTypeBuild["Key"].ToString();
    }

    public bool Build() {
      bool hasPropGroups = ContractTypeBuild.ContainsKey(PROP_GROUPS_ID) && ContractTypeBuild[PROP_GROUPS_ID] is JArray pg && pg.Count > 0;
      if (hasPropGroups) {
        PropFactory.RebuildStaticAssets();
      } else {
        DestructibleFactory.ClearPendingLargePieceDefs();
      }

      Main.LogDebug($"[ContractTypeBuild] Building '{ContractTypeKey}'");
      BuildGlobalData();

      BuildTeamsData();
      BuildPlotsData();

      EncounterDataManager.Instance.HandlePlotsAndMapMetadataUpdate();

      PropFoundationManager.Clear();
      PropTreeExclusionManager.ClearExclusions();
      var sw = System.Diagnostics.Stopwatch.StartNew();
      if (hasPropGroups) {
        BuildPropGroups(); // This might need to go above the HandlePlotsAndMapMetadataUpdate() call
      }
      sw.Stop();
      EncounterDataManager.Instance.RecordPropsMs(sw.Elapsed.TotalMilliseconds);

      sw.Restart();
      PropFoundationManager.FinaliseAll();
      PropTreeExclusionManager.FinaliseAll();
      sw.Stop();
      EncounterDataManager.Instance.RecordFoundationsMs(sw.Elapsed.TotalMilliseconds);

      sw.Restart();
      BuildChunks();
      RunPostChunkBuildActions();
      sw.Stop();
      EncounterDataManager.Instance.RecordChunksMs(sw.Elapsed.TotalMilliseconds);

      sw.Restart();
      BuildTriggers();
      sw.Stop();
      EncounterDataManager.Instance.RecordTriggersMs(sw.Elapsed.TotalMilliseconds);

      Validate();

      PropFactory.ResetStaticAssets();

      return true;
    }

    private void BuildTeamsData() {
      if (ContractTypeBuild.ContainsKey(TEAMS_ID)) {
        JArray teamsData = (JArray)ContractTypeBuild[TEAMS_ID];
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{teamsData.Count}' team data entries defined.");
        foreach (JObject teamData in teamsData.Children<JObject>()) {
          BuildTeamData(teamData);
        }
      }
    }

    private void BuildPlotsData() {
      if (ContractTypeBuild.ContainsKey(PLOTS_ID)) {
        JArray plotsData = (JArray)ContractTypeBuild[PLOTS_ID];
        PlotOverride plotOverride = MissionControl.Instance.EncounterLayerData.GetComponent<PlotOverride>();
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{plotsData.Count}' plot data entries defined.");

        foreach (JObject plotData in plotsData.Children<JObject>()) {
          BuildPlotData(plotOverride, plotData);
        }
      }
    }

    public void BuildPropGroups() {
      if (ContractTypeBuild.ContainsKey(PROP_GROUPS_ID)) {
        JArray propGroupsArray = (JArray)ContractTypeBuild[PROP_GROUPS_ID];

        foreach (JObject propGroup in propGroupsArray.Children<JObject>()) {
          PropGroupBuilder propGroupBuilder = new PropGroupBuilder(this, propGroup);
          propGroupBuilder.Build();
        }
      }
    }

    private void BuildChunks() {
      if (ContractTypeBuild.ContainsKey(CHUNKS_ID)) {
        JArray chunksArray = (JArray)ContractTypeBuild[CHUNKS_ID];
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{chunksArray.Count}' chunk(s) defined.");
        foreach (JObject chunk in chunksArray.Children<JObject>()) {
          BuildChunk(chunk);
        }
      }
    }

    private void RunPostChunkBuildActions() {
      for (int i = 0; i < postBuildChunkActions.Count; i++) {
        try {
          postBuildChunkActions[i]();
        } catch (Exception ex) {
          Main.Logger.LogError($"[ContractTypeBuild.{ContractTypeKey}] Post-chunk build action failed: {ex.Message}\n{ex.StackTrace}");
        }
      }
      postBuildChunkActions.Clear();
    }

    private void BuildTriggers() {
      if (ContractTypeBuild.ContainsKey(TRIGGERS_ID)) {
        JArray triggersArray = (JArray)ContractTypeBuild[TRIGGERS_ID];
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{triggersArray.Count}' trigger(s) defined.");
        foreach (JObject trigger in triggersArray.Children<JObject>()) {
          BuildTrigger(trigger);
        }
      }
    }

    public void BuildGlobalData() {
      bool areContractObjectivesBuilt = false;

      if (ContractTypeBuild.ContainsKey(GLOBAL_DATA_ID)) {
        JObject globalDataArray = (JObject)ContractTypeBuild[GLOBAL_DATA_ID];

        if (globalDataArray.ContainsKey(CONTRACT_OBJECTIVES_ID)) {
          JArray contractObjectivesArray = (JArray)globalDataArray[CONTRACT_OBJECTIVES_ID];
          Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{contractObjectivesArray.Count}' contract objective(s) defined.");

          if (contractObjectivesArray.Count > 0) {
            foreach (JToken contractObjectiveBuild in contractObjectivesArray) {
              BuildContractObjective((JObject)contractObjectiveBuild);
            }
            areContractObjectivesBuilt = true;
          }
        }
      }

      // Handle any data not created
      if (!areContractObjectivesBuilt) {
        BuildContractObjectivesFromContractOverride();
      }
    }

    public void BuildContractObjective(JObject contractObjectiveBuild) {
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Contract Objective is '{contractObjectiveBuild["Name"]}'");
      string name = contractObjectiveBuild["Name"].ToString();
      string title = (contractObjectiveBuild.ContainsKey("Title") && !string.IsNullOrEmpty(contractObjectiveBuild["Title"].ToString())) ? contractObjectiveBuild["Title"].ToString() : name;
      string description = (contractObjectiveBuild.ContainsKey("Description")) ? contractObjectiveBuild["Description"].ToString() : "";
      string guid = contractObjectiveBuild["Guid"].ToString();
      bool isPrimary = (contractObjectiveBuild.ContainsKey("IsPrimary")) ? (bool)contractObjectiveBuild["IsPrimary"] : true;
      bool displayToUser = (contractObjectiveBuild.ContainsKey("DisplayToUser")) ? (bool)contractObjectiveBuild["DisplayToUser"] : true;
      bool forDisplayPurposesOnly = (contractObjectiveBuild.ContainsKey("ForDisplayPurposesOnly")) ? (bool)contractObjectiveBuild["ForDisplayPurposesOnly"] : false;
      string status = (contractObjectiveBuild.ContainsKey("StartingStatus")) ? contractObjectiveBuild["StartingStatus"].ToString() : "Hidden";
      bool mustCompleteAll = (contractObjectiveBuild.ContainsKey("MustCompleteAll")) ? (bool)contractObjectiveBuild["MustCompleteAll"] : true;

      ObjectiveStatus startingStatus = (ObjectiveStatus)Enum.Parse(typeof(ObjectiveStatus), status);

      GlobalDataBuilder.BuildContractObjective(this, name, title, description, guid, isPrimary, displayToUser, forDisplayPurposesOnly, startingStatus, mustCompleteAll);
    }

    public void BuildContractObjectivesFromContractOverride() {
      List<ContractObjectiveOverride> contractObjectiveOverrides = MissionControl.Instance.CurrentContract.Override.contractObjectiveList;

      if (contractObjectiveOverrides.Count <= 0) {
        Main.Logger.LogError("[ContractTypeBuilder] No Designer Contract Objectives exist in the custom contract type build file, and also no Contract Objectives exist in the Contract Override (json) file. You must provide at least one Contract Objective via either method");
        return;
      }

      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] No Designer Contract Objectives exist so will generate default Contract Objectives from the data in the contract override (json)");

      foreach (ContractObjectiveOverride contractObjectiveOverride in contractObjectiveOverrides) {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Autogenerated ContractOverride driven Contract Objective is '{contractObjectiveOverride.title}' with guid '{contractObjectiveOverride.GUID}'");
        GlobalDataBuilder.BuildContractObjective(this, contractObjectiveOverride);
      }
    }

    private void BuildTeamData(JObject teamData) {
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Team Data for '{teamData["Team"]}'");
      TeamDataBuilder teamDataBuilder = new TeamDataBuilder(this, teamData);
      teamDataBuilder.Build();
    }

    private void BuildPlotData(PlotOverride plotOverride, JObject plotData) {
      string plotName = plotData["Name"].ToString();
      string plotVariant = plotData.ContainsKey("Variant") ? plotData["Variant"].ToString() : "Default";
      if (plotVariant == "None") plotVariant = "Default";
      bool isActive = plotData.ContainsKey("IsActive") ? (bool)plotData["IsActive"] : true;

      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Plot Data for '{plotName}:{plotVariant}:{isActive}'");

      if (isActive) {
        plotOverride.plotOverrideEntryList.Add(new PlotOverrideEntry() {
          plotName = plotName,
          plotVariant = plotVariant,
        });
      }
    }

    private void BuildChunk(JObject chunk) {
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Chunk is '{chunk["Name"]}'");
      string name = chunk["Name"].ToString();
      string type = chunk["Type"].ToString();
      string subType = chunk["SubType"].ToString();
      string status = (chunk.ContainsKey("StartingStatus")) ? chunk["StartingStatus"].ToString() : null;
      List<string> conflictsWith = chunk.ContainsKey("ConflictsWith") ? ((JArray)chunk["ConflictsWith"]).ToObject<List<string>>() : null;
      JArray onActiveExecute = (chunk.ContainsKey("OnActiveExecute")) ? (JArray)chunk["OnActiveExecute"] : null;
      bool controlledByContract = (chunk.ContainsKey("ControlledByContract")) ? (bool)chunk["ControlledByContract"] : false;
      string guid = (chunk.ContainsKey("Guid")) ? chunk["Guid"].ToString() : null;
      JObject position = (JObject)chunk["Position"];
      JArray children = (JArray)chunk["Children"];

      EncounterObjectStatus? startingStatus = (status == null) ? null : (EncounterObjectStatus?)((EncounterObjectStatus)Enum.Parse(typeof(EncounterObjectStatus), status));

      ChunkTypeBuilder chunkTypeBuilder = new ChunkTypeBuilder(this, name, type, subType, startingStatus, controlledByContract, guid, position, children);
      GameObject chunkGo = chunkTypeBuilder.Build();
      if (chunkGo == null) {
        Main.Logger.LogError("[ContractTypeBuild.{ContractTypeKey}] Chunk creation failed. GameObject is null");
      }

      if (conflictsWith != null) {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{conflictsWith.Count} conflicting chunk(s) defined on chunk '{name}'");
        foreach (string chunkGuid in conflictsWith) {
          GenericCompoundConditional genericCompoundConditional = ScriptableObject.CreateInstance<GenericCompoundConditional>();
          EncounterObjectStatus statusType = EncounterObjectStatus.Active;
          EncounterObjectMatchesStateConditional conditional = ScriptableObject.CreateInstance<EncounterObjectMatchesStateConditional>();
          conditional.EncounterGuid = guid;
          conditional.State = statusType;
          List<EncounterConditionalBox> conditionalBoxList = new List<EncounterConditionalBox>() { new EncounterConditionalBox(conditional) };
          genericCompoundConditional.conditionalList = conditionalBoxList.ToArray();

          SetChunkObjectivesAsPrimary result = ScriptableObject.CreateInstance<SetChunkObjectivesAsPrimary>();
          result.EncounterGuid = chunkGuid;
          result.Primary = false;

          GenericTriggerBuilder genericTrigger = new GenericTriggerBuilder(this, "ConflictAvoidanceTrigger", (MessageCenterMessageType)MessageTypes.OnEncounterStateChanged,
            genericCompoundConditional, "Avoids a conflicting chunk's objectives by making them secondary", triggerOnlyOnce: true, new List<DesignResult>() { result });
          genericTrigger.Build();
        }
      }

      if (onActiveExecute != null) {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] There are '{onActiveExecute.Count} activators(s) defined on chunk '{name}'");
        foreach (JObject activator in onActiveExecute.Children<JObject>()) {
          BuildChunkNodeActivators(chunkGo, activator);
        }
      }

      foreach (JObject child in children.Children<JObject>()) {
        BuildNode(chunkGo, child);
      }
    }

    private void BuildChunkNodeActivators(GameObject parent, JObject activator) {
      string type = activator["Type"].ToString();
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Activator type is '{type}'");

      NodeBuilder nodeBuilder = null;

      switch (type) {
        case "Dialogue": nodeBuilder = new DialogueActivatorBuilder(this, parent, activator); break;
        case "SetChunkStateAtRandom": nodeBuilder = new SetChunkStateAtRandomActivatorBuilder(this, parent, activator); break;
        default: break;
      }

      if (nodeBuilder != null) {
        nodeBuilder.Build();
      } else {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] No valid chunk child activator was built for '{type}' on chunk '{parent.gameObject.name}'");
      }
    }

    private void BuildNode(GameObject parent, JObject child) {
      string type = child["Type"].ToString();
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Child type is '{type}'");

      NodeBuilder nodeBuilder = null;

      switch (type) {
        case "Spawner": nodeBuilder = new SpawnBuilder(this, parent, child); break;
        case "Objective": nodeBuilder = new ObjectiveBuilder(this, parent, child); break;
        case "Region": nodeBuilder = new RegionBuilder(this, parent, child); break;
        case "Dialogue": nodeBuilder = new DialogueBuilder(this, parent, child); break;
        case "SwapPlacement": nodeBuilder = new PlacementBuilder(this, parent, child); break;
        case "ContractEdit": nodeBuilder = new ContractEditBuilder(this, parent, child); break;
        case "CombatState": nodeBuilder = new CombatStateBuilder(this, parent, child); break;
        case "Navigation": nodeBuilder = new NavigationBuilder(this, parent, child); break;
        case "Dropship": nodeBuilder = new DropshipNodeBuilder(this, parent, child); break;
        case "Generator": nodeBuilder = new GeneratorBuilder(this, parent, child); break;
        default: break;
      }

      if (nodeBuilder != null) {
        nodeBuilder.Build();
      } else {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] No valid node was built for '{type}' on chunk '{parent.gameObject.name}'");
      }
    }

    private void BuildTrigger(JObject trigger) {
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Trigger is '{trigger["Name"]}'");
      string name = trigger["Name"].ToString();
      string type = (trigger.ContainsKey("Type")) ? trigger["Type"].ToString() : "Generic";

      TriggerBuilder triggerBuilder = null;

      switch (type) {
        case "Generic": triggerBuilder = new GenericTriggerBuilder(this, trigger, name); break;
        default: break;
      }

      if (triggerBuilder != null) {
        triggerBuilder.Build();
      } else {
        Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] No valid trigger was built for '{type}'");
      }
    }

    private void Validate() {
      Main.LogDebug($"[ContractTypeBuild.{ContractTypeKey}] Validating");
      // MissionControl.Instance.EncounterLayerData.Validate();
    }
  }
}