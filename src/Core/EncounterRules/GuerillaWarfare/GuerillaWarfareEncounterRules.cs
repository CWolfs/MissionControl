using UnityEngine;

using MissionControl.Logic;

namespace MissionControl.Rules {
  public class GuerillaWarfareEncounterRules : EncounterRules {
    private static readonly string[] RetreatAndBaseKeys = new[] {
      "SiteARally",
      "SiteBRally",
      "SiteCRally",
      "ExtractionRegion"
    };

    private static readonly string[] AllyAvoidKeys = new[] {
      "SiteARally",
      "SiteBRally",
      "SiteCRally"
    };

    public GuerillaWarfareEncounterRules() : base() { }

    public override void Build() {
      Main.Logger.Log("[GuerillaWarfareEncounterRules] Setting up rule object references");
      BuildRandomSpawns();
      BuildAdditionalLances(
        "SiteBRegion",
        SpawnLogic.LookDirection.AWAY_FROM_TARGET,
        96f,
        180f,
        "SpawnerPlayerLance",
        SpawnLogic.LookDirection.AWAY_FROM_TARGET,
        25f,
        100f,
        new AdditionalLanceSpawnOptions {
          UseEnemyFormationSpawn = true,
          EnemyHardAvoidTargetKeys = RetreatAndBaseKeys,
          EnemySoftAvoidTargetKeys = RetreatAndBaseKeys,
          AllyHardAvoidTargetKeys = AllyAvoidKeys,
          AllySoftAvoidTargetKeys = AllyAvoidKeys
        }
      );
    }

    public void BuildRandomSpawns() {
      if (!MissionControl.Instance.IsRandomSpawnsAllowed()) return;

      Main.Logger.Log("[GuerillaWarfareEncounterRules] Building spawns rules");
      AddOrdinaryResponseSpawn("SiteAResponse", "SiteARegion", "SiteAChunk");
      AddOrdinaryResponseSpawn("SiteBResponse", "SiteBRegion", "SiteBChunk");
      AddOrdinaryResponseSpawn("SiteCResponse", "SiteCRegion", "SiteCChunk");
    }

    private void AddOrdinaryResponseSpawn(string responseKey, string siteRegionKey, string siteChunkKey) {
      EncounterLogic.Add(
        new SpawnLanceAroundTarget(this, responseKey, responseKey, siteRegionKey, SpawnLogic.LookDirection.TOWARDS_TARGET, 24f, 72f, fitLanceMembers: true)
          .WithRequiredEnabledObjectKey(siteChunkKey)
          .WithReachabilityTargetKey(siteRegionKey)
          .WithStrictDistanceBand(maxWidenSteps: 2)
          .WithHardAvoidTargetKeys(RetreatAndBaseKeys)
          .WithSoftAvoidTargetKeys(RetreatAndBaseKeys)
      );
    }

    public override void LinkObjectReferences(string mapName) {
      GameObject layerGo = EncounterLayerData.gameObject;

      GameObject siteAChunk = layerGo.FindRecursive("Chunk_Site_A");
      GameObject siteBChunk = layerGo.FindRecursive("Chunk_Site_B");
      GameObject siteCChunk = layerGo.FindRecursive("Chunk_Site_C");
      GameObject siteAResponse = layerGo.FindRecursive("Spawner_Site_A_Response");
      GameObject siteBResponse = layerGo.FindRecursive("Spawner_Site_B_Response");
      GameObject siteCResponse = layerGo.FindRecursive("Spawner_Site_C_Response");

      ObjectLookup["SiteAChunk"] = siteAChunk;
      ObjectLookup["SiteBChunk"] = siteBChunk;
      ObjectLookup["SiteCChunk"] = siteCChunk;

      ObjectLookup["SiteARegion"] = layerGo.FindRecursive("Region_Site_A");
      ObjectLookup["SiteBRegion"] = layerGo.FindRecursive("Region_Site_B");
      ObjectLookup["SiteCRegion"] = layerGo.FindRecursive("Region_Site_C");

      ObjectLookup["SiteARally"] = layerGo.FindRecursive("Region_Rally_A");
      ObjectLookup["SiteBRally"] = layerGo.FindRecursive("Region_Rally_B");
      ObjectLookup["SiteCRally"] = layerGo.FindRecursive("Region_Rally_C");

      ObjectLookup["SiteAResponse"] = siteAResponse;
      ObjectLookup["SiteBResponse"] = siteBResponse;
      ObjectLookup["SiteCResponse"] = siteCResponse;

      ObjectLookup["ExtractionRegion"] = layerGo.FindRecursive("Region_Extraction");

      if (!IsEncounterObjectEnabled(siteAChunk)) ExcludeSpawnerFromSpawnSession(siteAResponse);
      if (!IsEncounterObjectEnabled(siteBChunk)) ExcludeSpawnerFromSpawnSession(siteBResponse);
      if (!IsEncounterObjectEnabled(siteCChunk)) ExcludeSpawnerFromSpawnSession(siteCResponse);
    }
  }
}
