using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpawnHarness;

/// <summary>
/// Real-map verification suite for MissionControl's three v1.6 custom contract types:
/// ArtilleryAssault (6 maps x 6 contracts), GuerillaWarfare (7 maps x 6 contracts),
/// and HoldTheLine (8 maps x 6 contracts) = 126 real map/override combinations.
/// Loads actual common.jsonc + map overrides + contract overrides against BattleTech_Data terrain.
/// </summary>
internal static class CustomEncounterRulesSuite {
  private readonly record struct HardZone(string Name, Vec3 Center, float Radius);

  private sealed class RegionFixture {
    public string Name = "";
    public string ChunkName = "";
    public string ChunkGuid = "";
    public bool ChunkControlledByContract;
    public Vec3 Pos;
    public float Radius;
  }

  private sealed class SpawnerFixture {
    public string Name = "";
    public string ChunkName = "";
    public string ChunkGuid = "";
    public bool ChunkControlledByContract;
    public string BaseStartingStatus = "Active";
    public string Team = "";
    public Vec3 Pos;
    public float YawDeg;
    public List<Vec3> LocalOffsets = new();
  }

  private sealed class MapFixture {
    public string ContractType = "";
    public string FileName = "";
    public string MapId = "";
    public RectF Boundary;
    public Dictionary<string, RegionFixture> Regions = new(StringComparer.Ordinal);
    public Dictionary<string, SpawnerFixture> Spawners = new(StringComparer.Ordinal);
    public Dictionary<string, (string Guid, bool ControlledByContract, string BaseStartingStatus)> Chunks = new(StringComparer.Ordinal);
  }

  private sealed class OverrideFixture {
    public string Name = "";
    public Dictionary<string, (bool Enabled, string FirstGroup)> ChunkByGuid = new(StringComparer.OrdinalIgnoreCase);
  }

  private readonly record struct LanceProfile(string Label, int PlayerUnits, int EnemyAlUnits, int AllyAlUnits);

