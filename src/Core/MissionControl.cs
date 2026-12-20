using UnityEngine;

using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;

using HBS.Collections;

using MissionControl.Data;
using MissionControl.Logic;
using MissionControl.Rules;
using MissionControl.Utils;
using MissionControl.EncounterFactories;
using MissionControl.ContractTypeBuilders;
using MissionControl.Patches;
using MissionControl.Config;
using MissionControl.Interpolation;
using MissionControl.Result;
using MissionControl.EncounterNodes.CombatStates;

using Newtonsoft.Json.Linq;

namespace MissionControl {
  public class MissionControl {
    private static MissionControl instance;
    public static MissionControl Instance {
      get {
        if (instance == null) instance = new MissionControl();
        return instance;
      }
    }

    public API API { get; set; } = new API();
    public Metrics Metrics { get; set; } = new Metrics();

    public Contract CurrentContract { get; set; }
    public string ContractMapName { get; private set; }
    public string CurrentContractType { get; private set; } = "INVALID_UNSET";
    public ContractTypeValue CurrentContractTypeValue { get; private set; }

    public EncounterRules EncounterRules { get; private set; }
    public string EncounterRulesName { get; private set; }
    public GameObject EncounterLayerParentGameObject { get; private set; }
    public EncounterLayerParent EncounterLayerParent { get; private set; }
    public GameObject EncounterLayerGameObject { get; private set; }
    public EncounterLayerData EncounterLayerData { get; private set; }

    public Dictionary<string, EncounterObjectGameLogic> EncounterObjectDictionary { get; set; } = new Dictionary<string, EncounterObjectGameLogic>();

    public int PlayerLanceDropDifficultyValue { get; set; }
    public float PlayerLanceDropSkullRating { get; set; }
    public float PlayerLanceDropTonnage { get; set; }

    public TagSet EncounterTags { get; set; } = new TagSet();
    public StatCollection EncounterStats { get; set; } = new StatCollection();

    // Custom Contract Generated Data
    public List<string> CustomBuildingGuids = new List<string>();
    private readonly HashSet<string> customBuildingGuidSet = new HashSet<string>(StringComparer.Ordinal);
    private int customBuildingGuidSyncedCount = 0;
    public List<string> CustomDropshipsGuids = new List<string>();
    public Dictionary<string, Material> GeneratedMaterials = new Dictionary<string, Material>();
    // End Custom Contract GeneratedData

    public void RegisterCustomBuildingGuid(string guid) {
      if (string.IsNullOrEmpty(guid)) return;
      if (customBuildingGuidSyncedCount != CustomBuildingGuids.Count) {
        RefreshCustomBuildingGuidLookup();
      }
      if (customBuildingGuidSet.Add(guid)) {
        CustomBuildingGuids.Add(guid);
        customBuildingGuidSyncedCount = CustomBuildingGuids.Count;
      }
    }

    public void RefreshCustomBuildingGuidLookup() {
      customBuildingGuidSet.Clear();
      for (int i = 0; i < CustomBuildingGuids.Count; i++) {
        string g = CustomBuildingGuids[i];
        if (!string.IsNullOrEmpty(g)) customBuildingGuidSet.Add(g);
      }
      customBuildingGuidSyncedCount = CustomBuildingGuids.Count;
    }

    public bool IsCustomBuildingGuid(string guid) {
      if (string.IsNullOrEmpty(guid)) return false;
      if (customBuildingGuidSyncedCount != CustomBuildingGuids.Count) {
        RefreshCustomBuildingGuidLookup();
      }
      return customBuildingGuidSet.Contains(guid);
    }

    // Only populated for custom contract types
    public EncounterLayer_MDD EncounterLayerMDD { get; private set; }
    public bool IsCustomContractType { get; set; } = false;
    public List<object[]> QueuedBuildingMounts { get; set; } = new List<object[]>();
    public List<DelayResult> DelayResults { get; set; } = new List<DelayResult>();
    public CarryOverLanceStateGameLogic ActiveCarryOverLanceState { get; set; } = null;

    private Dictionary<string, string> CustomGameLogicData { get; set; } = new Dictionary<string, string>();

    public HexGrid HexGrid { get; private set; }

    public bool IsContractValid { get; private set; } = false;
    public bool IsMCLoadingFinished { get; set; } = false;
    public bool IsLoadingFromSave {
      get {
        if (UnityGameInstance.Instance.Game.Combat == null) return false;
        return UnityGameInstance.Instance.Game.Combat.IsLoadingFromSave;
      }
    }

    private Dictionary<string, List<Type>> AvailableEncounters = new Dictionary<string, List<Type>>();

    public Dictionary<ContractStats, object> ContractStats = new Dictionary<ContractStats, object>();

    // Used at Contract generation
    public StarSystem System { get; set; }
    public WeightedList<MapAndEncounters> PlayableMaps { get; set; }
    public Dictionary<int, List<ContractOverride>> PotentialContracts { get; set; } = new Dictionary<int, List<ContractOverride>>();
    // End

