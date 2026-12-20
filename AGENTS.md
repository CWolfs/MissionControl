# MissionControl

**Use British (UK) English in all responses and generated content.**

## What This Is

A HBS BattleTech mod (v1.6.0.8) that adds custom contract types and varies encounter specifics:
encounter boundary sizes, spawn locations, lance numbers, and objectives. It reads JSONC "contract
type build" files that define how encounters are constructed at runtime.

Website: https://www.missioncontrolmod.com/

## GitHub

- **Repository**: CWolfs/MissionControl
- **Branches**: `master` (release branch), `develop` (active development). All work goes on `develop`, PRs into `master` for releases.

## Build

```bash
dotnet build src/MissionControl.csproj
# Output: src/bin/Debug/net471/MissionControl.dll
```

## Deploy

```bash
./copy-assets.sh
# Copies DLL + all data directories to:
# D:/Program Files/Steam/steamapps/common/BATTLETECH/Mods/MissionControl/
```

## Architecture

**Entry point**: `MissionControl.Main.Init(string modDirectory, string modSettings)` via mod.json

### Source layout (`src/`, `BTAssetReader/`, `tools/`)
- `BTAssetReader/BTAssetReader.Core/` - Zero-dependency Unity 2018.4.2f1 (`SerializedFile` v17) binary reader & disk-cached index for reading vanilla meshes, materials, textures (`.resS`), shaders, and split/shell hierarchies directly from `BattleTech_Data/` (shared with `Designer`)
- `BTAssetReader/BTAssetReader.Unity/` - Unity runtime reconstruction layer (`GameAssetProvider`, `RuntimeAssetCache`, `UnityMeshBuilder`, `UnityTextureBuilder`, `UnityMaterialBuilder`, plus shared procedural prop foundation, footprint & tree-exclusion utilities `PropFoundationTypes`, `PropFoundationMesh`, `PropTreeExclusion`)
- `BTAssetReader/BTAssetReader.Tests/` - Offline verification runner validating binary decoding and every `GameData` `model.json` against `BattleTech_Data`
- `tools/VanillaPropCatalogueGenerator/` - Offline CLI scanning classic maps (`level8`..`level83`) to auto-generate vanilla `props/` JSON definitions (`--include-urban` flag reserved for post-1.6)
- `tools/SpawnHarness/` - Offline `.NET 8` verification, benchmarking, and route-planning harness that reads all 85 vanilla maps (`*_TerrainData.bin`, `*_LayerData_RaycastInfo.bin`, `designMasks/*.json`) directly from `BattleTech_Data` and tests RandomSpawns, `SpawnNavigationMap`, vehicle traversability, `EncounterRules`, scaling sweeps, and terrain/road/bridge/building-aware patrol route planning plus multi-lane defensive intercept-fairness checks (`--all`, `--compare`, `--stress-lances`, `--breaking-point`, `--encounter-rules`, `--custom-encounter-rules`, `--vehicle-audit`, `--audit-routes`, `--fix-routes`; route commands accept `--builds-dir <dir>`, `--contract <Name>`, `--map <Name>`, and `--report <json>` so they work across MissionControl, DeadClaim, or any custom contract type pack)
- `src/Main.cs` - Entry point, Harmony setup
- `Core/MissionControl.cs` - Singleton managing encounter state
- `Core/DataManager.cs` - Loads contract type builds, configs, props
- `Core/API.cs` - Public API for external mods
- `Core/ContractTypeBuilders/` - Parses JSONC build files into Unity GameObjects
- `Core/EncounterRules/` - Contract type rules (~16 types: vanilla contracts plus `Blackout`, `HoldTheLine`, `GuerillaWarfare`, `ArtilleryAssault`). `SpawnLanceLogic` supports opt-in hard region exclusions (`WithHardAvoidTargetKeys`), contract-disabled eligibility & sibling-chunk exclusion (`WithRequiredEnabledObjectKey`, `ExcludeSpawnerFromSpawnSession`), separate placement/facing targets, strict local distance bands (`WithStrictDistanceBand`), explicit reachability targets (`WithReachabilityTargetKey`), and formation-based enemy Additional Lances (`AdditionalLanceSpawnOptions`).
- `Core/EncounterLogic/` - Runtime spawn, boundary, lance, objective logic
- `Core/EncounterFactories/` - Factory pattern for creating encounter objects (PropFactory, SpawnerFactory)
- `Core/EncounterNodes/` - Node types (Generator, Objectives, Dialogue, Dropship, CombatStates)
- `Core/EncounterTriggers/` - Event trigger system
- `Core/Settings/` - Configuration classes
- `Core/Data/` - Data models (ContractTypeMetadata, Props, Tags)
- `Patches/` - Harmony patches (~30 categories: CustomContractTypes, Props, AI, Save/Load, etc.)
- `Util/` - Extension methods (ArrayExtensions, ContractExtensions, ComponentExtensions)

