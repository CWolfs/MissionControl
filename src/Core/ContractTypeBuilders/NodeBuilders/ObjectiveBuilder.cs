using UnityEngine;

using System;
using System.Collections.Generic;

using BattleTech.Designed;
using BattleTech.Framework;

using MissionControl.Data;
using MissionControl.Logic;
using MissionControl.EncounterFactories;

using Newtonsoft.Json.Linq;

using Harmony;

namespace MissionControl.ContractTypeBuilders {
  public class ObjectiveBuilder : NodeBuilder {
    private ContractTypeBuilder contractTypeBuilder;
    private JObject objective;

    private GameObject parent;
    private string name;
    private string subType;
    private string guid;
    private bool isPrimaryObjectve;
    private string title;
    private int priority;
    private bool displayToUser;
    private string contractObjectiveGuid;

    public ObjectiveBuilder(ContractTypeBuilder contractTypeBuilder, GameObject parent, JObject objective) {
      this.contractTypeBuilder = contractTypeBuilder;
      this.objective = objective;

      this.parent = parent;
      this.name = objective["Name"].ToString();
      this.subType = objective["SubType"].ToString();
      this.guid = objective["Guid"].ToString();
      this.isPrimaryObjectve = (bool)objective["IsPrimaryObjective"];
      this.title = objective["Title"].ToString();
      this.priority = objective.ContainsKey("Priority") ? (int)objective["Priority"] : 0;
      this.displayToUser = objective.ContainsKey("DisplayToUser") ? (bool)objective["DisplayToUser"] : true;
      this.contractObjectiveGuid = objective.ContainsKey("ContractObjectiveGuid") ? objective["ContractObjectiveGuid"].ToString() : "";
    }

    public override void Build() {
      switch (subType) {
        case "Generic": BuildGenericObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "DestroyLance": BuildDestroyWholeLanceObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "OccupyRegion": BuildOccupyRegionObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "DefendXUnits": BuildDefendXUnitsObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "DestroyXUnits": BuildDestroyXUnitsObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "DestroyXDestructibles": BuildDestroyXDestructiblesObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "Timer": BuildTimerObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        case "Artillery": BuildArtilleryObjective(parent, objective, name, title, guid, isPrimaryObjectve, priority, displayToUser, contractObjectiveGuid); break;
        default: Main.LogDebug($"[ObjectiveBuilder.{contractTypeBuilder.ContractTypeKey}] No support for sub-type '{subType}'. Check for spelling mistakes."); break;
      }
    }

    private void BuildGenericObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string description = (objective.ContainsKey("Description") ? objective["Description"].ToString() : title);
      string regionGuid = (objective.ContainsKey("RegionGuid") ? objective["RegionGuid"]?.ToString() : null);

      EmptyObjectiveObjective objectiveLogic = ObjectiveFactory.CreateEmptyObjective(guid, parent, contractObjectiveGuid, name, title, description, isPrimaryObjectve, priority, displayToUser, regionGuid);
    }

    private void BuildDestroyWholeLanceObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      DestroyWholeLanceChunk destroyWholeLanceChunk = parent.GetComponent<DestroyWholeLanceChunk>();
      string lanceToDestroyGuid = objective["LanceToDestroyGuid"].ToString();
      Dictionary<string, float> rewards = (objective.ContainsKey("Rewards")) ? objective["Rewards"].ToObject<Dictionary<string, float>>() : new Dictionary<string, float>();
      bool showProgress = true;

      LanceSpawnerRef lanceSpawnerRef = new LanceSpawnerRef();
      lanceSpawnerRef.EncounterObjectGuid = lanceToDestroyGuid;

      DestroyLanceObjective objectiveLogic = ObjectiveFactory.CreateDestroyLanceObjective(
        guid,
        parent,
        lanceSpawnerRef,
        lanceToDestroyGuid,
        title,
        showProgress,
        ChunkLogic.ProgressFormat.PERCENTAGE_COMPLETE,
        "The primary objective to destroy the enemy lance",
        isPrimaryObjectve,
        priority,
        displayToUser,
        ObjectiveMark.AttackTarget,
        contractObjectiveGuid,
        rewards,
        rewards.Count > 0
      );