  public static int Run(List<MapData> maps, HexGrid hexGrid) {
    string repoRoot = ResolveMissionControlRoot();
    if (repoRoot == null) {
      Console.Error.WriteLine("[CustomEncounterRulesSuite] Could not locate MissionControl repo root (contractTypeBuilds/).");
      return 1;
    }

    var mapById = new Dictionary<string, MapData>(StringComparer.OrdinalIgnoreCase);
    foreach (MapData m in maps) {
      mapById[m.MapName] = m;
      string dirName = Path.GetFileName(Path.GetDirectoryName(m.SourcePath) ?? "");
      if (!string.IsNullOrEmpty(dirName) && !mapById.ContainsKey(dirName)) {
        mapById[dirName] = m;
      }
    }

    var profiles = new[] {
      new LanceProfile("4p/4e/4a", 4, 4, 4),
      new LanceProfile("8p/6e/6a", 8, 6, 6)
    };
    int[] seeds = { 101, 202, 303, 404, 505 };
    var expectedMaps = new Dictionary<string, int>(StringComparer.Ordinal) {
      ["ArtilleryAssault"] = 6,
      ["GuerillaWarfare"] = 7,
      ["HoldTheLine"] = 8
    };

    Console.WriteLine("[REAL-MAP CUSTOM ENCOUNTER RULES SUITE (ArtilleryAssault / GuerillaWarfare / HoldTheLine)]");
    Console.WriteLine("Tests all 21 real map builds x 6 contract overrides (126 combos x 5 seeds x 2 lance-size profiles = 1,260 runs) + baselines.\n");

    int totalViolations = 0;

    foreach (var profile in profiles) {
      Console.WriteLine($"=== Profile {profile.Label} (+2 Addtl Enemy + 1 Addtl Ally) ===");
      foreach (string ct in new[] { "ArtilleryAssault", "GuerillaWarfare", "HoldTheLine" }) {
        var mapFixtures = LoadMapFixtures(repoRoot, ct);
        var overrides = LoadOverrideFixtures(repoRoot, ct);
        if (mapFixtures.Count != expectedMaps[ct] || overrides.Count != 6) {
          Console.Error.WriteLine($"  ERROR: Unexpected fixture count for {ct} (maps={mapFixtures.Count}/{expectedMaps[ct]}, overrides={overrides.Count}/6)");
          totalViolations++;
          continue;
        }

        int baselineViol = 0;
        int runs = 0;
        int allOk = 0;
        int hardViol = 0;
        int hotDrops = 0;
        int terrainViol = 0;
        int authoredRestores = 0;
        int genFallbacks = 0;
        int disabledSiteCSkipped = 0;
        int disabledSiteCLeaks = 0;
        float maxPlayerSpread = 0f;
        float minPlayerToEnemy = float.MaxValue;
        List<string> sampleIssues = new();

        foreach (MapFixture mf in mapFixtures) {
          if (!mapById.TryGetValue(mf.MapId, out MapData mapData)) {
            Console.Error.WriteLine($"  ERROR: Map '{mf.MapId}' referenced by {ct}/{mf.FileName} was not found in BattleTech_Data!");
            totalViolations++;
            continue;
          }

          EncounterBoundary boundary = new(new List<RectF> { mf.Boundary });

          foreach (OverrideFixture ov in overrides) {
            bool IsChunkEnabled(string chunkName) {
              if (!mf.Chunks.TryGetValue(chunkName, out var ch)) return false;
              if (!ch.ControlledByContract) return true;
              return ov.ChunkByGuid.TryGetValue(ch.Guid, out var entry) && entry.Enabled;
            }

            // Mirrors EncounterChunkGameLogicApplyContractOverridePatch.Prefix
            bool IsChunkOpeningActive(string chunkName) {
              if (!mf.Chunks.TryGetValue(chunkName, out var ch)) return false;
              if (!ch.ControlledByContract) {
                return string.Equals(ch.BaseStartingStatus, "Active", StringComparison.OrdinalIgnoreCase);
              }
              if (!ov.ChunkByGuid.TryGetValue(ch.Guid, out var entry) || !entry.Enabled) return false;
              if (string.IsNullOrEmpty(entry.FirstGroup)) return true;
              return string.Equals(entry.FirstGroup, "Active", StringComparison.OrdinalIgnoreCase);
            }

            bool IsRegionEnabled(string regionName) =>
              mf.Regions.TryGetValue(regionName, out var r) && IsChunkEnabled(r.ChunkName);

            // 1. Authored baseline check (RandomSpawns OFF, 4-unit profile only)
            if (profile.PlayerUnits == 4 && ct == "ArtilleryAssault") {
              var pSp = mf.Spawners["Spawner_PlayerLance"];
              var authoredUnits = ComputeAuthoredWorldSpawns(mapData, hexGrid, pSp, 4);
              var playerHazards = BuildArtilleryAssaultPlayerHazards(mf, IsChunkEnabled, IsRegionEnabled, margin: 0f);
              for (int u = 0; u < authoredUnits.Count; u++) {
                foreach (var hz in playerHazards) {
                  float d = authoredUnits[u].FlatDistTo(hz.Center);
                  if (d < hz.Radius) {
                    baselineViol++;
                    if (sampleIssues.Count < 12) {
                      sampleIssues.Add($"[Baseline] {ct}/{mf.FileName}({ov.Name}) player u{u} at ({authoredUnits[u].X:F0},{authoredUnits[u].Z:F0}) inside {hz.Name} ({d:F1}m < {hz.Radius:F0}m)");
                    }
                  }
                }
              }
            }

            // 2. Multi-seed RandomSpawns + Additional Lances simulation
            foreach (int seed in seeds) {
              runs++;
              int effectiveSeed = DeriveDeterministicSeed(seed, ct, mf.FileName, ov.Name, profile.Label);
              Random rng = new(effectiveSeed);
              SpawnSession session = new(mapData, hexGrid, boundary) {
                UseBounded60mLocalCheck = true,
                UseSoftSpacing = true
              };

              HashSet<string> excludedSpawners = new(StringComparer.Ordinal);
              HashSet<string> movedSpawners = new(StringComparer.Ordinal);
              if (ct == "ArtilleryAssault") {
                movedSpawners.Add("Spawner_PlayerLance");
              } else if (ct == "GuerillaWarfare") {
                foreach (string sKey in new[] { "A", "B", "C" }) {
                  if (IsChunkEnabled($"Chunk_Site_{sKey}")) {
                    movedSpawners.Add($"Spawner_Site_{sKey}_Response");
                  } else {
                    excludedSpawners.Add($"Spawner_Site_{sKey}_Response");
                  }
                }
              } else if (ct == "HoldTheLine") {
                movedSpawners.Add("Spawner_PlayerLance");
              }

              List<Vec3> openingHostileUnits = new();
              foreach (var sp in mf.Spawners.Values) {
                if (!IsChunkEnabled(sp.ChunkName)) continue;
                if (excludedSpawners.Contains(sp.Name)) {
                  if (ct == "GuerillaWarfare" && sp.Name == "Spawner_Site_C_Response") disabledSiteCSkipped++;
                  continue;
                }
                if (movedSpawners.Contains(sp.Name)) continue;

                int count = sp.Name == "Spawner_PlayerLance" ? 4 : Math.Max(sp.LocalOffsets.Count, 4);
                var worldPts = ComputeAuthoredWorldSpawns(mapData, hexGrid, sp, count);
                session.AllPlacedSpawns.AddRange(worldPts);
                if (worldPts.Count > 0) {
                  session.PlacedLanceAnchors.Add(ComputeCentroid(worldPts));
                }
                if (IsChunkOpeningActive(sp.ChunkName) && sp.Team == "Target") {
                  openingHostileUnits.AddRange(worldPts);
                }
              }

              // Verify Site C response exclusion on 2-target GuerillaWarfare contracts
              if (ct == "GuerillaWarfare" && !IsChunkEnabled("Chunk_Site_C")) {
                var siteCRaw = ComputeAuthoredWorldSpawns(mapData, hexGrid, mf.Spawners["Spawner_Site_C_Response"], 4);
                foreach (Vec3 pt in siteCRaw) {
                  if (session.AllPlacedSpawns.Contains(pt)) {
                    disabledSiteCLeaks++;
                    if (sampleIssues.Count < 12) sampleIssues.Add($"[DisabledLeak] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} Site C response leaked into occupancy");
                  }
                }
              }

              bool runOk = true;
              List<Vec3> playerUnits = new();
              List<Vec3> enemyAlUnits = new();
              List<Vec3> allyAlUnits = new();
              List<Vec3> responseUnits = new();

              if (ct == "ArtilleryAssault") {
                var pSp = mf.Spawners["Spawner_PlayerLance"];
                var batt1 = mf.Spawners["Spawner_Battery_1"];
                var pHardZones = BuildArtilleryAssaultPlayerHazards(mf, IsChunkEnabled, IsRegionEnabled, margin: 24f);
                var eHardZones = new List<HardZone>();
                if (mf.Regions.TryGetValue("Region_City", out var cityReg)) {
                  eHardZones.Add(new HardZone("Region_City", cityReg.Pos, cityReg.Radius + 24f));
                }

                Vec3 pOrigin = ResolveVerifiedForSpawner(session, pSp, Vec3.Zero);
                Vec3 batt1Verified = ResolveVerifiedForSpawner(session, batt1, pOrigin);
                Vec3[] pLocalOffsets = ExpandLocalOffsets(pSp.LocalOffsets, profile.PlayerUnits);

                var pRes = PlaceFormationAroundTarget(session, pLocalOffsets, pOrigin, batt1.Pos, lookAway: false, pOrigin, batt1Verified, 24f, 96f, maxWidenSteps: 3, strictBand: true, isGenerated: false, pHardZones, null, 0f, rng);
                if (pRes.Success) {
                  playerUnits.AddRange(pRes.Units);
                } else {
                  authoredRestores++;
                  var authored = ComputeAuthoredWorldSpawns(mapData, hexGrid, pSp, profile.PlayerUnits);
                  playerUnits.AddRange(authored);
                  session.AllPlacedSpawns.AddRange(authored);
                  session.PlacedLanceAnchors.Add(ComputeCentroid(authored));
                }

                float spread = ComputeMaxPairwiseDist(playerUnits);
                if (spread > maxPlayerSpread) maxPlayerSpread = spread;
                hardViol += CountHardZoneViolations(playerUnits, pHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} Player", sampleIssues);

                Vec3 pReach = ResolveVerifiedFromPoints(session, playerUnits, Vec3.Zero);
                Vec3[] alOffsets = MakeDiagonalFormationOffsets(profile.EnemyAlUnits);
                for (int e = 0; e < 2; e++) {
                  var eRes = PlaceFormationAroundTarget(session, alOffsets, batt1Verified, batt1.Pos, lookAway: true, batt1Verified, pReach, 96f, 180f, maxWidenSteps: 7, strictBand: false, isGenerated: true, eHardZones, playerUnits, 200f, rng);
                  if (eRes.Success) {
                    enemyAlUnits.AddRange(eRes.Units);
                    if (eRes.UsedFallback) genFallbacks++;
                    hardViol += CountHardZoneViolations(eRes.Units, eHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1}", sampleIssues);
                  } else {
                    runOk = false;
                    if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1} failed to place");
                  }
                }

                // Runtime Ally AL is centred on player -> primary=player, secondary=null
                var aRes = PlaceMembersAroundTarget(session, profile.AllyAlUnits, pReach, pReach, secondaryReach: null, 25f, 100f, pHardZones, rng);
                if (aRes.Success) {
                  allyAlUnits.AddRange(aRes.Units);
                  hardViol += CountHardZoneViolations(aRes.Units, pHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL", sampleIssues);
                } else {
                  runOk = false;
                  if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL failed to place");
                }
              } else if (ct == "GuerillaWarfare") {
                var pSp = mf.Spawners["Spawner_PlayerLance"];
                playerUnits.AddRange(ComputeAuthoredWorldSpawns(mapData, hexGrid, pSp, 4));
                Vec3 pReach = ResolveVerifiedFromPoints(session, playerUnits, Vec3.Zero);
                if (profile.PlayerUnits > 4) {
                  // Mirrors AddCustomPlayerMechsBatch (SpawnObjectsAroundTarget around SpawnerPlayerLance)
                  var extraP = PlaceMembersAroundTarget(session, profile.PlayerUnits - 4, pReach, pReach, secondaryReach: null, 24f, 100f, null, rng);
                  if (extraP.Success) playerUnits.AddRange(extraP.Units);
                  else runOk = false;
                }
                float spread = ComputeMaxPairwiseDist(playerUnits);
                if (spread > maxPlayerSpread) maxPlayerSpread = spread;

                var retreatZones = new List<HardZone>();
                foreach (string rn in new[] { "Region_Rally_A", "Region_Rally_B", "Region_Rally_C", "Region_Extraction" }) {
                  if (IsRegionEnabled(rn)) {
                    var r = mf.Regions[rn];
                    retreatZones.Add(new HardZone(rn, r.Pos, r.Radius + 24f));
                  }
                }
                var allyZones = retreatZones.Where(z => z.Name != "Region_Extraction").ToList();

                foreach (string site in new[] { "A", "B", "C" }) {
                  if (!IsChunkEnabled($"Chunk_Site_{site}")) continue;
                  var respSp = mf.Spawners[$"Spawner_Site_{site}_Response"];
                  var siteReg = mf.Regions[$"Region_Site_{site}"];
                  Vec3 rOrigin = ResolveVerifiedForSpawner(session, respSp, pReach);
                  Vec3 siteVerified = ResolveVerifiedPoint(session, siteReg.Pos, pReach);
                  Vec3[] rLocalOffsets = ExpandLocalOffsets(respSp.LocalOffsets, 4);

                  // Matches updated ResolveLanceReachabilityTargets: primary=rOrigin, secondary=siteVerified
                  var rRes = PlaceFormationAroundTarget(session, rLocalOffsets, rOrigin, siteReg.Pos, lookAway: false, rOrigin, siteVerified, 24f, 72f, maxWidenSteps: 2, strictBand: true, isGenerated: false, retreatZones, playerUnits, 200f, rng);
                  if (rRes.Success) {
                    responseUnits.AddRange(rRes.Units);
                    hardViol += CountHardZoneViolations(rRes.Units, retreatZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} Resp{site}", sampleIssues);
                  } else {
                    authoredRestores++;
                    var authored = ComputeAuthoredWorldSpawns(mapData, hexGrid, respSp, 4);
                    responseUnits.AddRange(authored);
                    session.AllPlacedSpawns.AddRange(authored);
                    session.PlacedLanceAnchors.Add(ComputeCentroid(authored));
                    hardViol += CountHardZoneViolations(authored, retreatZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} Resp{site}(Restored)", sampleIssues);
                  }
                }

                var siteB = mf.Regions["Region_Site_B"];
                Vec3 siteBVerified = ResolveVerifiedPoint(session, siteB.Pos, pReach);
                Vec3[] alOffsets = MakeDiagonalFormationOffsets(profile.EnemyAlUnits);
                for (int e = 0; e < 2; e++) {
                  var eRes = PlaceFormationAroundTarget(session, alOffsets, siteBVerified, siteB.Pos, lookAway: true, siteBVerified, pReach, 96f, 180f, maxWidenSteps: 7, strictBand: false, isGenerated: true, retreatZones, playerUnits, 200f, rng);
                  if (eRes.Success) {
                    enemyAlUnits.AddRange(eRes.Units);
                    if (eRes.UsedFallback) genFallbacks++;
                    hardViol += CountHardZoneViolations(eRes.Units, retreatZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1}", sampleIssues);
                  } else {
                    runOk = false;
                    if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1} failed to place");
                  }
                }

                var aRes = PlaceMembersAroundTarget(session, profile.AllyAlUnits, pReach, pReach, secondaryReach: null, 25f, 100f, allyZones, rng);
                if (aRes.Success) {
                  allyAlUnits.AddRange(aRes.Units);
                  hardViol += CountHardZoneViolations(aRes.Units, allyZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL", sampleIssues);
                } else {
                  runOk = false;
                  if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL failed to place");
                }
              } else {
                // HoldTheLine
                var pSp = mf.Spawners["Spawner_PlayerLance"];
                var waveA = mf.Spawners["Spawner_Enemy_Wave1_A"];
                var waveB = mf.Spawners["Spawner_Enemy_Wave1_B"];
                var waveC = mf.Spawners["Spawner_Enemy_Wave1_C"];

                var pHardZones = new List<HardZone>();
                var eHardZones = new List<HardZone>();
                if (mf.Regions.TryGetValue("Region_Staging", out var stag)) {
                  eHardZones.Add(new HardZone("Region_Staging", stag.Pos, stag.Radius + 24f));
                }

                Vec3 pOrigin = ResolveVerifiedForSpawner(session, pSp, Vec3.Zero);
                Vec3 waveBVerified = ResolveVerifiedForSpawner(session, waveB, pOrigin);
                Vec3[] pLocalOffsets = ExpandLocalOffsets(pSp.LocalOffsets, profile.PlayerUnits);

                var pRes = PlaceFormationAroundTarget(session, pLocalOffsets, pOrigin, waveB.Pos, lookAway: false, pOrigin, waveBVerified, 24f, 72f, maxWidenSteps: 2, strictBand: true, isGenerated: false, pHardZones, null, 0f, rng);
                if (pRes.Success) {
                  playerUnits.AddRange(pRes.Units);
                } else {
                  authoredRestores++;
                  var authored = ComputeAuthoredWorldSpawns(mapData, hexGrid, pSp, profile.PlayerUnits);
                  playerUnits.AddRange(authored);
                  session.AllPlacedSpawns.AddRange(authored);
                  session.PlacedLanceAnchors.Add(ComputeCentroid(authored));
                }

                float spread = ComputeMaxPairwiseDist(playerUnits);
                if (spread > maxPlayerSpread) maxPlayerSpread = spread;
                hardViol += CountHardZoneViolations(playerUnits, pHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} Player", sampleIssues);

                Vec3 pReach = ResolveVerifiedFromPoints(session, playerUnits, Vec3.Zero);
                SpawnerFixture supportLane = ResolveHoldTheLineSupportLane(IsChunkEnabled, pSp.Pos, waveA, waveB, waveC);
                Vec3 supportVerified = ResolveVerifiedForSpawner(session, supportLane, pReach);

                Vec3[] alOffsets = MakeDiagonalFormationOffsets(profile.EnemyAlUnits);
                for (int e = 0; e < 2; e++) {
                  var eRes = PlaceFormationAroundTarget(session, alOffsets, supportVerified, pReach, lookAway: false, supportVerified, pReach, 72f, 168f, maxWidenSteps: 7, strictBand: false, isGenerated: true, eHardZones, playerUnits, 200f, rng);
                  if (eRes.Success) {
                    enemyAlUnits.AddRange(eRes.Units);
                    if (eRes.UsedFallback) genFallbacks++;
                    hardViol += CountHardZoneViolations(eRes.Units, eHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1}", sampleIssues);
                  } else {
                    runOk = false;
                    if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} EnemyAL{e + 1} failed to place");
                  }
                }

                var aRes = PlaceMembersAroundTarget(session, profile.AllyAlUnits, pReach, pReach, secondaryReach: null, 25f, 100f, pHardZones, rng);
                if (aRes.Success) {
                  allyAlUnits.AddRange(aRes.Units);
                  hardViol += CountHardZoneViolations(aRes.Units, pHardZones, $"{ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL", sampleIssues);
                } else {
                  runOk = false;
                  if (sampleIssues.Count < 12) sampleIssues.Add($"[Fail] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} AllyAL failed to place");
                }
              }

              if (runOk) allOk++;

              // Opening hot-drops (<200m between Player and Enemy ALs, plus moved player vs active opening enemies)
              List<Vec3> hotDropEnemies = new(enemyAlUnits.Count + openingHostileUnits.Count);
              hotDropEnemies.AddRange(enemyAlUnits);
              if (movedSpawners.Contains("Spawner_PlayerLance")) {
                hotDropEnemies.AddRange(openingHostileUnits);
              }
              if (playerUnits.Count > 0 && hotDropEnemies.Count > 0) {
                float nearest = float.MaxValue;
                foreach (Vec3 pu in playerUnits) {
                  foreach (Vec3 eu in hotDropEnemies) {
                    float d = pu.FlatDistTo(eu);
                    if (d < nearest) nearest = d;
                  }
                }
                if (nearest < minPlayerToEnemy) minPlayerToEnemy = nearest;
                if (nearest < 200f) {
                  hotDrops++;
                  if (sampleIssues.Count < 12) {
                    sampleIssues.Add($"[HotDrop] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} nearest P->E = {nearest:F1}m");
                  }
                }
              }

              // Final terrain, bounds, and overlap audit across ALL placed/moved lances (including Guerilla response lances)
              var placedToCheck = new List<Vec3>(playerUnits.Count + enemyAlUnits.Count + allyAlUnits.Count + responseUnits.Count);
              placedToCheck.AddRange(playerUnits);
              placedToCheck.AddRange(enemyAlUnits);
              placedToCheck.AddRange(allyAlUnits);
              placedToCheck.AddRange(responseUnits);
              for (int i = 0; i < placedToCheck.Count; i++) {
                Vec3 u = placedToCheck[i];
                if (!boundary.IsInEncounterBounds(u) || !session.EvaluateDrySpawnLive(u)) {
                  terrainViol++;
                  if (sampleIssues.Count < 12) sampleIssues.Add($"[Terrain] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} unit ({u.X:F0},{u.Z:F0}) OOB or non-dry");
                }
                for (int j = i + 1; j < placedToCheck.Count; j++) {
                  if (u.FlatSqrDistTo(placedToCheck[j]) < SpawnSession.MinUnitSpacingSqr) {
                    terrainViol++;
                    if (sampleIssues.Count < 12) sampleIssues.Add($"[Overlap] {ct}/{mf.FileName}({ov.Name}) seed={effectiveSeed} two placed units <13m apart");
                  }
                }
              }
            }
          }
        }

        // Assert disabled Site C response skipping actually executed on ShortFuse + Wolfpack (7 maps x 2 contracts x 5 seeds = 70)
        int expectedDisabledSiteC = (ct == "GuerillaWarfare") ? (7 * 2 * seeds.Length) : 0;
        if (disabledSiteCSkipped != expectedDisabledSiteC) {
          disabledSiteCLeaks++;
          sampleIssues.Add($"[DisabledCheck] Expected {expectedDisabledSiteC} disabled Site C skips, observed {disabledSiteCSkipped}");
        }

        int ctViolations = baselineViol + (runs - allOk) + hardViol + hotDrops + terrainViol + disabledSiteCLeaks;
        totalViolations += ctViolations;

        Console.WriteLine($"  {ct,-18} | Runs: {allOk,3}/{runs,-3} | BaseViol: {baselineViol} | HardViol: {hardViol} | HotDrops: {hotDrops} | TerrainViol: {terrainViol} | MinP->E: {(minPlayerToEnemy < 99999f ? minPlayerToEnemy : 0f),5:F0}m | MaxPSpread: {maxPlayerSpread,4:F0}m | Restores: {authoredRestores} | GenFB: {genFallbacks} | DisC: {disabledSiteCSkipped}/{expectedDisabledSiteC}");
        foreach (string issue in sampleIssues) {
          Console.WriteLine($"    ! {issue}");
        }
      }
      Console.WriteLine();
    }

