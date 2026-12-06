using BattleTech;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class GuerillaWarfareEncounterRules : EncounterRules {
    public GuerillaWarfareEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[GuerillaWarfareEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances("SpawnerPlayerLance", SpawnLogic.LookDirection.TOWARDS_TARGET, 600f, 1000f,
        "SpawnerPlayerLance", SpawnLogic.LookDirection.AWAY_FROM_TARGET, 25f, 100f);
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[GuerillaWarfareEncounterRules] Building spawns rules");
      EncounterLogic.Add(new SpawnLanceAroundTarget(this, "SiteAResponse", "SiteARegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 250f, 400f, true));
      EncounterLogic.Add(new SpawnLanceAroundTarget(this, "SiteBResponse", "SiteBRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 250f, 400f, true));
      EncounterLogic.Add(new SpawnLanceAroundTarget(this, "SiteCResponse", "SiteCRegion", SpawnLogic.LookDirection.TOWARDS_TARGET, 250f, 400f, true));
    }

    public override void LinkObjectReferences(string mapName) {
      ObjectLookup["SiteARegion"] = EncounterLayerData.gameObject.FindRecursive("Region_Site_A");
      ObjectLookup["SiteBRegion"] = EncounterLayerData.gameObject.FindRecursive("Region_Site_B");
      ObjectLookup["SiteCRegion"] = EncounterLayerData.gameObject.FindRecursive("Region_Site_C");
      ObjectLookup["SiteAResponse"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Site_A_Response");
      ObjectLookup["SiteBResponse"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Site_B_Response");
      ObjectLookup["SiteCResponse"] = EncounterLayerData.gameObject.FindRecursive("Spawner_Site_C_Response");
    }
  }
}