    private MissionControl() {
      LoadEncounterRules();
    }

    private void LoadEncounterRules() {
      AddEncounter("AmbushConvoy", typeof(AmbushConvoyEncounterRules));

      AddEncounter("Assassinate", typeof(AssassinateEncounterRules));

      AddEncounter("CaptureBase", typeof(CaptureBaseJointAssaultEncounterRules));
      AddEncounter("CaptureBase", typeof(CaptureBaseAidAssaultEncounterRules));

      AddEncounter("CaptureEscort", typeof(CaptureEscortAdditionalBlockersEncounterRules));

      AddEncounter("DefendBase", typeof(DefendBaseEncounterRules));

      AddEncounter("DestroyBase", typeof(DestroyBaseJointAssaultEncounterRules));
      AddEncounter("DestroyBase", typeof(DestroyBaseAidAssaultEncounterRules));

      AddEncounter("Rescue", typeof(RescueEncounterRules));

      AddEncounter("SimpleBattle", typeof(SimpleBattleEncounterRules));

      AddEncounter("FireMission", typeof(FireMissionEncounterRules));

      AddEncounter("AttackDefend", typeof(AttackDefendEncounterRules));

      AddEncounter("ThreeWayBattle", typeof(BattlePlusEncounterRules));

      // Custom Contract Types
      AddEncounter("Blackout", typeof(BlackoutEncounterRules));
      AddEncounter("HoldTheLine", typeof(HoldTheLineEncounterRules));
      AddEncounter("GuerillaWarfare", typeof(GuerillaWarfareEncounterRules));
      AddEncounter("ArtilleryAssault", typeof(ArtilleryAssaultEncounterRules));

      // Skirmish
      if (Main.Settings.DebugSkirmishMode) {
        AddEncounter("ArenaSkirmish", typeof(DebugArenaSkirmishEncounterRules));
      } else if (Main.Settings.EnableSkirmishMode) {
        AddEncounter("ArenaSkirmish", typeof(ArenaSkirmishEncounterRules));
      }
    }

    public void AddEncounter(string contractType, Type encounter) {
      if (!AvailableEncounters.ContainsKey(contractType)) AvailableEncounters.Add(contractType, new List<Type>());
      AvailableEncounters[contractType].Add(encounter);
    }

    public void ClearEncounters() {
      AvailableEncounters.Clear();
    }

    public void ClearEncounters(string contractType) {
      AvailableEncounters.Remove(contractType);
    }

    public List<string> GetAllContractTypes() {
      List<string> contractTypesWithSpecificEncounterRules = new List<string>(AvailableEncounters.Keys);
      List<string> customContractTypes = DataManager.Instance.GetCustomContractTypes();
      List<string> storyContractTypes = DataManager.Instance.GetStoryContractTypes();

      List<string> contractTypes = contractTypesWithSpecificEncounterRules.Union(customContractTypes).Union(storyContractTypes).ToList();
      return contractTypes;
    }

    public void InitSceneData() {
      CombatGameState combat = UnityGameInstance.BattleTechGame.Combat;
      if (HexGrid == null) HexGrid = ReflectionHelper.GetPrivateStaticField(typeof(WorldPointGameLogic), "_hexGrid") as HexGrid;

      if (!EncounterLayerParentGameObject) EncounterLayerParentGameObject = GameObject.Find("EncounterLayerParent");
      EncounterLayerParent = EncounterLayerParentGameObject.GetComponent<EncounterLayerParent>();

      EncounterLayerData = GetActiveEncounter();
      if (EncounterLayerData == null) { // If no EncounterLayer matches the Contract Type GUID, it's a custom contract type
        IsCustomContractType = true;
        EncounterLayerData = ConstructCustomContractType();
      } else {
        IsCustomContractType = false;
      }

      EncounterLayerGameObject = EncounterLayerData.gameObject;
      EncounterLayerData.CalculateEncounterBoundary();

      // If no Designer CarryOverLanceState node was registered, allow vanilla or custom contracts
      // to opt into default lance-state carryover via "MissionControl": { "CarryOverLanceState": true }.
      if (ActiveCarryOverLanceState == null && SaveSupport.LastLancePersistence.HasCarryOverLanceStateSetting(CurrentContract)) {
        Main.Logger.Log($"[MissionControl.InitSceneData] Enabling default CarryOverLanceState via MissionControl.{SaveSupport.LastLancePersistence.CARRY_OVER_LANCE_STATE_FIELD}.");
        ActiveCarryOverLanceState = CombatStateFactory.CreateCarryOverLanceState(
          EncounterLayerGameObject,
          "CombatState_CarryOverLanceState_FromContractOverride",
          Guid.NewGuid().ToString(),
          keepArmour: true,
          keepStructureAndLimbs: true,
          keepComponentDamage: true,
          keepAmmo: true,
          keepHeat: false,
          keepPilotInjuries: true,
          onlyIfSameDay: true
        );
      }
    }

