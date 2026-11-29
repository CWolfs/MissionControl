using UnityEngine;

using System;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Threading;
using System.Globalization;
using System.Collections;
using System.Collections.Generic;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;
using BattleTech.Assetbundles;

using HBS.Data;

using MissionControl.Data;
using MissionControl.Config;
using MissionControl.Messages;
using MissionControl.Utils;

namespace MissionControl {
  public class DataManager {
    private static DataManager instance;
    public static DataManager Instance {
      get {
        if (instance == null) instance = new DataManager();
        return instance;
      }
    }

    private string ModTekVersion { get; set; }
    private bool IsModTekVersion1 { get; set; } = true;

    public bool HasLoadedDeferredDefs { get; private set; } = false;
    public string ModDirectory { get; private set; }
    public List<string> CustomDataModDirectories { get; private set; } = new List<string>(); // Other mods with an 'mcData' folder
    private Dictionary<string, MLanceOverride> LanceOverrides { get; set; } = new Dictionary<string, MLanceOverride>();

    private List<string> Genders = new List<string> { "Male", "Female", "Unspecified" };
    private Dictionary<string, Dictionary<string, List<string>>> FirstNames = new Dictionary<string, Dictionary<string, List<string>>>(); // e.g. <Male, <FactionName, [list of names]>>
    private Dictionary<string, List<string>> LastNames = new Dictionary<string, List<string>>();  // e.g. <All, [list of names]>
    private Dictionary<string, List<string>> Ranks = new Dictionary<string, List<string>>();      // e.g. <FactionName, [list of ranks]>
    private Dictionary<string, List<string>> Portraits = new Dictionary<string, List<string>>();  // e.g. <Male, [list of male portraits]
    public Dictionary<string, Sprite> GeneratedPortraits = new Dictionary<string, Sprite>();     // e.g. <{pilotDef.Description.Id}, Sprite>
    public HashSet<string> UnresolvedGeneratedPortraits = new HashSet<string>(StringComparer.Ordinal);
    public Dictionary<string, Sprite> DiskLoadedPortraitSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
    private readonly Dictionary<Texture2D, Sprite> TextureWrapperPortraitSprites = new Dictionary<Texture2D, Sprite>();
    public HashSet<string> PendingAsyncPortraitLoads = new HashSet<string>(StringComparer.Ordinal);
    public Dictionary<string, HashSet<string>> PendingPortraitCacheKeysByResource = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

    public Dictionary<string, Dictionary<string, JObject>> AvailableCustomContractTypeBuilds { get; set; } = new Dictionary<string, Dictionary<string, JObject>>();
    private Dictionary<string, List<ContractTypeValue>> AvailableCustomContractTypes = new Dictionary<string, List<ContractTypeValue>>();
    public Dictionary<string, ContractTypeMetadata> AvailableContractTypeMetadata = new Dictionary<string, ContractTypeMetadata>();

    private Dictionary<string, Dictionary<string, List<string>>> Dialogue = new Dictionary<string, Dictionary<string, List<string>>>();

    // Props
    public Dictionary<string, PropModelDef> ModelDefs = new Dictionary<string, PropModelDef>();
    public Dictionary<string, PropDropshipDef> DropshipDefs = new Dictionary<string, PropDropshipDef>();
    public Dictionary<string, PropBuildingDef> BuildingDefs = new Dictionary<string, PropBuildingDef>();
    public Dictionary<string, PropStructureDef> StructureDefs = new Dictionary<string, PropStructureDef>();
    public Dictionary<string, PropDestructibleFlimsyDef> DestructibleDefs = new Dictionary<string, PropDestructibleFlimsyDef>();
    public Dictionary<string, PropDecalDef> DecalDefs = new Dictionary<string, PropDecalDef>();

    // Reserved IDs tracking
    private Dictionary<string, List<ReservedIdEntry>> ReservedIdMap = new Dictionary<string, List<ReservedIdEntry>>();
    public List<ReservedIdEntry> DetectedClashes { get; private set; } = new List<ReservedIdEntry>();

    // Data backup
    private ContractOverride BackedUpContractOverride = null;
    private Dictionary<string, List<LanceOverride>> ContractOverrideLanceOverrideBackup = new Dictionary<string, List<LanceOverride>>();
    private List<ObjectiveOverride> ContractOverrideObjectiveOverrideBackup = new List<ObjectiveOverride>();

    JsonSerializerSettings serialiserSettings = new JsonSerializerSettings() {
      TypeNameHandling = TypeNameHandling.All,
      Culture = CultureInfo.InvariantCulture
    };

    private DataManager() { }

    public void Init(string modDirectory) {
      ModDirectory = modDirectory;
      LoadSettingsOverrides();
      LoadLanceOverrides();
      LoadContractConfigOverrides(ModDirectory);
      LoadRuntimeCastData();
      LoadPropData($"{ModDirectory}/props");
      try {
        string indexCachePath = Path.Combine(ModDirectory, "cache", "bt-asset-index.bin");
        BTAssetReader.Unity.GameAssetProvider.Instance.Initialize(Application.dataPath, indexCachePath, Main.LogDebug, Main.Logger.LogWarning);
      } catch (Exception ex) {
        Main.Logger.LogWarning($"[DataManager.Init] Could not pre-initialise GameAssetProvider: {ex.Message}");
      }
      InjectMessageScopes();

      ModTekVersion = GetAssemblyByName("ModTek").GetName().Version.ToString();
      IsModTekVersion1 = ModTekVersion.Substring(0, 1) == "1" || ModTekVersion.Substring(0, 1) == "0";
    }

    public void SubscribeDeferredDefs() {
      RunActionWhenDataManagerIsOrBecomesIdle(LoadDeferredDefs);
    }

    private void RunActionWhenDataManagerIsOrBecomesIdle(Action action, Action stillLoadingAction = null) {
      var dataManager = UnityGameInstance.BattleTechGame.DataManager;
      if (dataManager.IsLoading) {
        Main.LogDebug($"[DataManager.RunActionWhenDataManagerIsOrBecomesIdle] DataManager IS currently loading. Deferring load.");
        stillLoadingAction?.Invoke();
        UnityGameInstance.BattleTechGame.MessageCenter.AddFiniteSubscriber(
            MessageCenterMessageType.DataManagerLoadCompleteMessage,
            _ => {
              if (dataManager.IsLoading) {
                stillLoadingAction?.Invoke();
                return false;
              }
              action();
              return true;
            }
        );
      } else {
        action();
      }
    }

    private void LoadDeferredDefs() {
      Main.LogDebug($"[DataManager.LoadDeferredDefs] Loading Deferred Defs");
      Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

      // LoadVehicleDefs();
      LoadMechDefs();
      LoadPilotDefs();
      LoadCustomContractTypeBuilds();

      if (IsModTekVersion1) {
        Main.LogDebug($"[DataManager.SubscribeDeferredDefs] ModTek v1 version so loading EncounterLayers manually.");
        LoadCustomContractTypesV1();
      } else {
        Main.LogDebug($"[DataManager.SubscribeDeferredDefs] ModTek v2+ version so EncounterLayers already loaded by ModTek.");
        LoadCustomContractTypes();
      }

      LoadReservedIds();
      ValidateReservedIdClashes();

      // Display popup if clashes detected
      if (DetectedClashes.Count > 0) {
        UiManager.Instance.ShowReservedIdClashWarning(DetectedClashes);
      }

      HasLoadedDeferredDefs = true;
    }

    private Assembly GetAssemblyByName(string name) {
      return AppDomain.CurrentDomain.GetAssemblies().
             SingleOrDefault(assembly => assembly.GetName().Name == name);
    }

    private void LoadContractConfigOverrides(string dataDirectoryPath) {
      string contractsDirectory = $"{dataDirectoryPath}/config/Contracts/";
      string flashpointsDirectory = $"{dataDirectoryPath}/config/Flashpoints/";

      if (Directory.Exists(contractsDirectory)) {
        LoadContractConfigOverridesByDirectory(contractsDirectory);
      }

      if (Directory.Exists(flashpointsDirectory)) {
        LoadContractConfigOverridesByDirectory(flashpointsDirectory);
      }
    }

