using UnityEngine;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class ArtilleryAssaultEncounterRules : EncounterRules {
    private static readonly string[] PlayerHazardKeys = new[] {
      "CityRegion",
      "SpottersRegion",
      "Approach1Region",
      "Approach2Region",
      "DangerClose1",
      "DangerClose2",
      "DangerClose3",
      "DangerCloseDelta",
      "DangerCloseEcho"
    };

    private static readonly string[] PlayerSoftAvoidKeys = new[] {
      "CityRegion",
      "SpottersRegion",
      "Approach1Region",
      "Approach2Region"
    };

    private static readonly string[] EnemySupportHardAvoidKeys = new[] {
      "CityRegion"
    };

    public ArtilleryAssaultEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[ArtilleryAssaultEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances(
        "BatteryOne",
        SpawnLogic.LookDirection.AWAY_FROM_TARGET,
        96f,
        180f,
        "SpawnerPlayerLance",
        SpawnLogic.LookDirection.TOWARDS_TARGET,
        25f,
        100f,
        new AdditionalLanceSpawnOptions {
          UseEnemyFormationSpawn = true,
          EnemyHardAvoidTargetKeys = EnemySupportHardAvoidKeys,
          EnemySoftAvoidTargetKeys = EnemySupportHardAvoidKeys,
          AllyLookTargetKey = "BatteryOne",
          AllyHardAvoidTargetKeys = PlayerHazardKeys,
          AllySoftAvoidTargetKeys = PlayerSoftAvoidKeys
        }
      );
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[ArtilleryAssaultEncounterRules] Building spawns rules");
      EncounterLogic.Add(
        new SpawnLanceAroundTarget(this, "SpawnerPlayerLance", "SpawnerPlayerLance", "BatteryOne", SpawnLogic.LookDirection.TOWARDS_TARGET, 24f, 96f, fitLanceMembers: true)
          .WithReachabilityTargetKey("BatteryOne")
          .WithStrictDistanceBand(maxWidenSteps: 3)
          .WithHardAvoidTargetKeys(PlayerHazardKeys)
          .WithSoftAvoidTargetKeys(PlayerSoftAvoidKeys)
      );
    }

    public override void LinkObjectReferences(string mapName) {
      GameObject layerGo = EncounterLayerData.gameObject;

      ObjectLookup["CityRegion"] = layerGo.FindRecursive("Region_City");
      ObjectLookup["BatteryOne"] = layerGo.FindRecursive("Spawner_Battery_1");
      ObjectLookup["SpottersRegion"] = layerGo.FindRecursive("Region_Spotters");
      ObjectLookup["Approach1Region"] = layerGo.FindRecursive("Region_Approach_1");
      ObjectLookup["Approach2Region"] = layerGo.FindRecursive("Region_Approach_2");

      GameObject dangerCloseChunk = layerGo.FindRecursive("Chunk_Optional_Danger_Close");
      if (IsEncounterObjectEnabled(dangerCloseChunk)) {
        ObjectLookup["DangerClose1"] = layerGo.FindRecursive("Region_Danger_Close_1");

        if (IsEncounterObjectEnabled(layerGo.FindRecursive("Chunk_Optional_Battery_2"))) {
          ObjectLookup["DangerClose2"] = layerGo.FindRecursive("Region_Danger_Close_2");
        }
        if (IsEncounterObjectEnabled(layerGo.FindRecursive("Chunk_Optional_Battery_3"))) {
          ObjectLookup["DangerClose3"] = layerGo.FindRecursive("Region_Danger_Close_3");
        }
        if (IsEncounterObjectEnabled(layerGo.FindRecursive("Chunk_Optional_Hidden_Battery_Sites"))) {
          ObjectLookup["DangerCloseDelta"] = layerGo.FindRecursive("Region_Danger_Close_Delta");
          ObjectLookup["DangerCloseEcho"] = layerGo.FindRecursive("Region_Danger_Close_Echo");
        }
      }
    }
  }
}