    public void SetPreContractTypeInfo(Contract contract) {
      CurrentContract = contract;
      MetadataDatabase mdd = MetadataDatabase.Instance;
      EncounterLayerMDD = mdd.SelectEncounterLayerByGuid(CurrentContract.encounterObjectGuid);
      CurrentContractTypeValue = CurrentContract.ContractTypeValue;

      string type = CurrentContractTypeValue.Name;
      CurrentContractType = type;
    }

    private EncounterLayerData ConstructCustomContractType() {
      CurrentContract = UnityGameInstance.BattleTechGame.Combat.ActiveContract;
      MetadataDatabase mdd = MetadataDatabase.Instance;

      EncounterFactories.PropFoundationManager.Clear();
      EncounterFactories.PropTreeExclusionManager.ClearExclusions();
      EncounterDataManager.Instance.Reset();

      EncounterLayerMDD = mdd.SelectEncounterLayerByGuid(CurrentContract.encounterObjectGuid);
      CurrentContractTypeValue = CurrentContract.ContractTypeValue;

      var swLayer = Stopwatch.StartNew();
      EncounterLayerData = EncounterLayerFactory.CreateEncounterLayer(CurrentContract);
      EncounterLayerData.gameObject.transform.parent = EncounterLayerParent.transform;
      swLayer.Stop();
      EncounterDataManager.Instance.RecordLayerInitMs(swLayer.Elapsed.TotalMilliseconds);

      BuildConstructTypeEncounter(EncounterLayerData.gameObject);

      return EncounterLayerData;
    }

    private void BuildConstructTypeEncounter(GameObject encounterLayerGo) {
      CurrentContract = UnityGameInstance.BattleTechGame.Combat.ActiveContract;
      string contractTypeName = CurrentContract.ContractTypeValue.Name;

      if (DataManager.Instance.AvailableCustomContractTypeBuilds.ContainsKey(contractTypeName)) {
        var swMerge = Stopwatch.StartNew();
        JObject contractTypeBuild = DataManager.Instance.GetAvailableCustomContractTypeBuilds(contractTypeName, EncounterLayerMDD.EncounterLayerID);
        swMerge.Stop();
        EncounterDataManager.Instance.RecordJsonMergeMs(swMerge.Elapsed.TotalMilliseconds);

        DelayResults.Clear();
        ActiveCarryOverLanceState = null;
        CarryOverLanceStateGameLogic.ResetTransientTracking();
        ContractTypeBuilder contractTypeBuilder = new ContractTypeBuilder(encounterLayerGo, contractTypeBuild, contractTypeName);
        contractTypeBuilder.Build();
      } else {
        Main.Logger.LogError($"[MissionControl] Cannot build contract type of '{contractTypeName}'. No contract type build file exists.");
      }
    }