    private void LoadContractConfigOverridesByDirectory(string directory) {
      foreach (string file in Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories)) {
        string rawSettingsOverride = File.ReadAllText(file);
        string fileName = Path.GetFileNameWithoutExtension(file.Substring(file.LastIndexOf("/")));
        Main.LogDebug($"[DataManager.LoadContractConfigOverrides] Loading contract (and flashpoint contract) settings override for '{fileName}'");
        JObject settingsOverrides = JsonConvert.DeserializeObject<JObject>(rawSettingsOverride, serialiserSettings);
        Main.Settings.ContractSettingsOverrides[fileName] = new ContractSettingsOverrides() { Properties = settingsOverrides };
      }
    }

    private void LoadSettingsOverrides() {
      Settings settings = Main.Settings;

      SettingsOverride modpackSettingsOverrides = new SettingsOverride(Main.Path, "modpack");
      modpackSettingsOverrides.LoadOverrides(settings);

      SettingsOverride userSettingsOverrides = new SettingsOverride(Main.Path, "user");
      userSettingsOverrides.LoadOverrides(settings);
    }

    private string GetModsFolderPath() {
      if (string.IsNullOrEmpty(ModDirectory)) return null;

      DirectoryInfo current = new DirectoryInfo(ModDirectory).Parent;
      while (current != null) {
        if (string.Equals(current.Name, "Mods", StringComparison.OrdinalIgnoreCase)) {
          return current.FullName;
        }
        current = current.Parent;
      }

      return new DirectoryInfo(ModDirectory).Parent?.FullName;
    }

    private List<string> FindCustomDataDirectories(string btModsPath) {
      List<string> mcDataDirectories = new List<string>();
      if (string.IsNullOrEmpty(btModsPath) || !Directory.Exists(btModsPath)) return mcDataDirectories;

      string searchType = Main.Settings.CustomData.SearchType ?? "ShallowFromModsFolder";

      if (searchType.StartsWith("Shallow", StringComparison.OrdinalIgnoreCase)) {
        foreach (string modDirectory in Directory.EnumerateDirectories(btModsPath)) {
          foreach (string subDir in Directory.EnumerateDirectories(modDirectory)) {
            if (string.Equals(Path.GetFileName(subDir), "mcData", StringComparison.OrdinalIgnoreCase)) {
              mcDataDirectories.Add(subDir);
            }
          }
        }
      } else if (searchType.StartsWith("Deep", StringComparison.OrdinalIgnoreCase)) {
        foreach (string subDir in Directory.EnumerateDirectories(btModsPath, "*", SearchOption.AllDirectories)) {
          if (string.Equals(Path.GetFileName(subDir), "mcData", StringComparison.OrdinalIgnoreCase)) {
            mcDataDirectories.Add(subDir);
          }
        }
      } else {
        Main.Logger.LogWarning($"[DataManager] Unknown CustomData.SearchType '{searchType}'");
      }

      return mcDataDirectories;
    }

    private void LoadCustomContractTypeBuilds() {
      LoadCustomContractTypeBuilds($"{ModDirectory}/contractTypeBuilds/");

      // Search for any other mods that have an 'mcData' folder - and look in that to load custom contract type builds
      if (Main.Settings.CustomData.Search) {
        Main.LogDebug("[DataManager] Searching for custom 'mcData' folders in other mods");

        string btModsPath = GetModsFolderPath();
        if (string.IsNullOrEmpty(btModsPath) || !Directory.Exists(btModsPath)) {
          Main.Logger.LogWarning($"[DataManager] Could not resolve Mods folder path from '{ModDirectory}'");
          return;
        }
        Main.LogDebug("[DataManager] Found mods folder path at: " + btModsPath);

        foreach (string mcDataPath in FindCustomDataDirectories(btModsPath)) {
          string modDirectory = Directory.GetParent(mcDataPath)?.FullName;
          if (string.IsNullOrEmpty(modDirectory)) continue;

          Main.LogDebug($"[DataManager] Found mod with 'mcData' folder. Loading from mod '{Path.GetFileName(modDirectory)}'");
          if (!CustomDataModDirectories.Contains(modDirectory)) CustomDataModDirectories.Add(modDirectory);

          string contractTypeBuildsPath = Path.Combine(mcDataPath, "contractTypeBuilds");
          if (Directory.Exists(contractTypeBuildsPath)) {
            LoadCustomContractTypeBuilds(contractTypeBuildsPath);
          }

          string customPropsPath = Path.Combine(mcDataPath, "props");
          if (Directory.Exists(customPropsPath)) {
            LoadPropData(customPropsPath);
          }

          LoadContractConfigOverrides(mcDataPath);
        }
      }
    }

    // Resolves a mod-relative path (e.g. 'sprites/Portraits/my_portrait.png') against MissionControl first, then any mod with an 'mcData' folder
    public string ResolveModFilePath(string relativePath) {
      if (string.IsNullOrEmpty(relativePath)) return null;
      return ResolveModFilePath(new string[] { relativePath });
    }

    // Resolves candidate mod-relative paths in priority order within each mod directory (MissionControl first, then 'mcData' mods)
    public string ResolveModFilePath(string[] relativePaths) {
      if (relativePaths == null || relativePaths.Length == 0) return null;

      foreach (string relativePath in relativePaths) {
        if (string.IsNullOrEmpty(relativePath)) continue;
        string path = Utilities.PathUtils.AppendPath(ModDirectory, relativePath, false);
        if (File.Exists(path)) return path;
      }

      foreach (string modDirectory in CustomDataModDirectories) {
        foreach (string relativePath in relativePaths) {
          if (string.IsNullOrEmpty(relativePath)) continue;
          string path = Utilities.PathUtils.AppendPath(modDirectory, relativePath, false);
          if (File.Exists(path)) return path;
        }
      }

      return null;
    }

    private void LoadCustomContractTypeBuilds(string path) {
      if (!Directory.Exists(path)) return;
      foreach (string directory in Directory.GetDirectories(path)) {
        if (File.Exists($"{directory}/common.jsonc")) {
          string contractTypeBuildCommonSource = File.ReadAllText($"{directory}/common.jsonc");
          JObject contractTypeCommonBuild = JsonConvert.DeserializeObject<JObject>(contractTypeBuildCommonSource, serialiserSettings);
          string contractTypeName = (string)contractTypeCommonBuild["Key"];
          Main.LogDebug($"[DataManager.LoadCustomContractTypeBuilds] Loading contract type build '{contractTypeName}'");

          if (AvailableCustomContractTypeBuilds.ContainsKey(contractTypeName)) {
            Main.Logger.LogError($"[DataManager.LoadCustomContractTypeBuilds] Duplicate contract type build key of '{contractTypeName}' was detected. Skipping duplicate in '{directory}'.");
            continue;
          }

          JObject metadataObject = contractTypeCommonBuild.ContainsKey("Metadata") ? (JObject)contractTypeCommonBuild["Metadata"] : null;
          ContractTypeMetadata metadata = metadataObject?.ToObject<ContractTypeMetadata>();
          AvailableContractTypeMetadata.Add(contractTypeName, metadata);
          if (metadata == null) {
            Main.Logger.LogError($"[VIOLATION] !!!! CONTRACT TYPE '{contractTypeName}' HAS NO METADATA. THIS IS INVALID! ALL CONTRACT TYPES SHOULD CLEARLY DISPLAY METADATA INCLUDING AUTHORS AND CONTRIBUTORS !!!!");
          } else {
            Main.Logger.Log($"[DataManager] Loaded metadata for '{contractTypeName}'");
          }

          Dictionary<string, JObject> contractTypeMapBuilds = new Dictionary<string, JObject>();
          AvailableCustomContractTypeBuilds.Add(contractTypeName, contractTypeMapBuilds);

          foreach (string file in Directory.GetFiles(directory, "*.json*", SearchOption.AllDirectories)) {
            string contractTypeBuildMapSource = File.ReadAllText(file);
            JObject contractTypeMapBuild = JsonConvert.DeserializeObject<JObject>(contractTypeBuildMapSource, serialiserSettings);
            string fileName = Path.GetFileNameWithoutExtension(file);

            if (fileName == "common" || contractTypeMapBuild.ContainsKey("EncounterLayerId")) {
              string encounterLayerId = (fileName == "common") ? fileName : (string)contractTypeMapBuild["EncounterLayerId"];
              Main.LogDebug($"[DataManager.LoadCustomContractTypeBuilds] Loaded contract type map build '{contractTypeName}/{fileName}' with encounterLayerId '{encounterLayerId}'");

              if (contractTypeMapBuilds.ContainsKey(encounterLayerId)) {
                Main.Logger.LogError($"[DataManager.LoadCustomContractTypeBuilds] Duplicate contract type override build key of '{encounterLayerId}' in file '{file}' was detected. Skipping duplicate.");
                continue;
              }

              contractTypeMapBuilds.Add(encounterLayerId, contractTypeMapBuild);
            } else {
              Main.Logger.LogError($"[DataManager.LoadCustomContractTypeBuilds] Unable to load contract type map build file '{fileName}' for contract type '{contractTypeName}' because no 'EncounterLayerId' exists");
            }
          }
        } else {
          Main.Logger.LogWarning($"[DataManager.LoadCustomContractTypeBuilds] Directory exists for contract type but no common.jsonc exists. Probably bad data or WIP contract type build - {directory}");
        }
      }
    }