    Console.WriteLine($"TOTAL CUSTOM ENCOUNTER RULES VIOLATIONS: {totalViolations}");
    return totalViolations == 0 ? 0 : 2;
  }

  private static int DeriveDeterministicSeed(int baseSeed, string ct, string mapFile, string ovName, string profileLabel) {
    unchecked {
      uint h = 2166136261u;
      void Mix(string s) {
        for (int i = 0; i < s.Length; i++) {
          h ^= s[i];
          h *= 16777619u;
        }
        h ^= 0xffu;
        h *= 16777619u;
      }
      Mix(ct);
      Mix(mapFile);
      Mix(ovName);
      Mix(profileLabel);
      h ^= (uint)baseSeed;
      h *= 16777619u;
      return (int)(h & 0x7fffffff);
    }
  }

  private static List<HardZone> BuildArtilleryAssaultPlayerHazards(
    MapFixture mf,
    Func<string, bool> isChunkEnabled,
    Func<string, bool> isRegionEnabled,
    float margin
  ) {
    var zones = new List<HardZone>();
    foreach (string rn in new[] { "Region_City", "Region_Spotters", "Region_Approach_1", "Region_Approach_2" }) {
      if (isRegionEnabled(rn)) {
        var r = mf.Regions[rn];
        zones.Add(new HardZone(rn, r.Pos, r.Radius + margin));
      }
    }

    if (isChunkEnabled("Chunk_Optional_Danger_Close")) {
      void AddDc(string rn, string reqChunk) {
        if ((reqChunk == null || isChunkEnabled(reqChunk)) && mf.Regions.TryGetValue(rn, out var r)) {
          zones.Add(new HardZone(rn, r.Pos, r.Radius + margin));
        }
      }
      AddDc("Region_Danger_Close_1", null);
      AddDc("Region_Danger_Close_2", "Chunk_Optional_Battery_2");
      AddDc("Region_Danger_Close_3", "Chunk_Optional_Battery_3");
      AddDc("Region_Danger_Close_Delta", "Chunk_Optional_Hidden_Battery_Sites");
      AddDc("Region_Danger_Close_Echo", "Chunk_Optional_Hidden_Battery_Sites");
    }

    return zones;
  }

  private static SpawnerFixture ResolveHoldTheLineSupportLane(
    Func<string, bool> isChunkEnabled,
    Vec3 playerPos,
    SpawnerFixture waveA,
    SpawnerFixture waveB,
    SpawnerFixture waveC
  ) {
    SpawnerFixture[] cands = { waveB, waveA, waveC };
    SpawnerFixture best = null;
    float bestDist = float.MinValue;

    for (int i = 0; i < cands.Length; i++) {
      SpawnerFixture lane = cands[i];
      if (lane == null || !isChunkEnabled(lane.ChunkName)) continue;
      float dPl = lane.Pos.FlatDistTo(playerPos);
      if (i == 0 && dPl >= 400f) return lane;
      if (dPl > bestDist) {
        bestDist = dPl;
        best = lane;
      }
    }

    return best ?? waveB ?? waveA ?? waveC;
  }

  private static bool IsHardExcluded(Vec3 pos, IReadOnlyList<HardZone> zones, IReadOnlyList<Vec3> playerPoints, float playerMinDist) {
    if (playerMinDist > 0f && playerPoints != null) {
      float minSqr = playerMinDist * playerMinDist;
      for (int i = 0; i < playerPoints.Count; i++) {
        if (pos.FlatSqrDistTo(playerPoints[i]) < minSqr) return true;
      }
    }
    if (zones != null) {
      for (int i = 0; i < zones.Count; i++) {
        float r = zones[i].Radius;
        if (pos.FlatSqrDistTo(zones[i].Center) < r * r) return true;
      }
    }
    return false;
  }

  private static int CountHardZoneViolations(List<Vec3> units, List<HardZone> zones, string label, List<string> sampleIssues) {
    int count = 0;
    for (int u = 0; u < units.Count; u++) {
      foreach (var z in zones) {
        float d = units[u].FlatDistTo(z.Center);
        if (d < z.Radius) {
          count++;
          if (sampleIssues.Count < 12) {
            sampleIssues.Add($"[HardZone] {label} u{u} ({units[u].X:F0},{units[u].Z:F0}) in {z.Name} ({d:F1}m < {z.Radius:F0}m)");
          }
        }
      }
    }
    return count;
  }

  private static SpawnerAlgorithms.LanceResult PlaceFormationAroundTarget(
    SpawnSession session,
    Vec3[] localOffsets,
    Vec3 orientationTarget,
    Vec3 lookTargetPos,
    bool lookAway,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float minDist,
    float maxDist,
    int maxWidenSteps,
    bool strictBand,
    bool isGenerated,
    IReadOnlyList<HardZone> hardZones,
    IReadOnlyList<Vec3> playerClearance,
    float hardPlayerMinDist,
    Random rng
  ) {
    SpawnerAlgorithms.LanceResult res = new();
    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) return res;

    List<Vec3> candidates = new(256);
    List<Vec3> failed = new(24);
    int budget = 180;
    float curMin = minDist, curMax = maxDist;
    int maxW = maxWidenSteps + 1;

    for (int w = 0; w < maxW && budget > 0; w++) {
      candidates.Clear();
      float minSqr = curMin * curMin, maxSqr = curMax * curMax;
      for (int i = 0; i < reachable.Count; i++) {
        Vec3 h = reachable[i];
        float d2 = h.FlatSqrDistTo(orientationTarget);
        if (d2 >= minSqr && d2 <= maxSqr && !IsHardExcluded(h, hardZones, playerClearance, hardPlayerMinDist)) {
          candidates.Add(h);
        }
      }
      if (candidates.Count > 0) {
        Shuffle(candidates, rng);
        if (TrySelectAndPackHard(session, candidates, 8, localOffsets, lookTargetPos, lookAway, primaryReach, secondaryReach, ref budget, failed, hardZones, playerClearance, hardPlayerMinDist, out Vec3 anchor, out List<Vec3> placed)) {
          res.Success = true;
          res.Anchor = anchor;
          res.Units = placed;
          session.AllPlacedSpawns.AddRange(placed);
          session.PlacedLanceAnchors.Add(anchor);
          return res;
        }
      }
      curMin = MathF.Max(10f, curMin - 25f);
      curMax += 50f;
    }

    if ((!strictBand || isGenerated) && budget > 0 && reachable.Count > 0) {
      float Pen(Vec3 h) {
        float d = h.FlatDistTo(orientationTarget);
        if (d < minDist) return minDist - d;
        if (d > maxDist) return d - maxDist;
        return 0f;
      }
      List<Vec3> closest = reachable.Where(h => !IsHardExcluded(h, hardZones, playerClearance, hardPlayerMinDist)).ToList();
      if (closest.Count > 0) {
        closest.Sort((a, b) => Pen(a).CompareTo(Pen(b)));
        int bandEnd = Math.Min(closest.Count, 24);
        ShuffleRange(closest, 0, bandEnd, rng);
        if (TrySelectAndPackHard(session, closest, 8, localOffsets, lookTargetPos, lookAway, primaryReach, secondaryReach, ref budget, failed, hardZones, playerClearance, hardPlayerMinDist, out Vec3 anchor, out List<Vec3> placed)) {
          res.Success = true;
          res.Anchor = anchor;
          res.Units = placed;
          res.UsedFallback = true;
          session.AllPlacedSpawns.AddRange(placed);
          session.PlacedLanceAnchors.Add(anchor);
          return res;
        }
      }
    }

    return res;
  }

  private static bool TrySelectAndPackHard(
    SpawnSession session,
    List<Vec3> candidates,
    int maxAnchors,
    Vec3[] localOffsets,
    Vec3 lookTargetPos,
    bool lookAway,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    ref int budget,
    List<Vec3> failedAnchors,
    IReadOnlyList<HardZone> hardZones,
    IReadOnlyList<Vec3> playerClearance,
    float hardPlayerMinDist,
    out Vec3 chosenAnchor,
    out List<Vec3> placed
  ) {
    chosenAnchor = Vec3.Zero;
    placed = null;
    const float minFailSqr = 48f * 48f;
    int attempts = 0;

    for (int i = 0; i < candidates.Count && attempts < maxAnchors && budget > 0; i++) {
      Vec3 anchor = candidates[i];
      if (IsHardExcluded(anchor, hardZones, playerClearance, hardPlayerMinDist)) continue;
      bool nearFail = false;
      for (int f = 0; f < failedAnchors.Count; f++) {
        if (anchor.FlatSqrDistTo(failedAnchors[f]) < minFailSqr) { nearFail = true; break; }
      }
      if (nearFail) continue;
      attempts++;

      Vec3 snapped = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, anchor);
      // Mirror Unity Transform.LookAt(lookTargetPos) yaw around Y axis before capturing desired member positions
      float dx = lookTargetPos.X - snapped.X;
      float dz = lookTargetPos.Z - snapped.Z;
      if (lookAway) { dx = -dx; dz = -dz; }
      float yawRad = (dx * dx + dz * dz > 0.0001f) ? MathF.Atan2(dx, dz) : 0f;
      float cos = MathF.Cos(yawRad), sin = MathF.Sin(yawRad);

      List<Vec3> curPlaced = new(localOffsets.Length);
      List<int> unplaced = new(localOffsets.Length);
      bool reqSec = secondaryReach.HasValue;

      for (int m = 0; m < localOffsets.Length; m++) {
        Vec3 o = localOffsets[m];
        Vec3 rotOffset = new(o.X * cos + o.Z * sin, 0f, -o.X * sin + o.Z * cos);
        Vec3 desired = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, snapped + rotOffset);
        bool ok = false;
        if (!IsHardExcluded(desired, hardZones, playerClearance, hardPlayerMinDist)
            && !session.IsTooCloseToExistingSpawns(desired, curPlaced)
            && budget > 0) {
          budget--;
          ok = session.IsHexValidForSpawnSession(desired, primaryReach, secondaryReach, curPlaced, true, reqSec);
        }
        if (ok) curPlaced.Add(desired);
        else unplaced.Add(m);
      }

      if (unplaced.Count > 0) {
        HashSet<Vec3> tried = new(curPlaced);
        int initialRadius = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(localOffsets.Length)) + 4, 6, 10);
        int[] radii = { initialRadius, Math.Max(initialRadius + 4, 14) };
        int next = 0;
        for (int pass = 0; pass < radii.Length && next < unplaced.Count && budget > 0; pass++) {
          List<Vec3> ring = session.HexGrid.GetGridPointsAroundPointWithinRadius(snapped, radii[pass]);
          ring.Sort((a, b) => a.FlatSqrDistTo(snapped).CompareTo(b.FlatSqrDistTo(snapped)));
          for (int r = 0; r < ring.Count && next < unplaced.Count && budget > 0; r++) {
            Vec3 hex = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, ring[r]);
            if (!tried.Add(hex) || !session.Boundary.IsInEncounterBounds(hex)) continue;
            if (IsHardExcluded(hex, hardZones, playerClearance, hardPlayerMinDist)) continue;
            if (session.IsTooCloseToExistingSpawns(hex, curPlaced)) continue;
            if (!session.NavMap.IsHexValidDrySpawn(hex)) continue;
            budget--;
            if (!session.IsHexValidForSpawnSession(hex, primaryReach, secondaryReach, curPlaced, true, reqSec)) continue;
            curPlaced.Add(hex);
            next++;
          }
        }
        if (next < unplaced.Count) {
          failedAnchors.Add(anchor);
          continue;
        }
      }

      chosenAnchor = snapped;
      placed = curPlaced;
      return true;
    }

    return false;
  }

  private static SpawnerAlgorithms.LanceResult PlaceMembersAroundTarget(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float minDist,
    float maxDist,
    IReadOnlyList<HardZone> hardZones,
    Random rng
  ) {
    SpawnerAlgorithms.LanceResult res = new();
    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) return res;

    List<Vec3> placed = new(unitCount);
    HashSet<Vec3> tried = new();
    List<Vec3> ring = new(256);
    float curMin = minDist, curMax = maxDist;
    float maxCap = MathF.Max(700f, maxDist);
    int budget = 180;

    for (int w = 0; w < 12 && placed.Count < unitCount && budget > 0; w++) {
      ring.Clear();
      float minSqr = curMin * curMin, maxSqr = curMax * curMax;
      for (int i = 0; i < reachable.Count; i++) {
        Vec3 h = reachable[i];
        if (tried.Contains(h)) continue;
        float d2 = h.FlatSqrDistTo(orientationTarget);
        if (d2 >= minSqr && d2 <= maxSqr) ring.Add(h);
      }
      Shuffle(ring, rng);
      for (int i = 0; i < ring.Count && placed.Count < unitCount && budget > 0; i++) {
        Vec3 h = ring[i];
        if (!tried.Add(h)) continue;
        if (IsHardExcluded(h, hardZones, null, 0f)) continue;
        if (session.IsTooCloseToExistingSpawns(h, placed)) continue;
        budget--;
        if (!session.IsHexValidForSpawnSession(h, primaryReach, secondaryReach, placed, true, secondaryReach.HasValue)) continue;
        placed.Add(h);
      }
      curMin = MathF.Max(10f, curMin - 25f);
      curMax = MathF.Min(maxCap, curMax + 50f);
    }

    if (placed.Count < unitCount && budget > 0) {
      ring.Clear();
      for (int i = 0; i < reachable.Count; i++) {
        if (!tried.Contains(reachable[i]) && !IsHardExcluded(reachable[i], hardZones, null, 0f)) {
          ring.Add(reachable[i]);
        }
      }
      if (ring.Count > 0) {
        float Pen(Vec3 h) {
          float d = h.FlatDistTo(orientationTarget);
          if (d < minDist) return minDist - d;
          if (d > maxDist) return d - maxDist;
          return 0f;
        }
        ring.Sort((a, b) => Pen(a).CompareTo(Pen(b)));
        int bandEnd = Math.Min(ring.Count, 32);
        ShuffleRange(ring, 0, bandEnd, rng);
        for (int i = 0; i < ring.Count && placed.Count < unitCount && budget > 0; i++) {
          Vec3 h = ring[i];
          if (!tried.Add(h)) continue;
          if (session.IsTooCloseToExistingSpawns(h, placed)) continue;
          budget--;
          if (!session.IsHexValidForSpawnSession(h, primaryReach, secondaryReach, placed, true, secondaryReach.HasValue)) continue;
          placed.Add(h);
        }
      }
    }

    if (placed.Count == unitCount) {
      res.Success = true;
      res.Anchor = ComputeCentroid(placed);
      res.Units = placed;
      session.AllPlacedSpawns.AddRange(placed);
      session.PlacedLanceAnchors.Add(res.Anchor);
    }
    return res;
  }

  private static Vec3 ResolveVerifiedForSpawner(SpawnSession s, SpawnerFixture sp, Vec3 connectivityRef) {
    var childPts = ComputeAuthoredWorldSpawns(s.Map, s.HexGrid, sp, Math.Max(sp.LocalOffsets.Count, 4));
    if (TryPickVerifiedFromPoints(s, childPts, connectivityRef, out Vec3 verifiedChild)) {
      return verifiedChild;
    }
    Vec3 snappedRoot = s.HexGrid.GetClosestHexLerpedPointOnGrid(s.Map, sp.Pos);
    if (IsVerifiedAnchorCandidate(s, snappedRoot, connectivityRef)) {
      return snappedRoot;
    }
    return ResolveVerifiedPoint(s, sp.Pos, connectivityRef);
  }

  private static Vec3 ResolveVerifiedFromPoints(SpawnSession s, List<Vec3> pts, Vec3 connectivityRef) {
    if (TryPickVerifiedFromPoints(s, pts, connectivityRef, out Vec3 verified)) {
      return verified;
    }
    return pts.Count > 0 ? ResolveVerifiedPoint(s, pts[0], connectivityRef) : Vec3.Zero;
  }

  private static bool TryPickVerifiedFromPoints(SpawnSession s, List<Vec3> pts, Vec3 connectivityRef, out Vec3 verified) {
    for (int i = 0; i < pts.Count; i++) {
      if (IsVerifiedAnchorCandidate(s, pts[i], connectivityRef)) {
        verified = pts[i];
        return true;
      }
    }
    verified = Vec3.Zero;
    return false;
  }

  private static bool IsVerifiedAnchorCandidate(SpawnSession s, Vec3 h, Vec3 connectivityRef) {
    if (!s.Boundary.IsInEncounterBounds(h) || !s.NavMap.IsHexValidDrySpawn(h)) return false;
    bool hasConn = connectivityRef.X != 0f || connectivityRef.Z != 0f;
    if (hasConn) {
      return s.NavMap.CanReachTarget(h, connectivityRef, true, true, out _);
    }
    List<Vec3> compScratch = new(256);
    return s.NavMap.TryGetReachableHexes(h, false, compScratch) && compScratch.Count >= 20;
  }

  private static Vec3 ResolveVerifiedPoint(SpawnSession s, Vec3 rawTarget, Vec3 connectivityRef) {
    HashSet<Vec3> visited = new();
    foreach (int radius in new[] { 5, 12 }) {
      List<Vec3> ring = s.HexGrid.GetGridPointsAroundPointWithinRadius(rawTarget, radius);
      ring.Sort((a, b) => a.FlatSqrDistTo(rawTarget).CompareTo(b.FlatSqrDistTo(rawTarget)));
      int probes = 0;
      foreach (Vec3 raw in ring) {
        Vec3 h = s.HexGrid.GetClosestHexLerpedPointOnGrid(s.Map, raw);
        if (!visited.Add(h)) continue;
        if (!s.Boundary.IsInEncounterBounds(h) || !s.NavMap.IsHexValidDrySpawn(h)) continue;
        probes++;
        if (IsVerifiedAnchorCandidate(s, h, connectivityRef)) return h;
        if (probes >= 25) break;
      }
    }
    return s.HexGrid.GetClosestHexLerpedPointOnGrid(s.Map, rawTarget);
  }

  private static Vec3[] ExpandLocalOffsets(List<Vec3> authoredOffsets, int desiredCount) {
    Vec3[] result = new Vec3[desiredCount];
    for (int i = 0; i < desiredCount; i++) {
      if (i < authoredOffsets.Count) {
        result[i] = authoredOffsets[i];
      } else {
        int extra = i - authoredOffsets.Count;
        result[i] = new Vec3(-24f * (extra + 1), 0f, 24f * (extra % 2 == 0 ? 1 : -1));
      }
    }
    return result;
  }

  private static List<Vec3> ComputeAuthoredWorldSpawns(MapData map, HexGrid hexGrid, SpawnerFixture sp, int unitCount) {
    Vec3[] offsets = ExpandLocalOffsets(sp.LocalOffsets, unitCount);
    float rad = sp.YawDeg * (MathF.PI / 180f);
    float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
    List<Vec3> result = new(offsets.Length);
    for (int i = 0; i < offsets.Length; i++) {
      Vec3 o = offsets[i];
      Vec3 rot = new(o.X * cos + o.Z * sin, 0f, -o.X * sin + o.Z * cos);
      result.Add(hexGrid.GetClosestHexLerpedPointOnGrid(map, sp.Pos + rot));
    }
    return result;
  }

  private static Vec3[] MakeDiagonalFormationOffsets(int count) {
    Vec3[] offsets = new Vec3[count];
    for (int i = 0; i < count; i++) {
      offsets[i] = new Vec3(i * 24f, 0f, i * 24f);
    }
    return offsets;
  }

  private static Vec3 ComputeCentroid(List<Vec3> pts) {
    if (pts.Count == 0) return Vec3.Zero;
    float x = 0f, y = 0f, z = 0f;
    foreach (var p in pts) { x += p.X; y += p.Y; z += p.Z; }
    return new Vec3(x / pts.Count, y / pts.Count, z / pts.Count);
  }

  private static float ComputeMaxPairwiseDist(List<Vec3> pts) {
    float maxD = 0f;
    for (int i = 0; i < pts.Count; i++) {
      for (int j = i + 1; j < pts.Count; j++) {
        float d = pts[i].FlatDistTo(pts[j]);
        if (d > maxD) maxD = d;
      }
    }
    return maxD;
  }

  private static void Shuffle<T>(List<T> list, Random rng) {
    for (int i = list.Count - 1; i > 0; i--) {
      int j = rng.Next(i + 1);
      (list[i], list[j]) = (list[j], list[i]);
    }
  }

  private static void ShuffleRange<T>(List<T> list, int start, int count, Random rng) {
    int end = Math.Min(list.Count, start + count);
    for (int i = end - 1; i > start; i--) {
      int j = rng.Next(start, i + 1);
      (list[i], list[j]) = (list[j], list[i]);
    }
  }

  private static string ResolveMissionControlRoot() {
    string dir = AppContext.BaseDirectory;
    for (int i = 0; i < 8 && dir != null; i++) {
      if (Directory.Exists(Path.Combine(dir, "contractTypeBuilds")) && Directory.Exists(Path.Combine(dir, "overrides"))) {
        return dir;
      }
      dir = Directory.GetParent(dir)?.FullName;
    }
    string cwd = Directory.GetCurrentDirectory();
    if (Directory.Exists(Path.Combine(cwd, "contractTypeBuilds"))) return cwd;
    return null;
  }

  private static JsonDocument ParseJsonc(string path) {
    string raw = File.ReadAllText(path);
    string stripped = Regex.Replace(raw, @"(?m)^\s*//.*$", "");
    return JsonDocument.Parse(stripped, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
  }

  private static List<MapFixture> LoadMapFixtures(string repoRoot, string contractType) {
    string dir = Path.Combine(repoRoot, "contractTypeBuilds", contractType);
    string commonPath = Path.Combine(dir, "common.jsonc");
    if (!File.Exists(commonPath)) return new List<MapFixture>();

    using JsonDocument commonDoc = ParseJsonc(commonPath);
    var baseChunks = new Dictionary<string, (string Guid, bool Cbc, string StartStatus)>(StringComparer.Ordinal);
    var baseRegions = new Dictionary<string, RegionFixture>(StringComparer.Ordinal);
    var baseSpawners = new Dictionary<string, SpawnerFixture>(StringComparer.Ordinal);
    var childNameByGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    foreach (JsonElement ch in commonDoc.RootElement.GetProperty("Chunks").EnumerateArray()) {
      string cName = ch.GetProperty("Name").GetString()!;
      string cGuid = ch.TryGetProperty("Guid", out var gEl) ? (gEl.GetString() ?? "") : "";
      bool cbc = ch.TryGetProperty("ControlledByContract", out var cbcEl) && cbcEl.GetBoolean();
      string startStatus = ch.TryGetProperty("StartingStatus", out var stEl) ? (stEl.GetString() ?? "Active") : "Active";
      baseChunks[cName] = (cGuid, cbc, startStatus);

      if (!ch.TryGetProperty("Children", out var childrenEl)) continue;
      foreach (JsonElement child in childrenEl.EnumerateArray()) {
        string type = child.TryGetProperty("Type", out var tEl) ? (tEl.GetString() ?? "") : "";
        string name = child.GetProperty("Name").GetString()!;
        string childGuid = child.TryGetProperty("Guid", out var cgEl) ? (cgEl.GetString() ?? "") : "";
        if (!string.IsNullOrEmpty(childGuid)) childNameByGuid[childGuid] = name;
        if (type == "Region" && child.TryGetProperty("Radius", out var rEl)) {
          baseRegions[name] = new RegionFixture {
            Name = name,
            ChunkName = cName,
            ChunkGuid = cGuid,
            ChunkControlledByContract = cbc,
            Radius = rEl.GetSingle()
          };
        } else if (type == "Spawner") {
          string team = child.TryGetProperty("Team", out var teamEl) ? (teamEl.GetString() ?? "") : "";
          baseSpawners[name] = new SpawnerFixture {
            Name = name,
            ChunkName = cName,
            ChunkGuid = cGuid,
            ChunkControlledByContract = cbc,
            BaseStartingStatus = startStatus,
            Team = team
          };
        }
      }
    }

    var results = new List<MapFixture>();
    foreach (string file in Directory.GetFiles(dir, "*.jsonc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) {
      string fn = Path.GetFileName(file);
      if (fn.Equals("common.jsonc", StringComparison.OrdinalIgnoreCase)) continue;

      using JsonDocument mapDoc = ParseJsonc(file);
      string layerId = mapDoc.RootElement.GetProperty("EncounterLayerId").GetString()!;
      string mapId = layerId.Split('.')[0];

      var mf = new MapFixture {
        ContractType = contractType,
        FileName = fn,
        MapId = mapId,
        Chunks = new Dictionary<string, (string, bool, string)>(baseChunks, StringComparer.Ordinal)
      };

      foreach (var kv in baseRegions) {
        mf.Regions[kv.Key] = new RegionFixture {
          Name = kv.Value.Name,
          ChunkName = kv.Value.ChunkName,
          ChunkGuid = kv.Value.ChunkGuid,
          ChunkControlledByContract = kv.Value.ChunkControlledByContract,
          Radius = kv.Value.Radius
        };
      }
      foreach (var kv in baseSpawners) {
        mf.Spawners[kv.Key] = new SpawnerFixture {
          Name = kv.Value.Name,
          ChunkName = kv.Value.ChunkName,
          ChunkGuid = kv.Value.ChunkGuid,
          ChunkControlledByContract = kv.Value.ChunkControlledByContract,
          BaseStartingStatus = kv.Value.BaseStartingStatus,
          Team = kv.Value.Team
        };
      }

      foreach (JsonElement ov in mapDoc.RootElement.GetProperty("Overrides").EnumerateArray()) {
        string path = ov.GetProperty("Path").GetString() ?? "";
        string targetName = null;
        var nameMatches = Regex.Matches(path, @"@\.Name == '([^']+)'");
        if (nameMatches.Count > 0) {
          targetName = nameMatches[^1].Groups[1].Value;
        } else {
          var guidMatches = Regex.Matches(path, @"@\.Guid == '([^']+)'");
          if (guidMatches.Count > 0 && childNameByGuid.TryGetValue(guidMatches[^1].Groups[1].Value, out string resolved)) {
            targetName = resolved;
          }
        }
        if (string.IsNullOrEmpty(targetName)) continue;
        JsonElement val = ov.GetProperty("Value");

        if (targetName == "EncounterBoundaryRect") {
          Vec3 bPos = ReadVec3(val.GetProperty("Position").GetProperty("Value"));
          float bw = val.GetProperty("Width").GetSingle();
          float bl = val.GetProperty("Length").GetSingle();
          mf.Boundary = new RectF(bPos.X - bw * 0.5f, bPos.Z - bl * 0.5f, bw, bl);
        } else if (mf.Regions.TryGetValue(targetName, out var reg)) {
          if (val.TryGetProperty("Position", out var posEl)) reg.Pos = ReadVec3(posEl.GetProperty("Value"));
          if (val.TryGetProperty("Radius", out var rEl)) reg.Radius = rEl.GetSingle();
        } else if (mf.Spawners.TryGetValue(targetName, out var sp)) {
          if (val.TryGetProperty("Position", out var posEl)) sp.Pos = ReadVec3(posEl.GetProperty("Value"));
          if (val.TryGetProperty("Rotation", out var rotEl)) sp.YawDeg = rotEl.GetProperty("Value").GetProperty("y").GetSingle();
          if (val.TryGetProperty("SpawnPointPositions", out var spsEl)) {
            sp.LocalOffsets.Clear();
            foreach (JsonProperty prop in spsEl.EnumerateObject()) {
              sp.LocalOffsets.Add(ReadVec3(prop.Value));
            }
          }
        }
      }

      results.Add(mf);
    }

    return results;
  }

  private static List<OverrideFixture> LoadOverrideFixtures(string repoRoot, string contractType) {
    string dir = Path.Combine(repoRoot, "overrides", "contracts", contractType.ToLowerInvariant());
    var results = new List<OverrideFixture>();
    if (!Directory.Exists(dir)) return results;

    foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) {
      using JsonDocument doc = ParseJsonc(file);
      var ov = new OverrideFixture { Name = Path.GetFileNameWithoutExtension(file) };
      if (doc.RootElement.TryGetProperty("chunkList", out var chunkListEl)) {
        foreach (JsonElement ch in chunkListEl.EnumerateArray()) {
          if (ch.TryGetProperty("encounterChunk", out var ec) && ec.TryGetProperty("EncounterObjectGuid", out var guidEl)) {
            string guid = guidEl.GetString() ?? "";
            bool en = ch.TryGetProperty("enableChunkFromContract", out var enEl) && enEl.GetBoolean();
            string firstGroup = "";
            if (ch.TryGetProperty("controlledByContractChunkGroupList", out var glEl) && glEl.ValueKind == JsonValueKind.Array && glEl.GetArrayLength() > 0) {
              firstGroup = glEl[0].GetString() ?? "";
            }
            if (!string.IsNullOrEmpty(guid)) ov.ChunkByGuid[guid] = (en, firstGroup);
          }
        }
      }
      results.Add(ov);
    }

    return results;
  }

  private static Vec3 ReadVec3(JsonElement el) => new(
    el.GetProperty("x").GetSingle(),
    el.TryGetProperty("y", out var yEl) ? yEl.GetSingle() : 0f,
    el.GetProperty("z").GetSingle()
  );
}