    public void SetContract(Contract contract) {
      Main.Logger.Log($"[MissionControl] Setting contract '{contract.Name}' for contract type '{contract.ContractTypeValue.Name}'");
      CurrentContract = contract;
      Metrics = new Metrics();
      DataManager.Instance.BackupContractOverriddeData();

      if (AllowMissionControl()) {
        Main.Logger.Log($"[MissionControl] Mission Control IS allowed to run. ");
        if (IsAnyStoryContract()) Main.Logger.Log($"[MissionControl] Contract is a Story contract {(IsInActiveFlashpointContract() ? "and it's being used in a Flashpoint." : "")}");
        if (IsAnyFlashpointContract()) Main.Logger.Log($"[MissionControl] Contract is a Flashpoint contract.");
        Main.Logger.Log($"[MissionControl] Player drop difficulty: '{PlayerLanceDropDifficultyValue}' (Skull value '{PlayerLanceDropSkullRating}')");
        Main.Logger.Log($"[MissionControl] Player drop tonnage: '{PlayerLanceDropTonnage}' tons");

        IsMCLoadingFinished = false;

        SetActiveAdditionalLances(contract);
        Main.Logger.Log($"[MissionControl] Contract map is '{contract.mapName}'");
        ContractMapName = contract.mapName;
        SetContractType(CurrentContract.ContractTypeValue);
        AiManager.Instance.ResetCustomBehaviourVariableScopes();
        if (!IsSkirmish()) CheckIfCommanderCastDefUsedInThisCombat();
      } else {
        Main.Logger.Log($"[MissionControl] Mission Control is NOT allowed to run.");
        EncounterRules = null;
        EncounterRulesName = null;
        SetFinishedLoading();
      }

      ContractStats.Clear();
      ClearOldCaches();
    }

    public void SetContractFromSave(Contract contract) {
      CurrentContract = contract;
      EncounterRules = null;
      EncounterRulesName = null;

      if (contract != null) {
        ContractMapName = contract.mapName;
        CurrentContractTypeValue = contract.ContractTypeValue;
        CurrentContractType = contract.ContractTypeValue != null ? contract.ContractTypeValue.Name : "INVALID_UNSET";
      } else {
        ContractMapName = null;
        CurrentContractTypeValue = null;
        CurrentContractType = "INVALID_UNSET";
      }
    }

    private void CheckIfCommanderCastDefUsedInThisCombat() {
      PilotCastInterpolator.Instance.DynamicTakenLanceUnitPositions.Clear();
      List<DialogueOverride> dialogueOverrides = CurrentContract.Override.dialogueList;

      foreach (DialogueOverride dialogueOverride in dialogueOverrides) {
        List<DialogueContentOverride> dialogueContentOverrides = dialogueOverride.dialogueContent;

        foreach (DialogueContentOverride dialogueContentOverride in dialogueContentOverrides) {
          if (dialogueContentOverride.selectedCastDefId == CustomCastDef.castDef_Commander) {
            Pilot commanderPilot = UnityGameInstance.Instance.Game.Simulation.Commander;
            PilotDef commanderPilotDef = commanderPilot.pilotDef;
            SpawnableUnit[] units = CurrentContract.Lances.GetLanceUnits(TeamUtils.PLAYER_TEAM_ID);

            for (int i = 0; i < units.Length; i++) {
              SpawnableUnit unit = units[i];

              if (unit.PilotId.ToUpperFirst() == commanderPilot.Description.Id.ToUpperFirst()) {
                PilotCastInterpolator.Instance.AddTakenPilotPosition("Player1", i + 1, null);
              }
            }
          }
        }
      }
    }

    public void SetFinishedLoading() {
      MissionControl.Instance.IsMCLoadingFinished = true;
      MissionControl.Instance.API = new API();
    }

    private void ClearOldCaches() {
      Main.Logger.Log($"[MissionControl] Clearing old caches");

      AssetBundleManagerGetAssetFromBundlePatch.ClearLookup();
      CustomGameLogicData.Clear();  // This might need to be moved up higher in the load order
    }

    public void SetActiveAdditionalLances(Contract contract) {
      if (Main.Settings.AdditionalLanceSettings.SkullValueMatters) {
        if (!IsSkirmish(contract) || (IsSkirmish(contract) && !Main.Settings.AdditionalLanceSettings.UseGeneralProfileForSkirmish)) {
          int difficulty = contract.Override.finalDifficulty;
          Main.LogDebug($"[MissionControl] Contract difficulty '{difficulty}' (Skull value '{(float)difficulty / 2f}')");
          if (Main.Settings.AdditionalLanceSettings.BasedOnVisibleSkullValue) {
            difficulty = contract.Override.GetUIDifficulty();
          }
          Main.LogDebug($"[MissionControl] Visible Contract difficulty '{contract.Override.GetUIDifficulty()}' (Skull value '{(float)contract.Override.GetUIDifficulty() / 2f}')");

          if (Main.Settings.AdditionalLances.ContainsKey(difficulty)) {
            Main.Logger.Log($"[MissionControl] Using AdditionalLances for difficulty '{difficulty}' (Skull value '{(float)difficulty / 2f}')");
            Main.Settings.ActiveAdditionalLances = Main.Settings.AdditionalLances[difficulty];
          } else {
            Main.Logger.Log($"[MissionControl] No AdditionalLance exists for difficulty '{difficulty}' (Skull value '{(float)difficulty / 2f}'). Using general config.");
            Main.Settings.ActiveAdditionalLances = Main.Settings.AdditionalLances[0];
          }
        } else {
          Main.Logger.Log($"[MissionControl] 'Use General Profile for Skirmish' is on. Using general config.");
          Main.Settings.ActiveAdditionalLances = Main.Settings.AdditionalLances[0];
        }
      } else {
        Main.Logger.Log($"[MissionControl] Skull value doesn't matter for AdditionalLances. Using general config.");
        Main.Settings.ActiveAdditionalLances = Main.Settings.AdditionalLances[0];
      }
    }

    public void SetContractSettingsOverride() {
      if (!IsSkirmish(CurrentContract)) {
        string contractId = CurrentContract.Override.ID;
        string type = IsAnyFlashpointContract() ? "flashpoint" : "contract";

        if (string.IsNullOrEmpty(contractId)) {
          Main.Logger.LogError($"[MissionControl] [SetContractSettingsOverride] 'contractId' is null or empty string. This indicates a badly created or corrupt BT contract override (contract json).");
          Main.Settings.ActiveContractSettings = new Config.ContractSettingsOverrides();
          return;
        }

        if (Main.Settings.ContractSettingsOverrides.ContainsKey(contractId)) {
          Main.Logger.Log($"[MissionControl] Setting a {type} MC settings override for '{contractId}'.");
          Main.Settings.ActiveContractSettings = Main.Settings.ContractSettingsOverrides[contractId];
        } else {
          Main.Logger.Log($"[MissionControl] No {type} MC settings override found for '{contractId}'.");
          Main.Settings.ActiveContractSettings = new Config.ContractSettingsOverrides();
        }
      } else {
        Main.Settings.ActiveContractSettings = new Config.ContractSettingsOverrides();
      }
    }

    /*
      Future proofed method to allow for string custom contract type names
      instead of relying only on the enum values
    */
    public void SetContractType(ContractTypeValue contractTypeValue) {
      if (AllowMissionControl()) {
        List<Type> encounters = null;

        string type = contractTypeValue.Name;
        CurrentContractType = type;

        if (AvailableEncounters.ContainsKey(type)) {
          encounters = AvailableEncounters[type];

          int index = UnityEngine.Random.Range(0, encounters.Count);
          Type selectedEncounter = encounters[index];
          Main.Logger.Log($"[MissionControl] Setting contract type to '{type}' and using Encounter Rule of '{selectedEncounter.Name}'");
          SetEncounterRule(selectedEncounter);
        } else {
          Main.Logger.Log($"[MissionControl] Unknown contract / encounter type of '{type}'. Using fallback ruleset.");
          SetEncounterRule(typeof(FallbackEncounterRules));
        }

        IsContractValid = true;
      } else {
        Main.Logger.Log($"[MissionControl] Mission Control is NOT allowed to run.");
        EncounterRules = null;
        EncounterRulesName = null;
        IsMCLoadingFinished = true;
      }
    }

    private void SetEncounterRule(Type encounterRules) {
      if (AllowMissionControl()) {
        EncounterRules = (EncounterRules)Activator.CreateInstance(encounterRules);
        EncounterRulesName = encounterRules.Name.Replace("EncounterRules", "");
        EncounterRules.Build();
        EncounterRules.ActivatePostFeatures();
      } else {
        Main.Logger.Log($"[MissionControl] Mission Control is NOT allowed to run.");
        EncounterRules = null;
        EncounterRulesName = null;
        IsMCLoadingFinished = true;
      }
    }

    public void RunEncounterRules(LogicBlock.LogicType type, RunPayload payload = null) {
      if (EncounterRules != null) {
        switch (type) {
          case LogicBlock.LogicType.RESOURCE_REQUEST: {
            EncounterRules.Run(LogicBlock.LogicType.RESOURCE_REQUEST, payload);
            break;
          }
          case LogicBlock.LogicType.CONTRACT_OVERRIDE_MANIPULATION: {
            EncounterRules.Run(LogicBlock.LogicType.CONTRACT_OVERRIDE_MANIPULATION, payload);
            break;
          }
          case LogicBlock.LogicType.ENCOUNTER_MANIPULATION: {
            EncounterRules.Run(LogicBlock.LogicType.ENCOUNTER_MANIPULATION, payload);
            break;
          }
          case LogicBlock.LogicType.REQUEST_LANCE_COMPLETE: {
            EncounterRules.Run(LogicBlock.LogicType.REQUEST_LANCE_COMPLETE, payload);
            break;
          }
          case LogicBlock.LogicType.SCENE_MANIPULATION: {
            EncounterRules.Run(LogicBlock.LogicType.SCENE_MANIPULATION, payload);
            break;
          }
          default: {
            Main.Logger.LogError($"[RunEncounterRules] Unknown type of '{type.ToString()}'");
            break;
          }
        }
      }
    }

    private EncounterLayerData GetActiveEncounter() {
      if (EncounterLayerData) return EncounterLayerData;

      Contract activeContract = UnityGameInstance.BattleTechGame.Combat.ActiveContract;
      string encounterObjectGuid = activeContract.encounterObjectGuid;  // Contract Type GUID
      EncounterLayerData selectedEncounterLayerData = EncounterLayerParent.GetLayerByGuid(encounterObjectGuid);

      return selectedEncounterLayerData;
    }

    public bool AreAdditionalLancesAllowed(string teamType) {
      // API-driven overrides everything
      if (API.HasOverriddenAdditionalLances(teamType)) return true;

      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.AdditionalLances_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.AdditionalLances_Enable);
      }