    public List<string> GetCustomContractTypes() {
      List<string> customContractTypeNames = new List<string>();
      MetadataDatabase mdd = MetadataDatabase.Instance;
      List<ContractType_MDD> contractTypes = mdd.GetCustomContractTypes();

      foreach (ContractType_MDD contractType in contractTypes) {
        customContractTypeNames.Add(contractType.Name);
      }

      return customContractTypeNames;
    }

    private void LoadReservedIds() {
      if (Main.Settings.CustomData.Search) {
        Main.LogDebug("[DataManager.LoadReservedIds] Searching for reserved-ids.json in other mods");

        string btModsPath = GetModsFolderPath();
        if (string.IsNullOrEmpty(btModsPath) || !Directory.Exists(btModsPath)) {
          Main.Logger.LogWarning($"[DataManager.LoadReservedIds] Could not resolve Mods folder path from '{ModDirectory}'");
          return;
        }

        foreach (string mcDataPath in FindCustomDataDirectories(btModsPath)) {
          string modDirectory = Directory.GetParent(mcDataPath)?.FullName;
          string modName = !string.IsNullOrEmpty(modDirectory) ? Path.GetFileName(modDirectory) : mcDataPath;
          string reservedIdsPath = Path.Combine(mcDataPath, "contractTypeBuilds", "reserved-ids.json");
          if (File.Exists(reservedIdsPath)) {
            Main.LogDebug($"[DataManager.LoadReservedIds] Found reserved-ids.json in mod '{modName}'");
            LoadReservedIdsFile(reservedIdsPath, modName);
          }
        }
      }
    }

    private void LoadReservedIdsFile(string filePath, string modName) {
      try {
        string jsonContent = File.ReadAllText(filePath);
        Dictionary<string, string> reservedIds = JsonConvert.DeserializeObject<Dictionary<string, string>>(jsonContent, serialiserSettings);

        if (reservedIds == null) {
          Main.Logger.LogWarning($"[DataManager.LoadReservedIdsFile] Failed to parse reserved-ids.json for mod '{modName}'");
          return;
        }

        Main.LogDebug($"[DataManager.LoadReservedIdsFile] Loading {reservedIds.Count} reserved ID(s) from mod '{modName}'");

        foreach (var kvp in reservedIds) {
          string id = kvp.Key;
          string contractTypeName = kvp.Value;

          if (!ReservedIdMap.ContainsKey(id)) {
            ReservedIdMap[id] = new List<ReservedIdEntry>();
          }

          ReservedIdEntry entry = new ReservedIdEntry(modName, id, contractTypeName);
          ReservedIdMap[id].Add(entry);

          Main.LogDebug($"[DataManager.LoadReservedIdsFile] Registered ID '{id}' -> '{contractTypeName}' for mod '{modName}'");
        }
      } catch (Exception e) {
        Main.Logger.LogError($"[DataManager.LoadReservedIdsFile] Error loading reserved-ids.json from '{filePath}': {e.Message}");
      }
    }

    public void ValidateReservedIdClashes() {
      Main.LogDebug("[DataManager.ValidateReservedIdClashes] Checking for reserved ID clashes");
      DetectedClashes.Clear();

      foreach (var kvp in ReservedIdMap) {
        string id = kvp.Key;
        List<ReservedIdEntry> entries = kvp.Value;

        // Any duplicate ID is a clash, regardless of contract type name
        if (entries.Count > 1) {
          Main.Logger.LogWarning($"[DataManager.ValidateReservedIdClashes] CLASH DETECTED for ID '{id}':");
          foreach (var entry in entries) {
            Main.Logger.LogWarning($"  - {entry.ModName}: {entry.ContractTypeName}");
            DetectedClashes.Add(entry);
          }
        }
      }

      if (DetectedClashes.Count > 0) {
        int clashingIdCount = ReservedIdMap.Count(kvp => kvp.Value.Count > 1);
        Main.Logger.LogWarning($"[DataManager.ValidateReservedIdClashes] Found {clashingIdCount} clashing ID(s) involving {DetectedClashes.Count} entries");
      } else {
        Main.LogDebug("[DataManager.ValidateReservedIdClashes] No reserved ID clashes detected");
      }
    }

    public List<string> GetStoryContractTypes() {
      List<string> storyContractTypeNames = new List<string>();
      MetadataDatabase mdd = MetadataDatabase.Instance;
      List<ContractType_MDD> contractTypes = mdd.GetStoryContractTypes();

      foreach (ContractType_MDD contractType in contractTypes) {
        storyContractTypeNames.Add(contractType.Name);
      }

      return storyContractTypeNames;
    }

    public void LoadPropData(string propsPath) {
      Main.Logger.Log("[LoadPropData] Starting");

      if (Directory.Exists($"{propsPath}/models")) {
        LoadPropModelDefs($"{propsPath}/models");
      }

      if (Directory.Exists($"{propsPath}/decals")) {
        LoadPropDecalDefs($"{propsPath}/decals");
      }

      if (Directory.Exists($"{propsPath}/destructibles")) {
        LoadPropDestructibleDefs($"{propsPath}/destructibles");
      }

      if (Directory.Exists($"{propsPath}/dropships")) {
        LoadPropDropshipDefs($"{propsPath}/dropships");
      }

      if (Directory.Exists($"{propsPath}/buildings")) {
        LoadPropBuildingDefs($"{propsPath}/buildings");
      }

      if (Directory.Exists($"{propsPath}/structures")) {
        LoadPropStructureDefs($"{propsPath}/structures");
      }
    }