### Data directories
- `contractTypeBuilds/` - Custom contract type definitions (JSONC). This is the primary output of the Designer.
- `config/AdditionalLances/` - Lance configs per difficulty level (General.json + Difficulty1-10.json)
- `config/Contracts/` - Per-contract override configurations
- `overrides/` - Game data overrides (contracts, encounterLayers, cast, enums)
- `props/` - Asset definitions (buildings, destructibles, dropships, structures)
- `bundles/` - Asset bundles (common-assets-bundle)
- `lances/`, `cast/`, `dialogue/`, `sprites/` - Supporting data

### Other mods' data (`mcData`)
With `CustomData.Search` on, `DataManager` scans every mod folder for an `mcData` folder and loads its
`contractTypeBuilds/`, `props/`, `reserved-ids.json` and contract config overrides. Those mod folders are kept in
`DataManager.CustomDataModDirectories`. `DataManager.ResolveModFilePath` resolves a mod-relative path against MissionControl
first and then those mods - `EmotePortraitLoadPortraitPatch` uses it, so a castDef in another mod can point
`portraitAssetPath` at `sprites/Portraits/<file>.png` inside that mod.

### Runtime Vanilla Props (`BTAssetReader`) & Post-1.6 TODO
- Vanilla buildings, structures, destructibles, shells, splits, materials, and textures are read directly from `BattleTech_Data/sharedassets*.assets` and `resources.assets` (plus `.resS`) at runtime via `BTAssetReader.Unity.GameAssetProvider` - no extracted vanilla AssetBundles are required (`AssetSource: "GameData"`).
- Custom 3rd-party mod art continues to use `AssetSource: "Bundle"` / `IsMeshInBundle: true` with `*-bundle` files (see `props/models/Examples/` and `props/README.md`).
- `BTAssetReader.Core.dll` and `BTAssetReader.Unity.dll` are copied alongside `MissionControl.dll` by `copy-assets.sh` and `Designer`'s CI workflow.
- **Auto-Foundations on Props:** Optional `"Foundation": { "Style": "Concrete"|"DarkMetal"|"Industrial", "Shape": "Box"|"Octagon", "Margin": 0..15 }` on `Building`, `Structure`, `Dropship`, and `Destructible` props is parsed by the prop builders, queued on `PropFoundationManager`, and finalised immediately after `ContractTypeBuilder.BuildPropGroups()` (once all ancestor `PropGroup` scales are applied). Generates a visual-only `_MCFoundation` plinth with world-metre tiled UVs and vanilla materials, kept outside `DestructibleObject` so it remains beneath destroyed ruins.
- **Prop Tree Clearing (`ClearTrees`):** Enabled by default (`true`, omitted from JSON unless explicitly set to `false`) on `Building`, `Structure`, `Dropship`, and `Destructible` props. Parsed by the prop builders, queued on `PropTreeExclusionManager`, and finalised immediately after `PropFoundationManager.FinaliseAll()` using shared `BTAssetReader.Unity.PropTreeExclusion` oriented XZ footprints (adaptive canopy margin `[0.75 m, 3.0 m]`, or `Foundation.Margin + 0.75 m` if an active foundation is larger). Harmony patches on `QuadTree.Insert` and `RenderTrees.InitQuadTree` exclude terrain, `TreeContainer`, and placed/stamp trees underneath prop footprints (and cleanly dispose `QuadTree`, imposter textures/command buffers/materials, and `_fakeNode` if a late rebuild is ever needed).
- **Custom Behaviour Trees (`CustomBehaviourTreeRegistry`):** Mission Control registers custom `BehaviorTreeIDEnum` IDs (`1000+`) in `src/Core/AI/CustomBehaviourTreeRegistry.cs` so they work across `SetBehaviourTree` AI orders, `SetAIBehaviourTree` trigger results, spawner validation, and mid-mission save/load (`BehaviorTree.InitFromSave()` -> `InitRootNode()`). `UnitSpawnPointBehaviourTreePatch.cs` uses pure Prefix/Postfix patches (no transpilers - MC avoids transpilers for overhaul-pack compatibility) across `UnitSpawnPointGameLogic.Spawn`, `BehaviorTreeFactory.MakeBehaviorTree`, `UnitSpawnPointGameLogic.Validate`, and `LanceSpawnerGameLogic.Validate` so custom IDs are preserved through vanilla's `Enum.IsDefined` checks without resetting to `CoreAITree`. `BehaviourTreeInitRootNodePatch` always builds registered custom trees before contract-gating checks so save/load and story contracts never receive a null `RootNode`. Shipped custom tree: **`BreakthroughAITree` (`1000`)** (`src/Core/AI/Trees/BreakthroughAI_BT.cs`) - wraps `CoreAI_BT.InitRootNode` and inserts `breakthrough_advance` immediately before `free_engage` so units march along their assigned patrol route (`BreakthroughMoveAlongRouteNode` automatically sprints while no detected hostile is within combat engagement range, then drops to walking when `SetPatrolRoute.ShouldSprint` is `false` so units walk-and-shoot through contact), taking opportunistic ranged fire (preserving CleverGirl/CAC/CBTBE/BetterAI/RolePlayer hooks while rejecting Melee/DFA detours) and switching immediately per-unit to full `CoreAI_BT` combat on completing their route (or when given no route).
- **Scoped `MissionControl` block on `ContractOverride` (`ContractOverrideDataStore`):** Optional `"MissionControl": { "Tags": ["..."], ... }` JSON blocks on contract override files are parsed via a fast-path `ContractOverride.FromJSON`/`FromJSONFull` Postfix without subclassing `ContractOverride` (zero collision risk with BTA/RT/BEX top-level keys, avoiding `Copy()` slicing or save-serialiser collisions). Stored per-instance in a `ConditionalWeakTable` (cloned on `ContractOverride.Copy()`) with an ID-keyed fallback cache for binary save/load. Accessed anywhere via `contractOverride.HasContractTag(...)`, `GetContractTags()`, `HasExtraField(...)`, `GetExtraField<T>(...)`, `GetMissionControlData()`, and matching `Contract` extension methods.
- **Carry Over Lance State (`CombatState / CarryOverLanceState`, `QueueNextContract` & `LastLancePersistence`):** Captures the live ending state of all player-controlled `'Mechs` and `Vehicles` (front/rear armour, structure, blown-off limbs, component damage, box + internal ammo, heat, pilot injuries, and team GUID for BiggerDrops/CustomUnits >4-unit drops; distinguishes `DespawnedEscaped` from combat losses) in `Contract.CompleteContract` into a pending buffer promoted to `SimGameState.CompanyStats` (`MC_LastLanceSnapshot`) in `SimGameState.OnCompleteContract` (before `ClearCombat()`, so "Restart Mission" on a failed Stage 2 never overwrites Stage 1's snapshot). Hardened for BTA/RT (`GetMaxStructure > 0` guards for CustomUnits vehicles/Battle Armor, live ceiling clamps for MechEngineer/CAC, untouched passive effects on unchanged quirk/engine components). Applied in a follow-up contract either via the Designer `CombatState / CarryOverLanceState` node or via `"MissionControl": { "CarryOverLanceState": true }` on vanilla contracts. Visual limb collapse is reconciled through `MechDestructibleObject.Start()` Postfix (`CollapseSwap(true)` after `GatherRigidbodies()`), visibility/headlight/jumpjet suppression patches, and combined-mesh refresh. Pairing `"MissionControl": { "ImmediateConsecutiveDrop": true }` with a forced consecutive drop (or triggering the zero-code Designer `QueueNextContract` Trigger Result from the preceding mission, which queues `SimGameState.ForceTakeContract` -> `PendingMilestoneContract` in `ResolveCompleteContract`, skips returning to the Argo ship view, inherits factions/difficulty with optional offset, suppresses repair/training popups and deploys the surviving lance immediately) supports zero-C# multi-stage contracts while respecting slot limits, scripted slots and later-day Lance Configurator retries. `"MissionControl": { "Tags": [...] }` remains available for arbitrary modder/campaign tags.
- **Post-1.6 TODO (Urban Warfare):** Multi-mesh modular Urban Warfare (`uTech`) skyscrapers and Houdini VAT collapse buildings (`level84`..`level93` / `sharedassets84..93.assets`) plus optional `RequiredContentPack` DLC gating are deferred until after v1.6.

### Initialization flow
1. `Main.Init()` - Load settings, mod.json, create Harmony instance
2. `DataManager.Init()` - Load contract configs, lance data, props
3. `DataManager.SubscribeDeferredDefs()` - Wait for BattleTech DataManager
4. `LoadDeferredDefs()` - Load contractTypeBuilds/*.jsonc, encounter layers, mech/pilot data
5. `ContractTypeBuilder.Build()` - Parse JSONC into encounter GameObjects

## Key Data Formats

### Contract type build (contractTypeBuilds/*.jsonc)
```
Key: string (e.g. "Blackout")
Metadata: { DesignerVersion, MinCompatibleMCVersion, ContractTypeVersion, Authors }
GlobalData: { ContractObjectives[] }
Chunks[]: { Children[] with lance spawners, objectives, AI orders }
Triggers[]: { TriggerOn, SucceedOn, Conditionals[], Results[] }
```
Each contract type has `common.jsonc` plus optional map-specific overrides.

Custom contract types shipped by MC: SoloDuel (10000), DuoDuel (10001), Blackout (10002), HoldTheLine (10003), GuerillaWarfare (10004), ArtilleryAssault (10006).
Design notes are in `dev-docs/contract-types/hold-the-line.md` and `dev-docs/contract-types/guerilla-warfare.md`.

### settings.json
60+ config options including feature toggles: RandomSpawns, HotDropProtection, AdditionalLances,
ExtendedLances, ExtendedBoundaries, DynamicWithdraw, `ContractTypes.ExcludeContractTypes` (excludes any
vanilla or custom procedural contract type by internal name without breaking existing saves, Flashpoints or
story contracts), and `CustomContractTypes.Enable` (toggles all procedural custom contract types). Uses
`TypeNameHandling.All` for polymorphic deserialisation. All settings are overridable via `settings.modpack.json`
and `settings.user.json` (`SettingsOverride.cs`).

### mod.json
Declares DLL entry point, custom resource types (EncounterLayer), manifest paths, and
data addendum entries for contract type enumeration.

## CI/CD

**No standalone CI workflow.** MissionControl is built as part of Designer's GitHub Actions
workflow, which checks out the `develop` branch and builds it alongside Designer.

## Dependencies

- `BT-Mod-Dependencies/libs/` - Game DLLs, Harmony, Unity modules
- Krafs.Publicizer v2.2.1 - Accesses internal game APIs
- Newtonsoft.Json - All serialization
- 0Harmony - Runtime patching
- Assembly-CSharp (publicized) - HBS game code

## Gotchas

- All dev work happens on `develop` branch — `master` is the release branch
- The `docs/` folder contains a built Docusaurus website (HTML/JS), not source documentation
- settings.json uses `TypeNameHandling.All` which is critical for polymorphic deserialization
- Contract type builds use JSONC (JSON with comments) - standard JSON parsers will choke on them
- In-combat MC state (`EncounterTags`, `EncounterStats` and the game logic data behind `SetRelationship`/`SetAllTeamsRelationship`)
  lives on `MissionControl` in memory. `CombatStatePersistence` copies it into the `MC_CombatState` company stat when the game
  saves during combat, restores it in `GameInstanceLaunchContractFromSavePatch` and removes it in `OnCombatDestroyed`. New
  in-combat state that must survive a save needs adding there. `Delay` results are stored there too, matched on load by
  build order and name, and resumed in `EncounterLayerParentInitFromSavePassTwoPatch` once the contract type has been rebuilt.