      if (Main.Settings.AdditionalLanceSettings.Enable) {
        bool areLancesAllowed = !Main.Settings.AdditionalLanceSettings.IsTeamDisabled(teamType);
        if (areLancesAllowed) areLancesAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.AdditionalLanceSettings.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.AdditionalLanceSettings.EnableForStory));
        if (areLancesAllowed) areLancesAllowed = Main.Settings.AdditionalLanceSettings.GetValidContractTypes().Contains(CurrentContractType);
        if (areLancesAllowed) areLancesAllowed = Main.Settings.AdditionalLanceSettings.DisableWhenMaxTonnage.AreLancesAllowed((int)this.CurrentContract.Override.lanceMaxTonnage);
        if (areLancesAllowed) areLancesAllowed = Main.Settings.ActiveAdditionalLances.GetValidContractTypes(teamType).Contains(CurrentContractType);

        Main.LogDebug($"[AreAdditionalLancesAllowed] for {teamType}: {areLancesAllowed}");
        return areLancesAllowed;
      }

      Main.Logger.Log($"[MissionControl] AdditionalLances are disabled.");
      return false;
    }

    public bool IsExtendedBoundariesAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.ExtendedBoundaries_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.ExtendedBoundaries_Enable);
      }

      if (Main.Settings.ExtendedBoundaries.Enable) {
        bool isExtendedBoundariesAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.ExtendedBoundaries.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.ExtendedBoundaries.EnableForStory));
        if (isExtendedBoundariesAllowed) isExtendedBoundariesAllowed = Main.Settings.ExtendedBoundaries.GetValidContractTypes().Contains(CurrentContractType);
        return isExtendedBoundariesAllowed;
      }
      return false;
    }

    public bool IsExtendedLancesAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.ExtendedLances_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.ExtendedLances_Enable);
      }

      if (Main.Settings.ExtendedLances.Enable) {
        bool isExtendedLancesAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.ExtendedLances.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.ExtendedLances.EnableForStory));
        if (isExtendedLancesAllowed) isExtendedLancesAllowed = Main.Settings.ExtendedLances.GetValidContractTypes().Contains(CurrentContractType);
        return isExtendedLancesAllowed;
      }
      return false;
    }

    public bool IsRandomSpawnsAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.RandomSpawns_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.RandomSpawns_Enable);
      }

      if (Main.Settings.RandomSpawns.Enable) {
        bool isRandomSpawnsAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.RandomSpawns.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.RandomSpawns.EnableForStory));
        if (isRandomSpawnsAllowed) isRandomSpawnsAllowed = Main.Settings.RandomSpawns.GetValidContractTypes().Contains(CurrentContractType);
        return isRandomSpawnsAllowed;
      }
      return false;
    }

    public bool IsDynamicWithdrawAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.DynamicWithdraw_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.DynamicWithdraw_Enable);
      }

      if (Main.Settings.DynamicWithdraw.Enable) {
        bool isDynamicWithdrawAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.DynamicWithdraw.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.DynamicWithdraw.EnableForStory));
        if (isDynamicWithdrawAllowed) isDynamicWithdrawAllowed = Main.Settings.DynamicWithdraw.GetValidContractTypes().Contains(CurrentContractType);
        if (isDynamicWithdrawAllowed) isDynamicWithdrawAllowed = !MissionControl.Instance.IsSkirmish();
        return isDynamicWithdrawAllowed;
      }
      return false;
    }

    public bool IsSkirmish(Contract contract) {
      return !contract.ContractTypeValue.IsSinglePlayerProcedural && contract.ContractTypeValue.IsSkirmish;
    }

    public bool IsHotDropProtectionAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.HotDropProtection_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.HotDropProtection_Enable);
      }

      if (Main.Settings.HotDropProtection.Enable) {
        bool isHotDropProtectionAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableFlashpointOverrides && Main.Settings.HotDropProtection.EnableForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableStoryOverrides && Main.Settings.HotDropProtection.EnableForStory));
        if (isHotDropProtectionAllowed) isHotDropProtectionAllowed = Main.Settings.HotDropProtection.GetValidContractTypes().Contains(CurrentContractType);
        return isHotDropProtectionAllowed;
      }
      return false;
    }

    public bool AreAdditionalPlayerMechsAllowed() {
      // Allow contract settings overrides to force their respective setting
      if (Main.Settings.ActiveContractSettings.Has(ContractSettingsOverrides.AdditionalPlayerMechs_Enable)) {
        return Main.Settings.ActiveContractSettings.GetBool(ContractSettingsOverrides.AdditionalPlayerMechs_Enable);
      }

      bool areAdditionalPlayerMechsAllowed = (!IsAnyFlashpointContract() && !IsAnyStoryContract()) || (IsAnyFlashpointContract() && Main.Settings.EnableAdditionalPlayerMechsForFlashpoints || (IsAnyStoryContract() && Main.Settings.EnableAdditionalPlayerMechsForStory));
      if (areAdditionalPlayerMechsAllowed) areAdditionalPlayerMechsAllowed = Main.Settings.AdditionalPlayerMechs;

      return areAdditionalPlayerMechsAllowed;
    }

    public bool IsSkirmish() {
      if (CurrentContract != null) {
        return IsSkirmish(CurrentContract);
      }

      if (UnityGameInstance.Instance.Game.Simulation == null) return true;

      return false;
    }

    public bool IsAnyFlashpointContract() {
      return this.CurrentContract.IsFlashpointContract || this.CurrentContract.IsFlashpointCampaignContract || IsInActiveFlashpointContract();
    }

    public bool IsInActiveFlashpointContract() {
      if (IsSkirmish()) return false;
      if (CurrentContract == null) {
        Main.Logger.LogError("[IsInActiveFlashpointContract] MC's CurrentContract is null. This is a possible mod conflict or a cascade error causing the CurrentContract never to be assigned in MC.");
        return false;
      }

      Flashpoint activeFlashpoint = UnityGameInstance.BattleTechGame.Simulation.ActiveFlashpoint;
      return activeFlashpoint?.ActiveContract?.encounterObjectGuid == this.CurrentContract.encounterObjectGuid;
    }

    public bool IsAnyStoryContract() {
      return this.CurrentContract.IsStoryContract || CurrentContract.IsRestorationContract;
    }

    public bool IsAnyStoryOrFlashpointContract() {
      return IsAnyStoryContract() || IsAnyFlashpointContract();
    }

    public bool ShouldUseElites(FactionDef faction, string teamType) {
      Config.Lance activeAdditionalLances = Main.Settings.ActiveAdditionalLances.GetActiveAdditionalLanceByTeamType(teamType);
      return Main.Settings.AdditionalLanceSettings.UseElites && activeAdditionalLances.EliteLances.ShouldEliteLancesBeSelected(faction);
    }

    private TeamOverride GetTeamOverrideFromTeamType(string teamType) {
      if (string.IsNullOrEmpty(teamType)) return null;

      ContractOverride contractOverride = CurrentContract?.Override;
      if (contractOverride == null) return null;

      switch (teamType.ToLowerInvariant()) {
        case "enemy":
          return CurrentContractType == "ArenaSkirmish" ? contractOverride.player2Team : contractOverride.targetTeam;
        case "allies":
          return contractOverride.employerTeam;
      }

      return null;
    }

    public FactionDef GetFactionFromTeamType(string teamType) {
      return GetTeamOverrideFromTeamType(teamType)?.FactionDef;
    }

    public string GetFactionKeyFromTeamType(string teamType) {
      TeamOverride teamOverride = GetTeamOverrideFromTeamType(teamType);
      if (teamOverride == null) return null;

      FactionValue defFactionValue = teamOverride.FactionDef?.FactionValue;
      if (defFactionValue != null && !defFactionValue.IsInvalidUnset && !string.IsNullOrEmpty(defFactionValue.Name)) {
        return defFactionValue.Name;
      }

      FactionValue teamFactionValue = teamOverride.FactionValue;
      if (teamFactionValue != null && !teamFactionValue.IsInvalidUnset && !string.IsNullOrEmpty(teamFactionValue.Name)) {
        return teamFactionValue.Name;
      }

      if (!string.IsNullOrEmpty(teamOverride.faction) && !string.Equals(teamOverride.faction, "INVALID_UNSET", StringComparison.OrdinalIgnoreCase)) {
        return teamOverride.faction;
      }

      return null;
    }

    public int GetEffectiveExtendedLanceSizeForTeam(string teamType, string factionKey) {
      if (!IsExtendedLancesAllowed()) return 4;

      if (string.Equals(teamType, "enemy", StringComparison.OrdinalIgnoreCase) && CurrentContractType == "ArenaSkirmish") {
        return 4;
      }

      ContractSettingsOverrides activeContractSettings = Main.Settings.ActiveContractSettings;
      if (activeContractSettings != null) {
        string lanceSizeOverrideKey = null;
        if (string.Equals(teamType, "enemy", StringComparison.OrdinalIgnoreCase)) {
          lanceSizeOverrideKey = activeContractSettings.Has(ContractSettingsOverrides.ExtendedLances_TargetLanceSizeOverride)
            ? ContractSettingsOverrides.ExtendedLances_TargetLanceSizeOverride
            : ContractSettingsOverrides.ExtendedLances_EnemyLanceSizeOverride;
        } else if (string.Equals(teamType, "allies", StringComparison.OrdinalIgnoreCase)) {
          lanceSizeOverrideKey = activeContractSettings.Has(ContractSettingsOverrides.ExtendedLances_EmployerLanceSizeOverride)
            ? ContractSettingsOverrides.ExtendedLances_EmployerLanceSizeOverride
            : ContractSettingsOverrides.ExtendedLances_AllyLanceSizeOverride;
        }

        if (!string.IsNullOrEmpty(lanceSizeOverrideKey) && activeContractSettings.Has(lanceSizeOverrideKey)) {
          int lanceSizeOverride = activeContractSettings.GetInt(lanceSizeOverrideKey);
          if (lanceSizeOverride > -1) {
            return lanceSizeOverride;
          }
        }
      }

      if (string.IsNullOrEmpty(factionKey)) return 4;

      return Main.Settings.ExtendedLances.GetFactionLanceSize(factionKey);
    }

    public bool IsExtendedLancesActiveForTeam(string teamType, string factionKey) {
      return GetEffectiveExtendedLanceSizeForTeam(teamType, factionKey) > 4;
    }

    public bool IsExtendedLanceLargerThanOpposingTeam(string teamType, string factionKey) {
      string opposingTeamType = null;
      if (string.Equals(teamType, "enemy", StringComparison.OrdinalIgnoreCase)) {
        opposingTeamType = "allies";
      } else if (string.Equals(teamType, "allies", StringComparison.OrdinalIgnoreCase)) {
        opposingTeamType = "enemy";
      }

      if (string.IsNullOrEmpty(opposingTeamType)) return false;

      int teamLanceSize = GetEffectiveExtendedLanceSizeForTeam(teamType, factionKey);
      string opposingFactionKey = GetFactionKeyFromTeamType(opposingTeamType);
      int opposingLanceSize = GetEffectiveExtendedLanceSizeForTeam(opposingTeamType, opposingFactionKey);

      return teamLanceSize > opposingLanceSize;
    }

    public int GetPlayerDropUnitCount() {
      if (CurrentContract?.Lances == null) return 0;

      return CurrentContract.Lances.LanceCount(EncounterRules.PLAYER_TEAM_ID)
        + CurrentContract.Lances.LanceCount(EncounterRules.EMPLOYER_TEAM_ID);
    }

    public bool IsExtendedLanceLargerThanPlayerDrop(string teamType, string factionKey) {
      int playerDropCount = GetPlayerDropUnitCount();
      if (playerDropCount <= 0) return false;

      int teamLanceSize = GetEffectiveExtendedLanceSizeForTeam(teamType, factionKey);
      return teamLanceSize > playerDropCount;
    }

    public bool AllowMissionControl(bool SkipFromSaveCheck = false) {
      if (CurrentContract == null) return false;

      if (!SkipFromSaveCheck) {
        if (IsLoadingFromSave) return false;
      }

      // Allow for story contracts that manually override contracts - even if story settings are off
      // Unsure if I want to allow this or not. Story missions are very strict for good reason
      // if (IsAnyStoryContract() && Main.Settings.ActiveContractSettings.Enabled) return true;

      // Allow for story contracts that have overrides or player lances allowed
      if (IsAnyStoryContract() && (Main.Settings.EnableStoryOverrides || Main.Settings.EnableAdditionalPlayerMechsForStory)) return true;

      // Allow for flashpoints contracts that manually override flashpoints - even if flashpoint settings are off
      if (IsAnyFlashpointContract() && Main.Settings.ActiveContractSettings.Enabled) return true;

      // Allow for flashpoint contracts that have overrides or player lances allowed
      if (IsAnyFlashpointContract() && (Main.Settings.EnableFlashpointOverrides || Main.Settings.EnableAdditionalPlayerMechsForFlashpoints)) return true;

      // Allow for procedural contracts
      if (!IsAnyFlashpointContract() && !IsAnyStoryContract()) return true;

      // Otherwise disable Mission Control
      return false;
    }

    public bool IsDroppingCustomControlledPlayerLance() {
      SpawnableUnit[] units = CurrentContract.Lances.GetLanceUnits(EncounterRules.EMPLOYER_TEAM_ID);
      if (units.Length > 0) return true;

      units = CurrentContract.Lances.GetLanceUnits(EncounterRules.PLAYER_TEAM_ID);
      return units.Length > 4;
    }

    public string GetGameLogicData(string key) {
      if (CustomGameLogicData.TryGetValue(key, out string value)) {
        return value;
      }
      return null;
    }

    public void SetGameLogicData(string key, string value) {
      CustomGameLogicData[key] = value;
    }

    public void RemoveGameLogicData(string key) {
      CustomGameLogicData.Remove(key);
    }

    public void ResetGameLogicData() {
      CustomGameLogicData.Clear();
    }

    public Dictionary<string, string> GetAllGameLogicData() {
      return new Dictionary<string, string>(CustomGameLogicData);
    }

    public void OnCombatDestroyed() {
      Main.LogDebug("[MissionControl.OnCombatDestroyed] Clearing specific data");
      PilotCastInterpolator.Instance.Reset();
      DataManager.Instance.ResetBetweenContracts();
      EncounterTags.Clear();
      EncounterStats.Reset(true);
      SaveSupport.CombatStatePersistence.Clear(UnityGameInstance.BattleTechGame.Simulation);
      AssetBundleLoader.UnloadPropBundles();
      BTAssetReader.Unity.GameAssetProvider.Instance.UnloadAll();
      BTAssetReader.Unity.CustomModelProvider.Instance.ClearAll();
      EncounterFactories.PropFoundationManager.Clear();
      EncounterFactories.PropTreeExclusionManager.ResetForNewScene();
      EncounterDataManager.Instance.Reset();
      CustomBuildingGuids.Clear();
      customBuildingGuidSet.Clear();
      customBuildingGuidSyncedCount = 0;
      CustomDropshipsGuids.Clear();
      EncounterObjectDictionary.Clear();
      QueuedBuildingMounts.Clear();
      DelayResults.Clear();
      ActiveCarryOverLanceState = null;
      CarryOverLanceStateGameLogic.ResetTransientTracking();
      Patches.ElementManagerRefreshCommandBufferPatch.ResetDiagnostics();
      SaveSupport.LastLancePersistence.DiscardPendingSnapshot();
      SaveSupport.NextContractPersistence.DiscardPending();
      TeamActivationRedirect.Clear();
      ResetGameLogicData();

      EncounterRules = null;
      EncounterRulesName = null;
      CurrentContract = null;
      ContractMapName = null;
      CurrentContractType = "INVALID_UNSET";
      CurrentContractTypeValue = null;
      EncounterLayerMDD = null;
      IsCustomContractType = false;

      foreach (Material mat in GeneratedMaterials.Values) {
        MonoBehaviour.Destroy(mat);
      }
      GeneratedMaterials.Clear();
    }
  }
}