    private void LoadPropModelDefs(string modelsPath) {
      foreach (string modelDirectory in DirectoryUtils.GetAllDirectories(modelsPath)) {
        // Main.Logger.Log("[DataManager.LoadPropModelData] Loading model directory data " + modelDirectory);
        if (!File.Exists($"{modelDirectory}/model.json")) continue;

        string modelSource = File.ReadAllText($"{modelDirectory}/model.json");

        PropModelDef propModelDef = JsonConvert.DeserializeObject<PropModelDef>(modelSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef: " + propModelDef.Key);

        // If the propModelDef.BundleOverride exists then look through all directories in the modelsPath for the bundle file
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef BundleOverride: " + propModelDef.BundleOverride);
        if (propModelDef.BundleOverride != null) {
          string bundleOverrideFile = Directory.GetFiles(modelsPath, propModelDef.BundleOverride, SearchOption.AllDirectories).FirstOrDefault();
          if (bundleOverrideFile != null) {
            Main.Logger.Log("[DataManager.LoadPropModelData] Bundle override found for '" + propModelDef.Key + "' with path " + bundleOverrideFile);
            propModelDef.BundlePath = bundleOverrideFile;
          }
        } else {
          string bundleFile = Directory.GetFiles(modelDirectory, "*-bundle").FirstOrDefault();
          if (bundleFile != null) {
            Main.Logger.Log("[DataManager.LoadPropModelData] Bundle exists for  " + propModelDef.Key);
            propModelDef.BundlePath = bundleFile;
          }
        }

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef MeshName: " + propModelDef.MeshName);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef Materials: " + propModelDef.Materials.Count);

        for (int i = 0; i < propModelDef.Materials.Count; i++) {
          PropMaterialDef propMatDef = propModelDef.Materials[i];
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef Materials[{i}].Name: " + propMatDef.Name);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef Materials[{i}].Shader: " + propMatDef.Shader);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef Materials[{i}].MaterialProperties: " + propMatDef.MaterialProperties);
        }

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef IsMeshInBundle: " + propModelDef.IsMeshInBundle);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef HasCustomSplits: " + propModelDef.HasCustomSplits);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef HasCustomShell: " + propModelDef.HasCustomShell);

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef Materials: " + propModelDef.Materials.Count);

