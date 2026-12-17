using UnityEngine;

using BattleTech;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class HoldTheLineEncounterRules : EncounterRules {
    private static readonly string[] PlayerHardAvoidKeys = new[] {
      "EnemyArtillery1",
      "EnemyArtillery2",
      "KillZone"
    };

    private static readonly string[] PlayerSoftAvoidKeys = new[] {
      "EnemyArtillery1",
      "EnemyArtillery2",
      "KillZone",
      "WaveOneStartA",
      "WaveOneStartB",
      "WaveOneStartC",
      "SplitColumn"
    };

    private static readonly string[] EnemySupportHardAvoidKeys = new[] {
      "KillZone",
      "StagingRegion",
      "EnemyArtillery1",
      "EnemyArtillery2"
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
          AllyHardAvoidTargetKeys = PlayerHardAvoidKeys,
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
          .WithHardAvoidTargetKeys(PlayerHardAvoidKeys)
          .WithSoftAvoidTargetKeys(PlayerSoftAvoidKeys)
      );
    }

    public override void LinkObjectReferences(string mapName) {
      GameObject layerGo = EncounterLayerData.gameObject;

      GameObject waveA = layerGo.FindRecursive("Spawner_Enemy_Wave1_A");
      GameObject waveB = layerGo.FindRecursive("Spawner_Enemy_Wave1_B");
      GameObject waveC = layerGo.FindRecursive("Spawner_Enemy_Wave1_C");
      GameObject killZone = layerGo.FindRecursive("Region_Kill_Zone");

      ObjectLookup["StagingRegion"] = layerGo.FindRecursive("Region_Staging");
      ObjectLookup["WaveOneStartA"] = waveA;
      ObjectLookup["WaveOneStartB"] = waveB;
      ObjectLookup["WaveOneStartC"] = waveC;
      ObjectLookup["SplitColumn"] = layerGo.FindRecursive("Spawner_Enemy_Split_Column");
      ObjectLookup["KillZone"] = killZone;
      ObjectLookup["EnemyArtillery1"] = layerGo.FindRecursive("Region_Enemy_Artillery_1");
      ObjectLookup["EnemyArtillery2"] = layerGo.FindRecursive("Region_Enemy_Artillery_2");
      ObjectLookup["ColumnSupport"] = ResolveColumnSupportAnchor(waveA, waveB, waveC, killZone);
    }

    private GameObject ResolveColumnSupportAnchor(GameObject waveA, GameObject waveB, GameObject waveC, GameObject killZone) {
      GameObject[] candidates = new[] { waveB, waveA, waveC };
      GameObject firstEnabled = null;
      for (int i = 0; i < candidates.Length; i++) {
        if (candidates[i] != null && IsEncounterObjectEnabled(candidates[i])) {
          firstEnabled = candidates[i];
          break;
        }
      }

      bool killZoneActive = IsEncounterObjectEnabled(killZone);
      if (!killZoneActive) {
        return firstEnabled ?? waveB ?? waveA ?? waveC;
      }

      RegionGameLogic killZoneRegion = killZone.GetComponent<RegionGameLogic>();
      float killZoneRadius = (killZoneRegion != null) ? killZoneRegion.radius : 64f;
      float preferredKillZoneClearance = killZoneRadius + 168f;
      Vector3 killZonePos = killZone.transform.position;
      Vector3 playerPos = (SpawnerPlayerLanceGo != null) ? SpawnerPlayerLanceGo.transform.position : Vector3.zero;
      bool hasPlayer = SpawnerPlayerLanceGo != null;

      GameObject bestLane = null;
      float bestScore = float.MinValue;

      for (int i = 0; i < candidates.Length; i++) {
        GameObject lane = candidates[i];
        if (lane == null || !IsEncounterObjectEnabled(lane)) continue;

        float distKillZone = lane.transform.position.DistanceFlat(killZonePos);
        float distPlayer = hasPlayer ? lane.transform.position.DistanceFlat(playerPos) : 1000f;

        // Prefer WaveOneStartB when it clears both the kill zone and the player flank comfortably
        if (i == 0 && distKillZone >= preferredKillZoneClearance && distPlayer >= 400f) {
          return lane;
        }

        float score = Mathf.Min(distKillZone, 400f) + ((distPlayer >= 400f) ? 500f : distPlayer);
        if (score > bestScore) {
          bestScore = score;
          bestLane = lane;
        }
      }

      return bestLane ?? firstEnabled ?? waveB ?? waveA ?? waveC;
    }
  }
}
