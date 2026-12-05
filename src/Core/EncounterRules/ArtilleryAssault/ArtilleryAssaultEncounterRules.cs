using BattleTech;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class ArtilleryAssaultEncounterRules : EncounterRules {
    public ArtilleryAssaultEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[ArtilleryAssaultEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances("BatteryOne", SpawnLogic.LookDirection.TOWARDS_TARGET, 100f, 300f,
        "SpawnerPlayerLance", SpawnLogic.LookDirection.AWAY_FROM_TARGET, 25f, 100f);
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[ArtilleryAssaultEncounterRules] Building spawns rules");
      EncounterLogic.Add(new SpawnLanceMembersAroundTarget(this, "SpawnerPlayerLance", "SpawnerPlayerLance", "CityRegion", SpawnLogic.LookDirection.AWAY_FROM_TARGET, 150f, 300f));
    }

    public override void LinkObjectReferences(string mapName) {
      ObjectLookup["CityRegion"] = EncounterLayerData.gameObject.FindRecursive("Region_City");
      ObjectLookup["BatteryOne"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Battery_1");
    }
  }
}
