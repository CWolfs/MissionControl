using BattleTech;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class HoldTheLineEncounterRules : EncounterRules {
    public HoldTheLineEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[HoldTheLineEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances("WaveOneStartB", SpawnLogic.LookDirection.TOWARDS_TARGET, 100f, 400f,
        "SpawnerPlayerLance", SpawnLogic.LookDirection.AWAY_FROM_TARGET, 25f, 100f);
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[HoldTheLineEncounterRules] Building spawns rules");
      EncounterLogic.Add(new SpawnLanceMembersAroundTarget(this, "SpawnerPlayerLance", "SpawnerPlayerLance", "StagingRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 10f, 100f));
      EncounterLogic.Add(new SpawnLanceMembersAroundTarget(this, "WaveOneStartA", "WaveOneStartA", "StagingRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 10f, 80f));
      EncounterLogic.Add(new SpawnLanceMembersAroundTarget(this, "WaveOneStartB", "WaveOneStartB", "StagingRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 10f, 80f));
      EncounterLogic.Add(new SpawnLanceMembersAroundTarget(this, "WaveOneStartC", "WaveOneStartC", "StagingRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 10f, 80f));
    }

    public override void LinkObjectReferences(string mapName) {
      ObjectLookup["StagingRegion"] = EncounterLayerData.gameObject.FindRecursive("Region_Staging");
      ObjectLookup["WaveOneStartA"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Enemy_Wave1_A");
      ObjectLookup["WaveOneStartB"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Enemy_Wave1_B");
      ObjectLookup["WaveOneStartC"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Enemy_Wave1_C");
    }
  }
}