      objectiveLogic.primary = isPrimaryObjectve;

      DestroyLanceObjectiveRef destroyLanceObjectiveRef = new DestroyLanceObjectiveRef();
      destroyLanceObjectiveRef.encounterObject = objectiveLogic;

      if (destroyWholeLanceChunk != null) {
        destroyWholeLanceChunk.lanceSpawner = lanceSpawnerRef;
        destroyWholeLanceChunk.destroyObjective = destroyLanceObjectiveRef;
      }
    }

    private void BuildOccupyRegionObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string lanceToUseRegionGuid = objective["LanceToUseRegionGuid"].ToString();
      string regionGuid = objective["RegionGuid"].ToString();
      string progressFormat = (objective.ContainsKey("ProgressFormat")) ? objective["ProgressFormat"].ToString() : "";
      string description = (objective.ContainsKey("Description")) ? objective["Description"].ToString() : "";
      int numberOfUnitsToOccupy = (objective.ContainsKey("NumberOfUnitsToOccupy")) ? (int)objective["NumberOfUnitsToOccupy"] : 0;
      int durationToOccupy = (objective.ContainsKey("DurationToOccupy")) ? (int)objective["DurationToOccupy"] : 0;
      string durationTypeStr = (objective.ContainsKey("DurationType")) ? objective["DurationType"].ToString() : "Rounds";
      DurationType durationType = (DurationType)Enum.Parse(typeof(DurationType), durationTypeStr);

      bool useDropship = (objective.ContainsKey("UseDropship")) ? (bool)objective["UseDropship"] : false;
      string[] requiredTagsOnUnit = (objective.ContainsKey("RequiredTagsOnUnit")) ? ((JArray)objective["RequiredTagsOnUnit"]).ToObject<string[]>() : null;
      // 'RequiredTagsOpposingUnits' and 'RequiredTagsOnOpposingUnit' are older released names
      JArray requiredTagsOnOpposingUnitsRaw = (JArray)(objective["RequiredTagsOnOpposingUnits"] ?? objective["RequiredTagsOpposingUnits"] ?? objective["RequiredTagsOnOpposingUnit"]);
      string[] requiredTagsOnOpposingUnits = requiredTagsOnOpposingUnitsRaw?.ToObject<string[]>();

      OccupyRegionObjective occupyRegionObjective = ObjectiveFactory.CreateOccupyRegionObjective(
        guid,
        parent,
        contractObjectiveGuid,
        lanceToUseRegionGuid,
        regionGuid,
        this.name,
        title,
        isPrimaryObjectve,
        progressFormat,
        description,
        numberOfUnitsToOccupy,
        durationToOccupy,
        durationType,
        useDropship,
        requiredTagsOnUnit,
        requiredTagsOnOpposingUnits,
        priority,
        displayToUser
      );
    }

    private void BuildDefendXUnitsObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string[] requiredTagsOnUnit = (objective.ContainsKey("RequiredTagsOnUnit")) ? ((JArray)objective["RequiredTagsOnUnit"]).ToObject<string[]>() : null;
      int numberOfUnitsToDefend = (objective.ContainsKey("NumberOfUnitsToDefend")) ? ((int)objective["NumberOfUnitsToDefend"]) : 1;
      int durationToDefend = (objective.ContainsKey("DurationToDefend")) ? (int)objective["DurationToDefend"] : 0;
      string durationTypeStr = (objective.ContainsKey("DurationType")) ? objective["DurationType"].ToString() : "Rounds";
      string progressFormat = (objective.ContainsKey("ProgressFormat")) ? objective["ProgressFormat"].ToString() : "";
      string description = (objective.ContainsKey("Description")) ? objective["Description"].ToString() : "";
      string regionGuid = (objective.ContainsKey("RegionGuid") ? objective["RegionGuid"]?.ToString() : null);

      if (durationToDefend <= 0) {
        ObjectiveFactory.CreateDefendXUnitsForeverObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, progressFormat, description, requiredTagsOnUnit, numberOfUnitsToDefend, displayToUser, regionGuid);
      } else {
        DurationType durationType = (DurationType)Enum.Parse(typeof(DurationType), durationTypeStr);
        ObjectiveFactory.CreateDefendXUnitsObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, progressFormat, description, requiredTagsOnUnit, numberOfUnitsToDefend, durationToDefend, durationType, displayToUser, regionGuid);
      }
    }

    private void BuildDestroyXUnitsObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string[] requiredTagsOnUnit = (objective.ContainsKey("RequiredTagsOnUnit")) ? ((JArray)objective["RequiredTagsOnUnit"]).ToObject<string[]>() : null;
      string countMode = (objective.ContainsKey("CountMode")) ? objective["CountMode"]?.ToString() : "Fixed";
      bool countAllMatchingUnits = string.Equals(countMode, "AllMatchingUnits", StringComparison.OrdinalIgnoreCase);
      if (!string.IsNullOrWhiteSpace(countMode)
        && !countAllMatchingUnits
        && !string.Equals(countMode, "Fixed", StringComparison.OrdinalIgnoreCase)) {
        Main.Logger.LogWarning($"[ObjectiveBuilder] DestroyXUnits '{name}' has unrecognised CountMode '{countMode}'; defaulting to 'Fixed'.");
      }
      if (countAllMatchingUnits && (requiredTagsOnUnit == null || requiredTagsOnUnit.Length == 0 || Array.TrueForAll(requiredTagsOnUnit, string.IsNullOrWhiteSpace))) {
        Main.Logger.LogError($"[ObjectiveBuilder] DestroyXUnits '{name}' uses CountMode 'AllMatchingUnits' with empty RequiredTagsOnUnit; an empty tag set matches every combatant and building on the map.");
      }
      int numberOfUnitsToDestroy = (objective.ContainsKey("NumberOfUnitsToDestroy")) ? ((int)objective["NumberOfUnitsToDestroy"]) : 1;
      string requireEncounterStatKey = (objective.ContainsKey("RequireEncounterStatKey")) ? objective["RequireEncounterStatKey"]?.ToString() : null;
      int requireEncounterStatValue = (objective.ContainsKey("RequireEncounterStatValue")) ? (int)objective["RequireEncounterStatValue"] : 1;
      string progressFormat = (objective.ContainsKey("ProgressFormat")) ? objective["ProgressFormat"].ToString() : "";
      string description = (objective.ContainsKey("Description")) ? objective["Description"].ToString() : "";
      string regionGuid = (objective.ContainsKey("RegionGuid") ? objective["RegionGuid"]?.ToString() : null);

      ObjectiveFactory.CreateDestroyXUnitsObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, progressFormat, description, requiredTagsOnUnit, numberOfUnitsToDestroy, displayToUser, regionGuid, countAllMatchingUnits, requireEncounterStatKey, requireEncounterStatValue);
    }

    private void BuildDestroyXDestructiblesObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string regionGuid = objective["RegionGuid"].ToString();
      string countType = (objective.ContainsKey("CountType")) ? objective["CountType"].ToString() : "Number";
      int valueOfDestructiblesToDestroy = (objective.ContainsKey("ValueOfDestructiblesToDestroy")) ? ((int)objective["ValueOfDestructiblesToDestroy"]) : 1;
      string progressFormat = (objective.ContainsKey("ProgressFormat")) ? objective["ProgressFormat"].ToString() : "";
      string description = (objective.ContainsKey("Description")) ? objective["Description"].ToString() : "";

      ObjectiveCountType countTypeEnum = (ObjectiveCountType)Enum.Parse(typeof(ObjectiveCountType), countType);

      ObjectiveFactory.CreateDestroyXDestructiblesObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, progressFormat, description, regionGuid, countTypeEnum, valueOfDestructiblesToDestroy, displayToUser);
    }

    private void BuildTimerObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string durationTypeStr = objective.ContainsKey("DurationType") ? objective["DurationType"].ToString() : "Rounds";
      int durationToCount = objective.ContainsKey("DurationCount") ? (int)objective["DurationCount"] : 1;
      int repeatCount = objective.ContainsKey("RepeatAmount") ? (int)objective["RepeatAmount"] : 0;
      string durationToCompleteStr = objective.ContainsKey("DurationCompleteType") ? objective["DurationCompleteType"].ToString() : "IgnoreObjective";
      string progressFormat = objective.ContainsKey("ProgressFormat") ? objective["ProgressFormat"].ToString() : "";
      string description = objective.ContainsKey("Description") ? objective["Description"].ToString() : "";

      DurationType durationType = (DurationType)Enum.Parse(typeof(DurationType), durationTypeStr);
      DurationCompleteType durationToComplete = (DurationCompleteType)Enum.Parse(typeof(DurationCompleteType), durationToCompleteStr);

      ObjectiveFactory.CreateTimerObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, progressFormat, description, durationType, durationToCount, repeatCount, durationToComplete, displayToUser);
    }

    private void BuildArtilleryObjective(GameObject parent, JObject objective, string name, string title, string guid,
      bool isPrimaryObjectve, int priority, bool displayToUser, string contractObjectiveGuid) {

      string durationTypeStr = objective.ContainsKey("DurationType") ? objective["DurationType"].ToString() : "Rounds";
      int durationCount = objective.ContainsKey("DurationCount") ? (int)objective["DurationCount"] : 1;
      int repeatAmount = objective.ContainsKey("RepeatAmount") ? (int)objective["RepeatAmount"] : 0;
      string durationCompleteTypeStr = objective.ContainsKey("DurationCompleteType") ? objective["DurationCompleteType"].ToString() : "SucceedObjective";
      string progressFormat = objective.ContainsKey("ProgressFormat") ? objective["ProgressFormat"].ToString() : "";
      string description = objective.ContainsKey("Description") ? objective["Description"].ToString() : "";
      bool startTimerAtRoundEnd = objective.ContainsKey("StartTimerAtRoundEnd") && (bool)objective["StartTimerAtRoundEnd"];

      int damage = objective.ContainsKey("Damage") ? (int)objective["Damage"] : 0;
      int heatDamage = objective.ContainsKey("HeatDamage") ? (int)objective["HeatDamage"] : 0;
      int stabilityDamage = objective.ContainsKey("StabilityDamage") ? (int)objective["StabilityDamage"] : 0;

      string[] regionIDs = objective.ContainsKey("RegionIDs") ? ((JArray)objective["RegionIDs"]).ToObject<string[]>() : new string[0];
      string vfxTypeStr = objective.ContainsKey("VFXType") ? objective["VFXType"].ToString() : "None";
      bool automarkRegionAsDangerous = objective.ContainsKey("AutomarkRegionAsDangerous") && (bool)objective["AutomarkRegionAsDangerous"];
      bool forceShowRegionWhenActive = objective.ContainsKey("ForceShowRegionWhenActive") && (bool)objective["ForceShowRegionWhenActive"];

      DurationType durationType = (DurationType)Enum.Parse(typeof(DurationType), durationTypeStr);
      DurationCompleteType durationCompleteType = (DurationCompleteType)Enum.Parse(typeof(DurationCompleteType), durationCompleteTypeStr);
      BattleTech.ArtilleryVFXType vfxType = (BattleTech.ArtilleryVFXType)Enum.Parse(typeof(BattleTech.ArtilleryVFXType), vfxTypeStr);

      ObjectiveFactory.CreateArtilleryObjective(guid, parent, contractObjectiveGuid, name, title, isPrimaryObjectve, priority, displayToUser, progressFormat, description,
        durationType, durationCount, repeatAmount, durationCompleteType, startTimerAtRoundEnd, damage, heatDamage, stabilityDamage, regionIDs, vfxType, automarkRegionAsDangerous, forceShowRegionWhenActive);
    }
  }
}