        for (int i = 0; i < propModelDef.CustomSplitMaterials.Count; i++) {
          PropMaterialDef propMatDef = propModelDef.CustomSplitMaterials[i];
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomSplitMaterials[{i}].Name: " + propMatDef.Name);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomSplitMaterials[{i}].Shader: " + propMatDef.Shader);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomSplitMaterials[{i}].MaterialProperties: " + propMatDef.MaterialProperties);
        }

        for (int i = 0; i < propModelDef.CustomShellMaterials.Count; i++) {
          PropMaterialDef propMatDef = propModelDef.CustomShellMaterials[i];
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomShellMaterials[{i}].Name: " + propMatDef.Name);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomShellMaterials[{i}].Shader: " + propMatDef.Shader);
          Main.Logger.Log($"[DataManager.LoadPropModelData] Loaded PropModelDef CustomShellMaterials[{i}].MaterialProperties: " + propMatDef.MaterialProperties);
        }

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef DestructibleSize: " + propModelDef.DestructibleSize.ToString());
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef DestructibleMaterial: " + propModelDef.DestructibleMaterial.ToString());
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef FlimsyDestructibleType: " + propModelDef.FlimsyDestructibleType.ToString());

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef BundlePath: " + propModelDef.BundlePath);

        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef MeshOffsets: " + propModelDef.MeshOffsets.Count);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef CompleteBundleName: " + propModelDef.CompleteBundleName);
        Main.Logger.Log("[DataManager.LoadPropModelData] Loaded PropModelDef Scale: " + propModelDef.Scale.ToString());

        // Resolve custom file model (.glb / .obj) if present in the model directory
        propModelDef.ModelDirectory = modelDirectory;
        propModelDef.ModelFilePath = BTAssetReader.Core.CustomModels.CustomModelLoader.FindModelFileInDirectory(modelDirectory, propModelDef.ModelFile);
        if (!string.IsNullOrEmpty(propModelDef.ModelFilePath)) {
          Main.Logger.Log("[DataManager.LoadPropModelData] Custom model file found for '" + propModelDef.Key + "': " + propModelDef.ModelFilePath);
        }

        if (propModelDef.UsesBundleForMesh && propModelDef.BundlePath == null) {
          Main.Logger.LogError($"[DataManager.LoadPropModelDefs] PropModelDef '{propModelDef.Key}' is configured to use a custom bundle but no custom bundle was provided or successfully loaded");
        }
        if (string.Equals(propModelDef.AssetSource, "File", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(propModelDef.ModelFilePath)) {
          Main.Logger.LogError($"[DataManager.LoadPropModelDefs] PropModelDef '{propModelDef.Key}' has AssetSource='File' but no .glb/.gltf/.obj model file was found in '{modelDirectory}'");
        }

        if (!ModelDefs.ContainsKey(propModelDef.Key)) {
          ModelDefs.Add(propModelDef.Key, propModelDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropModelDefs] A PropModelDef of key '{propModelDef.Key}' already exists. Model keys must be unique.");
        }
      }
    }

    private void LoadPropDropshipDefs(string dropshipsPath) {
      foreach (string dropshipDefPaths in Directory.GetFiles(dropshipsPath, "*.json", SearchOption.AllDirectories)) {
        string dropshipSource = File.ReadAllText(dropshipDefPaths);
        PropDropshipDef propDropshipDef = JsonConvert.DeserializeObject<PropDropshipDef>(dropshipSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropDropshipDefs] Loaded LoadPropDropshipDefs: " + propDropshipDef.Key);
        Main.Logger.Log("[DataManager.LoadPropDropshipDefs] Loaded PropDropshipDef MainModelKey: " + propDropshipDef.MainModelKey);
        Main.Logger.Log("[DataManager.LoadPropDropshipDefs] Loaded PropDropshipDef Destructibles Count: " + propDropshipDef.DestructibleFlimsyModels.Count);

        if (!DropshipDefs.ContainsKey(propDropshipDef.Key)) {
          DropshipDefs.Add(propDropshipDef.Key, propDropshipDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropDropshipDefs] A PropDropshipDef of key '{propDropshipDef.Key}' already exists. Dropship keys must be unique.");
        }
      }
    }

    private void LoadPropBuildingDefs(string buildingsPath) {
      foreach (string buildingDefPaths in Directory.GetFiles(buildingsPath, "*.json", SearchOption.AllDirectories)) {
        string buildingSource = File.ReadAllText(buildingDefPaths);
        PropBuildingDef propBuildingDef = JsonConvert.DeserializeObject<PropBuildingDef>(buildingSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropBuildingDefs] Loaded LoadPropBuildingDefs: " + propBuildingDef.Key);
        Main.Logger.Log("[DataManager.LoadPropBuildingDefs] Loaded PropBuildingDef MainModelKey: " + propBuildingDef.MainModelKey);
        Main.Logger.Log("[DataManager.LoadPropBuildingDefs] Loaded PropBuildingDef Destructibles Count: " + propBuildingDef.DestructibleFlimsyModels.Count);

        if (!BuildingDefs.ContainsKey(propBuildingDef.Key)) {
          BuildingDefs.Add(propBuildingDef.Key, propBuildingDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropBuildingDefs] A PropBuildingDef of key '{propBuildingDef.Key}' already exists. Building keys must be unique.");
        }
      }
    }

    private void LoadPropStructureDefs(string structuresPath) {
      foreach (string structureDefPaths in Directory.GetFiles(structuresPath, "*.json", SearchOption.AllDirectories)) {
        string structureSource = File.ReadAllText(structureDefPaths);
        PropStructureDef propStructureDef = JsonConvert.DeserializeObject<PropStructureDef>(structureSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropStructureDefs] Loaded LoadPropStructureDefs: " + propStructureDef.Key);
        Main.Logger.Log("[DataManager.LoadPropStructureDefs] Loaded LoadPropStructureDef MainModelKey: " + propStructureDef.MainModelKey);
        Main.Logger.Log("[DataManager.LoadPropStructureDefs] Loaded LoadPropStructureDef Destructibles Count: " + propStructureDef.DestructibleFlimsyModels.Count);

        if (!StructureDefs.ContainsKey(propStructureDef.Key)) {
          StructureDefs.Add(propStructureDef.Key, propStructureDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropStructureDefs] A PropStructureDef of key '{propStructureDef.Key}' already exists. Structure keys must be unique.");
        }
      }
    }

    private void LoadPropDestructibleDefs(string destructiblesPath) {
      foreach (string destructibleDefPaths in Directory.GetFiles(destructiblesPath, "*.json", SearchOption.AllDirectories)) {
        string destructibleSource = File.ReadAllText(destructibleDefPaths);
        PropDestructibleFlimsyDef propDestructibleDef = JsonConvert.DeserializeObject<PropDestructibleFlimsyDef>(destructibleSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropDestructibleDefs] Loaded LoadPropDestructibleDefs Key: " + propDestructibleDef.Key);
        Main.Logger.Log("[DataManager.LoadPropDestructibleDefs] Loaded LoadPropDestructibleDefs Model: " + propDestructibleDef.ModelKey);
        Main.Logger.Log("[DataManager.LoadPropDestructibleDefs] Loaded LoadPropDestructibleDefs Mass: " + propDestructibleDef.Mass);

        if (!DestructibleDefs.ContainsKey(propDestructibleDef.Key)) {
          DestructibleDefs.Add(propDestructibleDef.Key, propDestructibleDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropDestructibleDefs] A PropDestructibleDef of key '{propDestructibleDef.Key}' already exists. Destructible keys must be unique.");
        }
      }
    }

    private void LoadPropDecalDefs(string decalsPath) {
      foreach (string decalDefPath in Directory.GetFiles(decalsPath, "*.json", SearchOption.AllDirectories)) {
        string decalSource = File.ReadAllText(decalDefPath);
        PropDecalDef propDecalDef = JsonConvert.DeserializeObject<PropDecalDef>(decalSource, serialiserSettings);
        Main.Logger.Log("[DataManager.LoadPropDecalDefs] Loaded LoadPropDecalDefs Key: " + propDecalDef.Key);
        Main.Logger.Log("[DataManager.LoadPropDecalDefs] Loaded LoadPropDecalDefs Material: " + propDecalDef.Material.Name);

        // Get bundle path
        string bundleFile = Directory.GetFiles(Path.GetDirectoryName(decalDefPath), "*-bundle").FirstOrDefault();
        if (bundleFile != null) {
          Main.Logger.Log("[DataManager.LoadPropDecalDefs] Bundle exists for  " + propDecalDef.Key);
          propDecalDef.BundlePath = bundleFile;
        }

        if (!DecalDefs.ContainsKey(propDecalDef.Key)) {
          DecalDefs.Add(propDecalDef.Key, propDecalDef);
        } else {
          Main.Logger.Log($"[DataManager.LoadPropDecalDefs] A PropDecalDef of key '{propDecalDef.Key}' already exists. Decal keys must be unique.");
        }
      }
    }

    // *********************
    // ***** MODTEK V2 *****
    // *********************
    private void LoadCustomContractTypes() {
      MetadataDatabase mdd = MetadataDatabase.Instance;
      List<ContractType_MDD> contractTypes = mdd.GetCustomContractTypes();
      Main.LogDebug($"[DataManager.LoadCustomContractTypes] Loaded '{contractTypes.Count}' custom contract type(s)");

      foreach (ContractType_MDD contractType in contractTypes) {
        AddContractType(mdd, contractType);
      }
    }

    private void AddContractType(MetadataDatabase mdd, ContractType_MDD contractTypeMDD) {
      ContractTypeValue contractTypeValue = ContractTypeEnumeration.Instance.CreateEnumValueFromDatabase(mdd, contractTypeMDD.EnumValueRow);

      if (!AvailableCustomContractTypes.ContainsKey(contractTypeValue.Name)) AvailableCustomContractTypes.Add(contractTypeValue.Name, new List<ContractTypeValue>());
      Main.LogDebug($"[DataManager.AddContractType] Adding custom contract type: {contractTypeValue.Name}");
      AvailableCustomContractTypes[contractTypeValue.Name].Add(contractTypeValue);
    }

    public bool IsCustomContractType(string contractTypeName) {
      foreach (string name in AvailableCustomContractTypes.Keys) {
        if (name == contractTypeName) return true;
      }
      return false;
    }

    // *********************
    // ***** MODTEK V1 *****
    // *********************
    private void LoadCustomContractTypesV1() {
      new Thread(new ThreadStart(this.WriteMDDToDiskV1)).Start();
      UnityGameInstance.Instance.StartCoroutine(ReportOnLoadedCustomContractTypeV1());
    }

    IEnumerator ReportOnLoadedCustomContractTypeV1() {
      yield return new WaitForSeconds(5); // A largish amount of time to ensure contract types have been saved by then
      MetadataDatabase mdd = MetadataDatabase.Instance;
      List<ContractType_MDD> contractTypes = mdd.GetCustomContractTypes();
      Main.LogDebug($"[DataManager.LoadCustomContractTypes] Loaded '{contractTypes.Count}' custom contract type(s)");
    }

    private void WriteMDDToDiskV1() {
      Thread.Sleep(Main.Settings.ContractTypeLoaderWait);
      MetadataDatabase mdd = MetadataDatabase.Instance;
      List<ContractType_MDD> contractTypes = mdd.GetCustomContractTypes();
      foreach (ContractType_MDD contractType in contractTypes) {
        AddContractType(mdd, contractType);
        LoadEncounterLayersV1(contractType.Name);
      }
      MetadataDatabase.Instance.WriteInMemoryDBToDisk();
    }

    private void LoadEncounterLayersV1(string name) {
      foreach (string file in Directory.GetFiles($"{ModDirectory}/overrides/encounterLayers/{name.ToLower()}", "*.json", SearchOption.AllDirectories)) {
        Main.LogDebug($"[DataManager.LoadCustomContractTypes] Loading '{file.Substring(file.LastIndexOf('/') + 1)}' custom encounter layer");
        string encounterLayer = File.ReadAllText(file);
        EncounterLayer encounterLayerData = JsonConvert.DeserializeObject<EncounterLayer>(encounterLayer, serialiserSettings);

        MetadataDatabase.Instance.InsertOrUpdateEncounterLayer(encounterLayerData);
      }
    }

    // *********************

    private void LoadLanceOverrides() {
      foreach (string file in Directory.GetFiles($"{ModDirectory}/lances", "*.json", SearchOption.AllDirectories)) {
        string lanceData = File.ReadAllText(file);
        MLanceOverrideData lanceOverrideData = JsonConvert.DeserializeObject<MLanceOverrideData>(lanceData, serialiserSettings);

        if (lanceOverrideData.LanceKey != null) {
          LanceOverrides.Add(lanceOverrideData.LanceKey, new MLanceOverride(lanceOverrideData));

          Main.Logger.Log($"[DataManager] Loaded lance override '{lanceOverrideData.LanceKey}'");

          /*
          if (Main.Settings.DebugMode) {
            Main.Logger.Log($"[DataManager] Lance def id '{lanceOverrideData.LanceDefId}'");
            Main.Logger.Log($"[DataManager] Lance Tag Set items '{string.Join(",", lanceOverrideData.LanceTagSet.Items)}' and source file '{lanceOverrideData.LanceTagSet.TagSetSourceFile}'");
            Main.Logger.Log($"[DataManager] Lance Excluded Tag Set items '{string.Join(",", lanceOverrideData.LanceExcludedTagSet.Items)}' and source file '{lanceOverrideData.LanceExcludedTagSet.TagSetSourceFile}'");
            Main.Logger.Log($"[DataManager] Spawn Effect Tags items '{string.Join(",", lanceOverrideData.LanceTagSet.Items)}' and source file '{lanceOverrideData.LanceTagSet.TagSetSourceFile}'");

            foreach (MUnitSpawnPointOverrideData unitSpawnPointOverrideData in lanceOverrideData.UnitSpawnPointOverride) {
              Main.Logger.Log($"[DataManager] Unit type '{unitSpawnPointOverrideData.UnitType}'");
              Main.Logger.Log($"[DataManager] Unit def id '{unitSpawnPointOverrideData.UnitDefId}'");
              Main.Logger.Log($"[DataManager] Unit Tag Set items '{string.Join(",", unitSpawnPointOverrideData.UnitTagSet.Items)}' and source file '{unitSpawnPointOverrideData.UnitTagSet.TagSetSourceFile}'");
              Main.Logger.Log($"[DataManager] Unit Excluded Tag Set items '{string.Join(",", unitSpawnPointOverrideData.UnitExcludedTagSet.Items)}' and source file '{unitSpawnPointOverrideData.UnitExcludedTagSet.TagSetSourceFile}'");
              Main.Logger.Log($"[DataManager] Spawn Effect Tags items '{string.Join(",", unitSpawnPointOverrideData.SpawnEffectTags.Items)}' and source file '{unitSpawnPointOverrideData.SpawnEffectTags.TagSetSourceFile}'");
              Main.Logger.Log($"[DataManager] Pilot def id '{unitSpawnPointOverrideData.PilotDefId}'");
              Main.Logger.Log($"[DataManager] Pilot Tag Set items '{string.Join(",", unitSpawnPointOverrideData.PilotTagSet.Items)}' and source file '{unitSpawnPointOverrideData.PilotTagSet.TagSetSourceFile}'");
              Main.Logger.Log($"[DataManager] Pilot Excluded Tag Set items '{string.Join(",", unitSpawnPointOverrideData.PilotExcludedTagSet.Items)}' and source file '{unitSpawnPointOverrideData.PilotExcludedTagSet.TagSetSourceFile}'");
            }
          }
          */
        } else {
          Main.Logger.LogError($"[DataManager] Json format is wrong for file '{file}'. Read the documentation on the lance override format.");
        }
      }
    }

    private bool LoadDirectLanceReference(string key) {
      BattleTech.Data.DataManager dataManager = UnityGameInstance.BattleTechGame.DataManager;
      if (dataManager.ResourceEntryExists(BattleTechResourceType.LanceDef, key)) {
        Main.Logger.Log($"[LoadDirectLanceReference] Lance definition of '{key}' exists but has not been loaded yet. Loading it. [Experimental: If a crash occurs after this please report it]");
        RequestResourcesAndProcess(BattleTechResourceType.LanceDef, key);
        return true;
      }

      Main.Logger.Log($"[LoadDirectLanceReference] No direct lance reference found for '{key}'");
      return false;
    }

    public bool DoesLanceOverrideExist(string key) {
      if (LanceOverrides.ContainsKey(key)) return true;
      if (UnityGameInstance.BattleTechGame.DataManager.LanceDefs.Exists(key)) return true;
      return LoadDirectLanceReference(key);
    }

    public MLanceOverride GetLanceOverride(string key) {
      IDataItemStore<string, LanceDef> lanceDefs = UnityGameInstance.BattleTechGame.DataManager.LanceDefs;

      if (LanceOverrides.ContainsKey(key)) {
        Main.Logger.Log($"[GetLanceOverride] Found a lance override for '{key}'");
        return LanceOverrides[key].Copy();
      }

      LanceDef lanceDef = null;
      lanceDefs.TryGet(key, out lanceDef);
      if (lanceDef != null) {
        MLanceOverride lanceOverride = new MLanceOverride(lanceDef);
        LanceOverrides.Add(lanceOverride.lanceDefId, lanceOverride);
        Main.Logger.Log($"[GetLanceOverride] Found a lance def for '{key}', creating and caching a lance override for it. Using defaults of 'adjustedDifficulty' of '0' and no 'spawnEffectTags'");
        return lanceOverride.Copy();
      } else {
        Main.Logger.Log($"[GetLanceOverride] No loaded LanceDef was found for '{key}'. Attempting to load the LanceDef.");
        lanceDef = BattleTechResourceLoader.LoadDefFromId<LanceDef>(key, BattleTechResourceType.LanceDef);
        DataManager.Instance.RequestResourcesAndProcess(BattleTechResourceType.LanceDef, key);

        if (lanceDef != null) {
          MLanceOverride lanceOverride = new MLanceOverride(lanceDef);
          LanceOverrides.Add(lanceOverride.lanceDefId, lanceOverride);
          Main.Logger.Log($"[GetLanceOverride] Load succeeded. Found a lance def for '{key}', creating and caching a lance override for it. Using defaults of 'adjustedDifficulty' of '0' and no 'spawnEffectTags'");
          return lanceOverride.Copy();
        }
      }

      Main.Logger.LogError($"[GetLanceOverride] No MC Lance or LanceDef found with key '{key}'. This is a case sensitive search.'");
      return null;
    }

    // public void LoadVehicleDefs() {
    // RequestResourcesAndProcess(BattleTechResourceType.VehicleDef, "vehicledef_DEMOLISHER");
    // }

    public void LoadMechDefs() {
      RequestResourcesAndProcess(BattleTechResourceType.MechDef, "mechdef_spider_SDR-5V");
    }

    public void LoadPilotDefs() {
      RequestResourcesAndProcess(BattleTechResourceType.PilotDef, UnitSpawnPointGameLogic.PilotDef_Default);
    }

    /* RUNTIME CREW NAMES */
    public void LoadRuntimeCastData() {
      LoadCastFirstNames();
      LoadCastLastNames();
      LoadCastRanks();
      LoadPortraits();
    }

    private void LoadCastFirstNames() {
      string firstNameJson = File.ReadAllText($"{ModDirectory}/cast/FirstNames.json");
      MCastFirstNames firstNames = JsonConvert.DeserializeObject<MCastFirstNames>(firstNameJson, serialiserSettings);
      this.FirstNames.Add("All", firstNames.All);
      this.FirstNames.Add("Male", firstNames.Male);
      this.FirstNames.Add("Female", firstNames.Female);
    }

    private void LoadCastLastNames() {
      string lastNameJson = File.ReadAllText($"{ModDirectory}/cast/LastNames.json");
      this.LastNames = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(lastNameJson, serialiserSettings);
    }

    private void LoadCastRanks() {
      string rankJson = File.ReadAllText($"{ModDirectory}/cast/Ranks.json");
      this.Ranks = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(rankJson, serialiserSettings);
    }

    private void LoadPortraits() {
      string portraitJson = File.ReadAllText($"{ModDirectory}/cast/Portraits.json");
      this.Portraits = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(portraitJson, serialiserSettings);
    }

    public string GetRandomGender() {
      return Genders[UnityEngine.Random.Range(0, Genders.Count)];
    }

    public string GetRandomFirstName(string gender, string factionKey) {
      List<string> names = new List<string>();
      names.AddRange(this.FirstNames["All"]["All"]);
      if (gender == "Male" || gender == "Female") {
        Dictionary<string, List<string>> genderNames = this.FirstNames[gender];
        names.AddRange(genderNames["All"]);
        if (genderNames.ContainsKey(factionKey)) names.AddRange(genderNames[factionKey]);
      }

      return names[UnityEngine.Random.Range(0, names.Count)];
    }

    public string GetRandomLastName(string factionKey) {
      List<string> names = null;
      float chance = UnityEngine.Random.Range(0f, 100f);
      bool useFactionName = false;
      if (chance < 75) useFactionName = true;

      if (this.LastNames.ContainsKey(factionKey) && this.LastNames[factionKey].Count > 0 && useFactionName) {
        names = this.LastNames[factionKey];
      } else {
        names = this.LastNames["All"];
      }

      return names[UnityEngine.Random.Range(0, names.Count)];
    }

    public string GetRandomRank(string factionKey) {
      List<string> ranks = new List<string>();

      if (this.Ranks.ContainsKey(factionKey) && this.Ranks[factionKey].Count > 0) {
        ranks.AddRange(this.Ranks[factionKey]);
      } else {
        ranks.AddRange(this.Ranks["Fallback"]);
      }

      return ranks[UnityEngine.Random.Range(0, ranks.Count)];
    }

    public string GetRandomPortraitPath(string gender) {
      List<string> portraits = new List<string>();
      portraits.AddRange(this.Portraits["All"]);
      if (this.Portraits.ContainsKey(gender)) portraits.AddRange(this.Portraits[gender]);

      return portraits[UnityEngine.Random.Range(0, portraits.Count)];
    }

    public void LoadDialogueData() {
      string allyDropJson = File.ReadAllText($"{ModDirectory}/dialogue/AllyDrop.json");
      Dialogue.Add("AllyDrop", JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(allyDropJson, serialiserSettings));
    }

    public string GetRandomDialogue(string type, string contractType, string contractSubType) {
      List<string> dialogues = new List<string>();

      if (Dialogue.ContainsKey(type)) {
        Dictionary<string, List<string>> dialogueOfType = Dialogue[type];

        if (dialogueOfType.ContainsKey("All")) dialogues.AddRange(dialogueOfType["All"]);
        if (dialogueOfType.ContainsKey(contractType)) dialogues.AddRange(dialogueOfType[contractType]);
        if (dialogueOfType.ContainsKey(contractSubType)) dialogues.AddRange(dialogueOfType[contractSubType]);

        return dialogues[UnityEngine.Random.Range(0, dialogues.Count)];
      }

      return "Let's get them, Commander!";
    }

    public JObject GetAvailableCustomContractTypeBuilds(string contractTypeName, string encounterLayerId) {
      if (AvailableCustomContractTypeBuilds.ContainsKey(contractTypeName)) {
        Dictionary<string, JObject> contractTypeMapBuilds = AvailableCustomContractTypeBuilds[contractTypeName];

        if (!contractTypeMapBuilds.ContainsKey("common")) {
          Main.Logger.LogError($"[GetAvailableCustomContractTypeBuilds] No common.json for '{contractTypeName}'. It's mandatory for custom contract types.");
          return null;
        }

        JObject commonBuild = (JObject)contractTypeMapBuilds["common"].DeepClone();

        if (!contractTypeMapBuilds.ContainsKey(encounterLayerId)) {
          Main.Logger.LogWarning($"[GetAvailableCustomContractTypeBuilds] No map specific build for '{contractTypeName}' and '{encounterLayerId}'. Using only the common build.");
        } else {
          JObject mapBuild = contractTypeMapBuilds[encounterLayerId];

          Main.LogDebug($"[GetAvailableCustomContractTypeBuilds] Merging common build for '{contractTypeName}' with map build '{encounterLayerId}'");

          JArray overridesArray = (JArray)mapBuild["Overrides"];
          if (overridesArray == null) {
            Main.Logger.LogError($"[GetAvailableCustomContractTypeBuilds] No overrides found in contract type map build file for contract type '{contractTypeName}' with encounterLayerId '{encounterLayerId}'");
            return null;
          }

          foreach (JObject ovr in overridesArray.Children<JObject>()) {
            string path = (string)ovr["Path"];
            string action = (string)ovr["Action"];
            JToken value = ovr["Value"];

            JToken token = commonBuild.SelectToken(path);
            if (token == null) {
              Main.Logger.LogError($"[GetAvailableCustomContractTypeBuilds] No match found for path '{path}'");
              return null;
            }

            if (action == "Replace") {
              Main.LogDebug($"[GetAvailableCustomContractTypeBuilds] Replacing value for path '{path}'");
              token.Replace(value);
            } else if (action == "Remove") {
              Main.LogDebug($"[GetAvailableCustomContractTypeBuilds] Removing value for path '{path}'");
              token.Remove();
            } else if (action == "ObjectMerge") {
              Main.LogDebug($"[GetAvailableCustomContractTypeBuilds] Object merging value for path '{path}'");
              JObject objTarget = (JObject)token;
              JObject objValue = (JObject)value;

              objTarget.Merge(objValue);
            }
          }
        }

        return commonBuild;
      } else {
        Main.Logger.LogError($"[GetAvailableCustomContractTypeBuilds] Requested custom contract type for '{contractTypeName}' and encounterLayerId '{encounterLayerId}' has no custom contract type loaded.");
      }
      return null;
    }

    public void CacheDiskLoadedPortraitSprite(string cacheKey, Sprite sprite) {
      if (string.IsNullOrEmpty(cacheKey) || sprite == null) return;
      DiskLoadedPortraitSprites[cacheKey] = sprite;
    }

    public Sprite GetOrCreateTextureWrapperSprite(Texture2D texture) {
      if (texture == null) return null;

      if (TextureWrapperPortraitSprites.TryGetValue(texture, out Sprite cached) && cached != null) {
        return cached;
      }

      Sprite wrapper = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, Vector4.zero);
      TextureWrapperPortraitSprites[texture] = wrapper;
      return wrapper;
    }

    public void ClearDiskLoadedPortraitSprites() {
      // Drop cache references without destroying UnityEngine.Objects directly so any post-combat
      // simulation UI (such as queued pause notifications) keeps valid sprites while Unity's
      // scene-transition cleanup reclaims unreferenced textures.
      DialogueContent.dialogueSpriteCache?.Clear();
      DiskLoadedPortraitSprites.Clear();
      TextureWrapperPortraitSprites.Clear();
      PendingAsyncPortraitLoads.Clear();
      PendingPortraitCacheKeysByResource.Clear();
    }

    public void ResetBetweenContracts() {
      GeneratedPortraits.Clear();
      UnresolvedGeneratedPortraits.Clear();
      ClearDiskLoadedPortraitSprites();
      if (Main.Settings.Misc.ContractOverrideDataCleanupMethod == "RestoreFromCopy") {
        RestoreContractOverriddeData();
      } else {
        DataScrubContractOverrideData();
      }
    }

    public void BackupContractOverriddeData() {
      if (Main.Settings.Misc.ContractOverrideDataCleanupMethod == "RestoreFromCopy") {
        Contract currentContract = MissionControl.Instance.CurrentContract;
        if (currentContract == null || currentContract.Override == null) {
          Main.Logger.LogWarning("[MissionControl] Cannot backup ContractOverride data because CurrentContract or Override is null.");
          return;
        }

        Main.Logger.Log($"[MissionControl] Backing up original ContractOverride data for: " + currentContract.Name);
        BackedUpContractOverride = currentContract.Override;

        // Lance Overrides
        ContractOverrideLanceOverrideBackup = new Dictionary<string, List<LanceOverride>>();

        ContractOverrideLanceOverrideBackup.Add("Player1", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.player1Team.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["Player1"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("Employer", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.employerTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["Employer"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("EmployerAlly", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.employersAllyTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["EmployerAlly"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("Target", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.targetTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["Target"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("TargetAlly", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.targetsAllyTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["TargetAlly"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("NeutralToAll", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.neutralToAllTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["NeutralToAll"].Add(lanceOverride.Copy());
        }

        ContractOverrideLanceOverrideBackup.Add("HostileToAll", new List<LanceOverride>());
        foreach (LanceOverride lanceOverride in MissionControl.Instance.CurrentContract.Override.hostileToAllTeam.lanceOverrideList) {
          ContractOverrideLanceOverrideBackup["HostileToAll"].Add(lanceOverride.Copy());
        }

        // Objective Overrides
        ContractOverrideObjectiveOverrideBackup = new List<ObjectiveOverride>();
        foreach (ObjectiveOverride objectiveOverride in MissionControl.Instance.CurrentContract.Override.objectiveList) {
          ContractOverrideObjectiveOverrideBackup.Add(objectiveOverride.Copy());
        }
      }
    }

    // OLD METHOD FOR POSSIBLE COMPATIBILITY ISSUES WITH OTHER MODS
    private void DataScrubContractOverrideData() {
      Contract currentContract = MissionControl.Instance.CurrentContract;
      if (currentContract == null || currentContract.Override == null) return;

      Main.Logger.Log($"[MissionControl] Clearing old contract data");
      ContractOverride contractOverride = currentContract.Override;

      // Old Lances
      contractOverride.targetTeam.lanceOverrideList =
        contractOverride.targetTeam.lanceOverrideList.Where(lanceOverride => !(lanceOverride is MLanceOverride)).ToList();
      contractOverride.employerTeam.lanceOverrideList =
        contractOverride.employerTeam.lanceOverrideList.Where(lanceOverride => !(lanceOverride is MLanceOverride)).ToList();

      // Old Objectives
      contractOverride.contractObjectiveList =
        contractOverride.contractObjectiveList.Where(contractObjective => contractObjective.description == null || !contractObjective.description.StartsWith("MC")).ToList();
      contractOverride.objectiveList =
        contractOverride.objectiveList.Where(objective => objective.description == null || !objective.description.StartsWith("MC")).ToList();
    }

    private void RestoreContractOverriddeData() {
      Contract currentContract = MissionControl.Instance.CurrentContract;
      ContractOverride contractOverride = currentContract?.Override;

      if (contractOverride == null || BackedUpContractOverride == null || !object.ReferenceEquals(contractOverride, BackedUpContractOverride)) {
        Main.LogDebug("[MissionControl] Skipping ContractOverride restore because no matching backup exists for this contract (e.g. loaded from a mid-combat save).");
        BackedUpContractOverride = null;
        ContractOverrideLanceOverrideBackup = new Dictionary<string, List<LanceOverride>>();
        ContractOverrideObjectiveOverrideBackup = new List<ObjectiveOverride>();
        return;
      }

      Main.Logger.Log($"[MissionControl] Restoring original ContractOverride data for: " + currentContract.Name);

      if (ContractOverrideLanceOverrideBackup.ContainsKey("Player1")) RestoreOverrideList<LanceOverride>(contractOverride.player1Team.lanceOverrideList, ContractOverrideLanceOverrideBackup["Player1"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("Employer")) RestoreOverrideList<LanceOverride>(contractOverride.employerTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["Employer"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("EmployerAlly")) RestoreOverrideList<LanceOverride>(contractOverride.employersAllyTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["EmployerAlly"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("Target")) RestoreOverrideList<LanceOverride>(contractOverride.targetTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["Target"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("TargetAlly")) RestoreOverrideList<LanceOverride>(contractOverride.targetsAllyTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["TargetAlly"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("NeutralToAll")) RestoreOverrideList<LanceOverride>(contractOverride.neutralToAllTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["NeutralToAll"]);
      if (ContractOverrideLanceOverrideBackup.ContainsKey("HostileToAll")) RestoreOverrideList<LanceOverride>(contractOverride.hostileToAllTeam.lanceOverrideList, ContractOverrideLanceOverrideBackup["HostileToAll"]);

      RestoreOverrideList<ObjectiveOverride>(contractOverride.objectiveList, ContractOverrideObjectiveOverrideBackup);

      BackedUpContractOverride = null;
      ContractOverrideLanceOverrideBackup = new Dictionary<string, List<LanceOverride>>();
      ContractOverrideObjectiveOverrideBackup = new List<ObjectiveOverride>();
    }

    // Maintain original list in case other mods hold references to the list
    private void RestoreOverrideList<T>(List<T> overrideList, List<T> backup) {
      overrideList.Clear();
      foreach (T lanceOverride in backup) {
        overrideList.Add(lanceOverride);
      }
    }

    public void RequestResourcesAndProcess(BattleTechResourceType resourceType, string resourceId, bool filterByOwnership = false, Action<string> callback = null) {
      LoadRequest loadRequest = UnityGameInstance.BattleTechGame.DataManager.CreateLoadRequest(delegate (LoadRequest request) {
        Main.LogDebug($"[RequestResourcesAndProcess] Finished load request for {resourceId}");
        if (callback != null) callback(resourceId);
      }, filterByOwnership);
      loadRequest.AddBlindLoadRequest(resourceType, resourceId);

      // Without 1000u this does not work for my usecase
      // Data loading has been updated for the Main Menu loads so it no longer should cause deadlocks
      loadRequest.ProcessRequests(1000u);
    }

    public GameObject SynchronouslyLoadPrefab(GameObject parent, string manifestEntryID) {
      Main.Logger.Log($"[DataManager.SynchronouslyLoadPrefab] Attempting to load Prefab '{manifestEntryID}'");

      BattleTech.Assetbundles.AssetBundleManager assetBundleManager = UnityGameInstance.Instance.Game.DataManager.AssetBundleManager;

      if (!UnityGameInstance.Instance.Game.DataManager.IsPrefabInPool(manifestEntryID)) {
        Main.Logger.Log($"[DataManager.SynchronouslyLoadPrefab] Prefab '{manifestEntryID}' is not in pool so will force request it");
        VersionManifestEntry versionManifestEntry = assetBundleManager.resourceLocator.EntryByID(manifestEntryID, BattleTechResourceType.Prefab);

        if (versionManifestEntry != null) {
          if (versionManifestEntry.IsAssetBundled) {
            string assetBundleName = versionManifestEntry.AssetBundleName;
            AssetBundleTracker bundleTracker;

            if (!assetBundleManager.IsBundleLoaded(assetBundleName, out bundleTracker)) {
              Main.Logger.Log("[DataManager.SynchronouslyLoadPrefab] Asset is bundled but not loaded yet so force sync loading");

              // Force sync load
              string bundlePath = BattleTech.Assetbundles.AssetBundleManager.AssetBundleNameToFilepath(assetBundleName);
              uint version = (uint)((versionManifestEntry != null) ? versionManifestEntry.Version : 0u);
              uint crc = versionManifestEntry?.AssetBundleCRC ?? 0;
              bool persistent = versionManifestEntry?.IsAssetBundlePersistent ?? false;

              AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);
              AssetBundleTracker tracker = new AssetBundleTracker(bundle, persistent);
              tracker.CurrentState = AssetBundleTracker.State.LoadFromBundle;
              assetBundleManager.loadedBundles.Add(assetBundleName, tracker);
            }

            if (assetBundleManager.IsBundleLoaded(assetBundleName, out bundleTracker) && bundleTracker.ReadyForUse) {
              Main.Logger.Log("[DataManager.SynchronouslyLoadPrefab] Asset is bundled and loaded so will load asset " + manifestEntryID);

              if (assetBundleManager.loadedBundles.TryGetValue(assetBundleName, out bundleTracker)) {
                GameObject p = bundleTracker.LoadAsset<GameObject>(manifestEntryID);

                if (p != null) {
                  Main.Logger.Log("[DataManager.SynchronouslyLoadPrefab] Adding prefab to pool " + manifestEntryID + ":" + p.name);
                  UnityGameInstance.Instance.Game.DataManager.AddPrefabToPool(manifestEntryID, p);
                } else {
                  Main.Logger.LogError("[DataManager.SynchronouslyLoadPrefab] Prefab is null from bundle " + assetBundleName + " for " + manifestEntryID);
                }
              }
            }
          } else {
            Main.Logger.LogError("[DropshipFactory.CreateVanillaDropship] Asset is not bundled");
          }
        }
      } else {
        Main.Logger.Log("[DropshipFactory.CreateVanillaDropship] Prefab is in pool");
      }

      GameObject prefab = UnityGameInstance.Instance.Game.DataManager.PooledInstantiate(manifestEntryID, BattleTechResourceType.Prefab, parent.transform.position, Quaternion.identity, parent.transform);
      return prefab;
    }

    public DateTime? GetSimGameCurrentDate() {
      DateTime? result = null;
      if (UnityGameInstance.BattleTechGame != null && UnityGameInstance.BattleTechGame.Simulation != null) {
        result = new DateTime?(UnityGameInstance.BattleTechGame.Simulation.CurrentDate);
      }
      return result;
    }

    /*
      This adds any custom messages to the message center scopes
      Without this, when leaving combat (restarting or exiting) an error will occur
    */
    public void InjectMessageScopes() {
      Dictionary<MessageCenterMessageType, MessageCenter.MessageScope> messageScopes = (Dictionary<MessageCenterMessageType, MessageCenter.MessageScope>)ReflectionHelper.GetPrivateStaticField(typeof(MessageCenter), "messageScopes");
      MessageTypes[] customMessageTypes = (MessageTypes[])Enum.GetValues(typeof(MessageTypes));
      for (int i = 0; i < customMessageTypes.Length; i++) {
        Main.LogDebug($"[InjectMessageScopes] Injecting custom message {customMessageTypes.ToString()} into 'MessageCenter.MessageScope.CombatGame'");
        messageScopes.Add((MessageCenterMessageType)customMessageTypes[i], MessageCenter.MessageScope.CombatGame);
      }
    }
  }
}