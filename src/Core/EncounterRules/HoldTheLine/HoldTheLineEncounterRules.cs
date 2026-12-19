using UnityEngine;

using BattleTech;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class HoldTheLineEncounterRules : EncounterRules {
    private static readonly string[] PlayerSoftAvoidKeys = new[] {
      "WaveOneStartA",
      "WaveOneStartB",
      "WaveOneStartC",
      "SplitColumn"
    };

    private static readonly string[] EnemySupportHardAvoidKeys = new[] {
      "StagingRegion"
    };

    public HoldTheLineEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[HoldTheLineEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances(
        "ColumnSupport",
        SpawnLogic.LookDirection.TOWARDS_TARGET,
        72f,
        168f,
        "SpawnerPlayerLance",
        SpawnLogic.LookDirection.TOWARDS_TARGET,
        25f,
        100f,
        new AdditionalLanceSpawnOptions {
          UseEnemyFormationSpawn = true,
          EnemyLookTargetKey = "SpawnerPlayerLance",
          EnemyHardAvoidTargetKeys = EnemySupportHardAvoidKeys,
          EnemySoftAvoidTargetKeys = EnemySupportHardAvoidKeys,
          AllyLookTargetKey = "WaveOneStartB",
          AllySoftAvoidTargetKeys = PlayerSoftAvoidKeys
        }
      );
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[HoldTheLineEncounterRules] Building spawns rules");
      EncounterLogic.Add(
        new SpawnLanceAroundTarget(this, "SpawnerPlayerLance", "SpawnerPlayerLance", "WaveOneStartB", SpawnLogic.LookDirection.TOWARDS_TARGET, 24f, 72f, fitLanceMembers: true)
          .WithReachabilityTargetKey("WaveOneStartB")
          .WithStrictDistanceBand(maxWidenSteps: 2)
          .WithSoftAvoidTargetKeys(PlayerSoftAvoidKeys)
      );
    }

    public override void LinkObjectReferences(string mapName) {
      GameObject layerGo = EncounterLayerData.gameObject;

      GameObject waveA = layerGo.FindRecursive("Spawner_Enemy_Wave1_A");
      GameObject waveB = layerGo.FindRecursive("Spawner_Enemy_Wave1_B");
      GameObject waveC = layerGo.FindRecursive("Spawner_Enemy_Wave1_C");

      ObjectLookup["StagingRegion"] = layerGo.FindRecursive("Region_Staging");
      ObjectLookup["WaveOneStartA"] = waveA;
      ObjectLookup["WaveOneStartB"] = waveB;
      ObjectLookup["WaveOneStartC"] = waveC;
      ObjectLookup["SplitColumn"] = layerGo.FindRecursive("Spawner_Enemy_Split_Column");
      ObjectLookup["ColumnSupport"] = ResolveColumnSupportAnchor(waveA, waveB, waveC);
    }

    private GameObject ResolveColumnSupportAnchor(GameObject waveA, GameObject waveB, GameObject waveC) {
      GameObject[] candidates = new[] { waveB, waveA, waveC };
      Vector3 playerPos = (SpawnerPlayerLanceGo != null) ? SpawnerPlayerLanceGo.transform.position : Vector3.zero;
      bool hasPlayer = SpawnerPlayerLanceGo != null;

      GameObject bestLane = null;
      float bestDist = float.MinValue;

      for (int i = 0; i < candidates.Length; i++) {
        GameObject lane = candidates[i];
        if (lane == null || !IsEncounterObjectEnabled(lane)) continue;

        float distPlayer = hasPlayer ? lane.transform.position.DistanceFlat(playerPos) : 1000f;

        // Prefer WaveOneStartB when it clears the player flank comfortably
        if (i == 0 && distPlayer >= 400f) {
          return lane;
        }

        if (distPlayer > bestDist) {
          bestDist = distPlayer;
          bestLane = lane;
        }
      }

      return bestLane ?? waveB ?? waveA ?? waveC;
    }
  }
}
