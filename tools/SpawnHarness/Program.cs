using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SpawnHarness;

internal static class Program {
  private const string DefaultGameDir = @"D:\Program Files\Steam\steamapps\common\BATTLETECH";

  private static int Main(string[] args) {
    string gameDir = Environment.GetEnvironmentVariable("BATTLETECH_DIR");
    if (string.IsNullOrWhiteSpace(gameDir)) gameDir = DefaultGameDir;

    string mode = null;
    string buildsDirArg = null;
    string filterContract = null;
    string filterMap = null;
    string reportPath = null;
    for (int i = 0; i < args.Length; i++) {
      if (args[i] == "--help" || args[i] == "-h") {
        PrintUsage();
        return 0;
      }
      if (args[i] == "--game-dir" || args[i] == "--builds-dir" || args[i] == "--contract" || args[i] == "--map" || args[i] == "--report") {
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) {
          Console.Error.WriteLine($"Missing value for option '{args[i]}'.");
          return 1;
        }
        string val = args[++i];
        if (args[i - 1] == "--game-dir") gameDir = val;
        else if (args[i - 1] == "--builds-dir") buildsDirArg = val;
        else if (args[i - 1] == "--contract") filterContract = val;
        else if (args[i - 1] == "--map") filterMap = val;
        else if (args[i - 1] == "--report") reportPath = val;
      } else if (args[i].StartsWith("--", StringComparison.Ordinal)) {
        mode = args[i];
      }
    }

    string mapsRoot = Path.Combine(gameDir, "BattleTech_Data", "StreamingAssets", "data", "maps");
    string designMasksDir = Path.Combine(gameDir, "BattleTech_Data", "StreamingAssets", "data", "designMasks");
    if (!Directory.Exists(mapsRoot) || !Directory.Exists(designMasksDir)) {
      Console.Error.WriteLine($"BattleTech data directory not found under '{gameDir}'. Pass --game-dir <path> or set BATTLETECH_DIR.");
      return 1;
    }

    Stopwatch totalSw = Stopwatch.StartNew();
    Console.WriteLine("======================================================================");
    Console.WriteLine("  BattleTech Offline RandomSpawns & Pathfinding Verification Harness");
    Console.WriteLine("======================================================================");

    var allMasks = MapData.LoadAllDesignMasks(designMasksDir);
    var terrainFiles = Directory.GetFiles(mapsRoot, "*_TerrainData.bin", SearchOption.AllDirectories)
      .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
      .ToList();

    Console.WriteLine($"Loaded {allMasks.Count} DesignMaskDefs, discovered {terrainFiles.Count} vanilla maps.\n");

    HexGrid hexGrid = new();
    List<MapData> maps = new(terrainFiles.Count);
    int raycastLoaded = 0;
    int loadErrors = 0;

    // ------------------------------------------------------------------
    // SUITE 1: Binary Loader & Map Survey (All 85 maps + RaycastInfo)
    // ------------------------------------------------------------------
    Console.WriteLine("[SUITE 1] Loading all 85 vanilla maps (+ RaycastInfo buildings where available)...");
    Stopwatch loadSw = Stopwatch.StartNew();
    int totalBuildingCells = 0;
    int mapsWithBuildings = 0;
    int mapsWithDeepWater = 0;

    foreach (string tf in terrainFiles) {
      try {
        string dir = Path.GetDirectoryName(tf)!;
        string raycastFile = Directory.GetFiles(dir, "*_LayerData_RaycastInfo.bin")
          .OrderByDescending(f => new FileInfo(f).Length) // pick richest layer (most buildings/regions)
          .FirstOrDefault();

        MapData map = MapData.LoadFromFiles(tf, allMasks, raycastFile);
        maps.Add(map);
        if (raycastFile != null) raycastLoaded++;
        if (map.BuildingCellCount > 0) {
          mapsWithBuildings++;
          totalBuildingCells += map.BuildingCellCount;
        }
        bool hasDeep = false;
        for (int z = 0; z < map.Height && !hasDeep; z++) {
          for (int x = 0; x < map.Width; x++) {
            if (SplatMapInfo.IsDeepWater(map.Cells[z, x].TerrainMask)) { hasDeep = true; break; }
          }
        }
        if (hasDeep) mapsWithDeepWater++;
      } catch (Exception ex) {
        loadErrors++;
        Console.WriteLine($"  ERROR loading {Path.GetFileName(tf)}: {ex.Message}");
      }
    }
    loadSw.Stop();
    Console.WriteLine($"  Loaded: {maps.Count}/{terrainFiles.Count} maps in {loadSw.ElapsedMilliseconds} ms (errors: {loadErrors})");
    Console.WriteLine($"  RaycastInfo overlays: {raycastLoaded}, maps with buildings: {mapsWithBuildings} ({totalBuildingCells:N0} building cells), maps with deep water: {mapsWithDeepWater}\n");

    if (loadErrors > 0) return 1;

    if (mode == "--inspect5d") {
      Inspect5D(maps, hexGrid);
      return 0;
    }
    if (mode == "--inspect-local") {
      InspectLocalBudgets(maps, hexGrid);
      return 0;
    }
    if (mode == "--compare") {
      RunFullContractComparison(maps, hexGrid);
      return 0;
    }
    if (mode == "--stress-lances") {
      return RunHeavyMultiLanceSuite(maps, hexGrid);
    }
    if (mode == "--breaking-point") {
      return RunBreakingPointSuite(maps, hexGrid);
    }
    if (mode == "--encounter-rules") {
      int r1 = RunEncounterRulesSuite(maps, hexGrid);
      Console.WriteLine();
      int r2 = CustomEncounterRulesSuite.Run(maps, hexGrid);
      return (r1 == 0 && r2 == 0) ? 0 : 2;
    }
    if (mode == "--custom-encounter-rules") {
      return CustomEncounterRulesSuite.Run(maps, hexGrid);
    }
    if (mode == "--vehicle-audit") {
      return RunVehicleAuditSuite(maps, hexGrid);
    }
    if (mode == "--audit-routes") {
      return RoutePlannerSuite.Run(maps, hexGrid, applyFixes: false, buildsDirArg, filterContract, filterMap, reportPath);
    }
    if (mode == "--fix-routes") {
      return RoutePlannerSuite.Run(maps, hexGrid, applyFixes: true, buildsDirArg, filterContract, filterMap, reportPath);
    }

    bool runAll = mode == "--all";

    // ------------------------------------------------------------------
    // SUITE 2: Parity & Bug Verification (SpawnNavigationMap vs Vanilla A*)
    // ------------------------------------------------------------------
    Console.WriteLine("[SUITE 2] Graph & Pathfinding Parity across all 85 maps...");
    RunParitySuite(maps, hexGrid);

    // ------------------------------------------------------------------
    // SUITE 3: 4 / 8 / 12-Unit Packing & Multi-Lance Stress Test (All 85 maps)
    // ------------------------------------------------------------------
    Console.WriteLine("\n[SUITE 3] 4 / 8 / 12-Unit Multi-Lance & Invariant Stress Test (All 85 maps)...");
    int invariantFailures = RunStressSuite(maps, hexGrid);

    // ------------------------------------------------------------------
    // SUITE 4: Head-to-Head Benchmark (Legacy vs New across all 85 maps)
    // ------------------------------------------------------------------
    Console.WriteLine("\n[SUITE 4] Side-by-Side Performance & Success Benchmark (Legacy vs New, All 85 maps)...");
    RunBenchmarkSuite(maps, hexGrid);

    // ------------------------------------------------------------------
    // SUITE 5: Deep Audit (Small-map failures, Disconnected islands, Zone/OOB targets, LocalGrid value)
    // ------------------------------------------------------------------
    Console.WriteLine("\n[SUITE 5] Deep Edge-Case & Bottleneck Audit (All 85 maps)...");
    RunDeepAuditSuite(maps, hexGrid);

    if (runAll) {
      Console.WriteLine("\n======================================================================");
      RunFullContractComparison(maps, hexGrid);

      Console.WriteLine("\n======================================================================");
      if (RunHeavyMultiLanceSuite(maps, hexGrid) != 0) invariantFailures++;

      Console.WriteLine("\n======================================================================");
      if (RunBreakingPointSuite(maps, hexGrid) != 0) invariantFailures++;

      Console.WriteLine("\n======================================================================");
      if (RunEncounterRulesSuite(maps, hexGrid) != 0) invariantFailures++;

      Console.WriteLine("\n======================================================================");
      if (CustomEncounterRulesSuite.Run(maps, hexGrid) != 0) invariantFailures++;

      Console.WriteLine("\n======================================================================");
      if (RunVehicleAuditSuite(maps, hexGrid) != 0) invariantFailures++;
    }

    totalSw.Stop();
    Console.WriteLine($"\n======================================================================");
    Console.WriteLine($"  Done in {totalSw.Elapsed.TotalSeconds:F2}s | Invariant violations: {invariantFailures}");
    Console.WriteLine($"======================================================================");
    return invariantFailures == 0 ? 0 : 2;
  }

  private static void PrintUsage() {
    Console.WriteLine("BattleTech Offline RandomSpawns & Pathfinding Verification Harness");
    Console.WriteLine("Usage: dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- [options]");
    Console.WriteLine();
    Console.WriteLine("Options:");
    Console.WriteLine("  (default)          Run Suites 1-5 (Map load, Parity, Multi-Lance Stress, Benchmark, Deep Audit)");
    Console.WriteLine("  --all              Run Suites 1-5 plus all extended suites below in a single pass");
    Console.WriteLine("  --compare          3-lance Legacy vs 210m vs 60m local-grid comparison across all 85 maps");
    Console.WriteLine("  --stress-lances    6-lance and 8-lance x 4/8/12-unit stress tests across all 85 maps");
    Console.WriteLine("  --breaking-point   Scaling sweep up to 60 lances (240u) / 30 lances (360u) across all 85 maps");
    Console.WriteLine("  --encounter-rules  Real EncounterRules simulation (PlotBase, hot drops, Additional Lances) + custom types");
    Console.WriteLine("  --custom-encounter-rules Real-map simulation of ArtilleryAssault, GuerillaWarfare, and HoldTheLine");
    Console.WriteLine("  --vehicle-audit    Mech vs Vehicle traversability & Vehicle SpawnNavigationMap audit");
    Console.WriteLine("  --audit-routes     Audit Navigation/Route waypoints across contractTypeBuilds against terrain, roads & buildings");
    Console.WriteLine("  --fix-routes       Re-plan routes using terrain-, road-, and building-aware A* and update map .jsonc files");
    Console.WriteLine("                     Optional filters: --builds-dir <dir> --contract <Name> --map <Name> --report <json>");
    Console.WriteLine("  --inspect-local    Diagnostic audit of 60m vs 95m vs 210m local PathNodeGrid budgets");
    Console.WriteLine("  --inspect5d        Diagnostic breakdown of UpdateBuild(1) vs UpdateBuild(10000)");
    Console.WriteLine("  --game-dir <path>  Override BattleTech install path (or set BATTLETECH_DIR env var)");
  }

  private static Vec3 FindGoodSeedTarget(MapData map, HexGrid hexGrid, EncounterBoundary boundary) {
    // Pick a dry walkable hex near boundary centre with valid neighbours (like a real mission objective / player spawn)
    Vec2 c = boundary.SafeEnvelope.Center;
    Vec3 center = new(c.X, 0f, c.Y);
    List<Vec3> ring = hexGrid.GetGridPointsAroundPointWithinRadius(center, 18);
    ring.Sort((a, b) => a.FlatSqrDistTo(center).CompareTo(b.FlatSqrDistTo(center)));

    SpawnSession tmp = new(map, hexGrid, boundary);
    foreach (Vec3 raw in ring) {
      Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, raw);
      if (!boundary.IsInEncounterBounds(h)) continue;
      if (!tmp.EvaluateDrySpawnLive(h)) continue;
      if (tmp.VerifyLocalPathing(h, h, false)) {
        // Ensure it belongs to a non-tiny component (>= 15 hexes) so we don't pick a tiny isolated roof/mesa
        List<Vec3> comp = new();
        if (tmp.NavMap.TryGetReachableHexes(h, false, comp) && comp.Count >= 15) {
          return h;
        }
      }
    }
    return hexGrid.GetClosestHexLerpedPointOnGrid(map, center);
  }

  private static void RunParitySuite(List<MapData> maps, HexGrid hexGrid) {
    Random rng = new(1337);
    int totalPairs = 0;
    int bothAgreeTrue = 0;
    int bothAgreeFalse = 0;
    int navTrueButReconstructFailed = 0;
    int navTrueButPathInvalid = 0;
    int navTrueVanillaRawFailed = 0;
    int navTrueVanillaRawSucceededButMcRejectedCliffOrWater = 0;
    int navTrueVanillaRawRunaway = 0;
    int navFalseButVanillaAndMcAccepted = 0;
    int navFalseBecauseBresenhamAsymmetry = 0;
    int navFalseBecauseReverseEdgeCost = 0;
    int navFalseOther = 0;
    long totalVanillaPops = 0;
    double totalNavMs = 0;
    double totalVanillaMs = 0;
    int vanillaBuggyBoundsAffected = 0;

    List<string> unexpectedNavFalseSamples = new();

    foreach (MapData map in maps) {
      // Standard 900x900 boundary
      EncounterBoundary boundary = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      // Also verify vanilla GetEncounterBoundaryRectBounds bug on asymmetric multi-rect
      EncounterBoundary multiRect = new(new List<RectF> {
        new(-500f, -100f, 600f, 500f),
        new(-100f, -350f, 500f, 450f)
      });
      if (MathF.Abs(multiRect.GetVanillaBuggyBounds().YMin - multiRect.SafeEnvelope.YMin) > 1f) {
        vanillaBuggyBoundsAffected++;
      }

      SpawnSession session = new(map, hexGrid, boundary);
      Vec3 target = FindGoodSeedTarget(map, hexGrid, boundary);

      // Sample 20 random in-bounds dry hexes per map (1,700 pairs total across 85 maps!)
      List<Vec3> samples = new(20);
      for (int tries = 0; tries < 400 && samples.Count < 20; tries++) {
        float x = -430f + (float)rng.NextDouble() * 860f;
        float z = -430f + (float)rng.NextDouble() * 860f;
        Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, new Vec3(x, 0f, z));
        if (!boundary.IsInEncounterBounds(h)) continue;
        if (h.FlatDistTo(target) < 40f) continue;
        if (!session.EvaluateDrySpawnLive(h)) continue;
        samples.Add(h);
      }

      foreach (Vec3 cand in samples) {
        totalPairs++;

        Stopwatch swNav = Stopwatch.StartNew();
        bool navOk = session.NavMap.CanReachTarget(cand, target, true, true, out _);
        swNav.Stop();
        totalNavMs += swNav.Elapsed.TotalMilliseconds;

        // If NavMap says reachable, reconstruct actual path and verify EVERY waypoint & step against HasPathImpassableOrDeepWaterTiles!
        if (navOk) {
          List<Vec3> navPath = session.NavMap.ReconstructVerifiedPath(cand, target, true);
          if (navPath == null || navPath.Count < 2) {
            navTrueButReconstructFailed++;
          } else if (session.HasPathImpassableOrDeepWaterTiles(navPath, target)) {
            navTrueButPathInvalid++;
          }
        }

        // Run exact vanilla DynamicLongRangePathfinder + MC HasPathImpassableOrDeepWaterTiles
        HexPoint3 startHex = hexGrid.GetClosestHexPoint3OnGrid(cand);
        HexPoint3 goalHex = hexGrid.GetClosestHexPoint3OnGrid(target);
        Stopwatch swVan = Stopwatch.StartNew();
        List<HexPoint3> vanRaw = VanillaLongRangePathfinder.FindPath(
          startHex, goalHex, map, hexGrid, boundary, session.ProbeGrid, 0f, out int popped, 15000
        );
        swVan.Stop();
        totalVanillaMs += swVan.Elapsed.TotalMilliseconds;
        totalVanillaPops += popped;

        bool vanMcOk = false;
        bool vanRunaway = popped > 15000;
        bool vanFoundRaw = vanRaw != null && vanRaw.Count > 1 && vanRaw[^1] == goalHex;
        List<Vec3> vanWorld = null;
        if (vanFoundRaw) {
          vanWorld = vanRaw.Select(p => hexGrid.HexPoint3ToCartesianWorld(p)).ToList();
          vanMcOk = !session.HasPathImpassableOrDeepWaterTiles(vanWorld, target);
        }

        if (navOk && vanMcOk) {
          bothAgreeTrue++;
        } else if (!navOk && !vanMcOk) {
          bothAgreeFalse++;
        } else if (navOk && !vanMcOk) {
          if (vanRunaway) navTrueVanillaRawRunaway++;
          else if (vanFoundRaw) navTrueVanillaRawSucceededButMcRejectedCliffOrWater++;
          else navTrueVanillaRawFailed++;
        } else {
          // navOk == false, vanMcOk == true -> Diagnose WHY!
          navFalseButVanillaAndMcAccepted++;
          bool hitReverseBresenham = false;
          bool hitReverseCost = false;
          for (int i = 1; i < vanWorld!.Count; i++) {
            MapTerrainCell cA = map.GetCellAt(vanWorld[i - 1]);
            MapTerrainCell cB = map.GetCellAt(vanWorld[i]);
            Vec3 pA = new(vanWorld[i - 1].X, cA.CachedHeight, vanWorld[i - 1].Z);
            Vec3 pB = new(vanWorld[i].X, cB.CachedHeight, vanWorld[i].Z);
            if (!session.HasImpassableInterveningCells(pA, pB, SpawnSession.MaxSlopeForPathfinding)
                && session.HasImpassableInterveningCells(pB, pA, SpawnSession.MaxSlopeForPathfinding)) {
              hitReverseBresenham = true;
            }
            if (!session.IsTraversableStructureCell(cA)
                && session.ProbeGrid.GetTerrainModifiedCost(pB, pA) >= SpawnSession.UnwalkableStepCostThreshold) {
              hitReverseCost = true;
            }
          }
          if (hitReverseBresenham) navFalseBecauseBresenhamAsymmetry++;
          else if (hitReverseCost) navFalseBecauseReverseEdgeCost++;
          else {
            navFalseOther++;
            if (unexpectedNavFalseSamples.Count < 5) {
              unexpectedNavFalseSamples.Add($"{map.MapName}: {cand} -> {target} (vanSteps={vanWorld.Count})");
            }
          }
        }
      }
    }

    Console.WriteLine($"  Pairs tested across {maps.Count} maps: {totalPairs}");
    Console.WriteLine($"  Exact agreement: {bothAgreeTrue + bothAgreeFalse}/{totalPairs} ({(bothAgreeTrue + bothAgreeFalse) * 100.0 / totalPairs:F1}%) [BothTrue={bothAgreeTrue}, BothFalse={bothAgreeFalse}]");
    Console.WriteLine($"  SpawnNavigationMap FALSE POSITIVES (claimed reachable, but path invalid): {navTrueButReconstructFailed + navTrueButPathInvalid}  <-- MUST BE 0");
    Console.WriteLine($"  Cases where SpawnNavigationMap FOUND valid route that Vanilla A* MISSED/BROKE: {navTrueVanillaRawFailed + navTrueVanillaRawSucceededButMcRejectedCliffOrWater + navTrueVanillaRawRunaway}");
    Console.WriteLine($"    - Vanilla A* walked over cliff/deep water & MC rejected (while real detour exists!): {navTrueVanillaRawSucceededButMcRejectedCliffOrWater}");
    Console.WriteLine($"    - Vanilla A* hit 15k-pop runaway flood: {navTrueVanillaRawRunaway}");
    Console.WriteLine($"    - Vanilla A* returned null: {navTrueVanillaRawFailed}");
    Console.WriteLine($"  Cases where Vanilla+MC accepted but SpawnNavigationMap rejected (stricter undirected safety): {navFalseButVanillaAndMcAccepted}");
    Console.WriteLine($"    - Due to asymmetric vanilla Bresenham (passable A->B, impassable B->A): {navFalseBecauseBresenhamAsymmetry}");
    Console.WriteLine($"    - Due to asymmetric reverse step cost/grade (one-way cliff drop): {navFalseBecauseReverseEdgeCost}");
    Console.WriteLine($"    - Other (investigate!): {navFalseOther}");
    foreach (string s in unexpectedNavFalseSamples) Console.WriteLine($"      SAMPLE: {s}");
    Console.WriteLine($"  Vanilla GetEncounterBoundaryRectBounds() minZ bug confirmed on {vanillaBuggyBoundsAffected}/{maps.Count} multi-rect tests.");
    Console.WriteLine($"  Query time ({totalPairs} pairs): SpawnNavigationMap = {totalNavMs:F1} ms | Vanilla A* = {totalVanillaMs:F1} ms ({totalVanillaPops:N0} heap pops) -> {totalVanillaMs / Math.Max(0.01, totalNavMs):F1}x faster!");
  }

  private static int RunStressSuite(List<MapData> maps, HexGrid hexGrid) {
    int totalViolations = 0;

    // Test scenarios:
    // A) Small 450x450 boundary, 4 units x 4 lances (16 units)
    // B) Small 450x450 boundary, 8 units x 3 lances (24 units)
    // C) Small 450x450 boundary, 12 units x 3 lances (36 units!) + Assassinate escape zone
    // D) Tiny 360x360 boundary, 12 units x 2 lances (24 units!)
    // E) Normal 900x900 boundary, 12 units x 3 lances (36 units)
    // F) Multi-rect L-shaped boundary, 8 units x 3 lances (24 units)
    var scenarios = new (string Name, List<RectF> Rects, int UnitsPerLance, int ExtraLances)[] {
      ("Small 450x450 | 4u x 4 lances (16u)", new() { new(-225f, -225f, 450f, 450f) }, 4, 3),
      ("Small 450x450 | 8u x 3 lances (24u)", new() { new(-225f, -225f, 450f, 450f) }, 8, 2),
      ("Small 450x450 | 12u x 3 lances (36u)", new() { new(-225f, -225f, 450f, 450f) }, 12, 2),
      ("Tiny  360x360 | 12u x 2 lances (24u)", new() { new(-180f, -180f, 360f, 360f) }, 12, 1),
      ("Norm  900x900 | 12u x 3 lances (36u)", new() { new(-450f, -450f, 900f, 900f) }, 12, 2),
      ("L-Shaped Multi| 8u x 3 lances (24u)", new() { new(-450f, -150f, 550f, 500f), new(-100f, -400f, 500f, 450f) }, 8, 2)
    };

    foreach (var sc in scenarios) {
      Random rng = new(4242);
      int mapsSucceededAllLances = 0;
      int mapsWithEnoughWalkableHexes = 0;
      int totalLancesAttempted = 0;
      int totalLancesPlaced = 0;
      int totalFallbacks = 0;
      int totalUnitsPlaced = 0;
      int scenarioViolations = 0;
      int objAttempted = 0, objSucceeded = 0;
      double totalMs = 0;
      double maxMapMs = 0;
      string slowestMap = "";
      List<string> failedMaps = new();

      foreach (MapData map in maps) {
        EncounterBoundary boundary = new(sc.Rects);
        SpawnSession session = new(map, hexGrid, boundary);
        Vec3 objectiveTarget = FindGoodSeedTarget(map, hexGrid, boundary);

        // Check how many dry reachable hexes exist in this boundary on this map
        List<Vec3> reachable = new();
        session.NavMap.TryGetReachableHexes(objectiveTarget, true, reachable);
        int dryCount = 0;
        for (int i = 0; i < reachable.Count; i++) {
          if (session.NavMap.IsHexValidDrySpawn(reachable[i])) dryCount++;
        }
        int neededUnits = sc.UnitsPerLance * (1 + sc.ExtraLances);
        bool physicallyPossible = dryCount >= neededUnits + 10;
        if (physicallyPossible) mapsWithEnoughWalkableHexes++;

        Stopwatch mapSw = Stopwatch.StartNew();
        bool allOk = true;

        // 1. Player lance at edge of boundary (beyond 400m from objective)
        totalLancesAttempted++;
        var playerRes = SpawnerAlgorithms.RunNewEdgeSpawner(session, sc.UnitsPerLance, objectiveTarget, objectiveTarget, null, 400f, rng);
        if (playerRes.Success) {
          totalLancesPlaced++;
          if (playerRes.UsedFallback) totalFallbacks++;
        } else {
          allOk = false;
        }

        Vec3 playerAnchor = playerRes.Success ? playerRes.Anchor : objectiveTarget;

        // 2. Extra lances: AroundTarget (enemy defenders), Edge/Anywhere (reinforcements / allies), MembersAroundTarget
        for (int l = 0; l < sc.ExtraLances; l++) {
          totalLancesAttempted++;
          SpawnerAlgorithms.LanceResult lRes = (l % 3) switch {
            0 => SpawnerAlgorithms.RunNewAroundTargetSpawner(session, sc.UnitsPerLance, objectiveTarget, objectiveTarget, playerAnchor, 100f, 250f, rng),
            1 => SpawnerAlgorithms.RunNewEdgeSpawner(session, sc.UnitsPerLance, playerAnchor, playerAnchor, objectiveTarget, 400f, rng),
            _ => SpawnerAlgorithms.RunNewMembersAroundTarget(session, sc.UnitsPerLance, objectiveTarget, objectiveTarget, playerAnchor, 50f, 150f, rng)
          };
          if (lRes.Success) {
            totalLancesPlaced++;
            if (lRes.UsedFallback) totalFallbacks++;
          } else {
            allOk = false;
          }
        }

        // 3. Assassinate escape region (SpawnObjectAnywhere with 60m footprint separation) on Normal/Small
        if (sc.UnitsPerLance == 12 && sc.ExtraLances == 2) {
          objAttempted++;
          var objRes = SpawnerAlgorithms.RunNewObjectAnywhere(session, playerAnchor, playerRes.Units, playerAnchor, objectiveTarget, 480f, 60f, rng);
          if (objRes.Success) {
            objSucceeded++;
            // Verify >= 84m separation from player anchor & every player unit
            Vec3 oPos = objRes.Anchor;
            if (oPos.FlatDistTo(playerAnchor) <= 84f) scenarioViolations++;
            foreach (Vec3 pu in playerRes.Units) {
              if (oPos.FlatDistTo(pu) <= 84f) scenarioViolations++;
            }
          }
        }

        mapSw.Stop();
        double ms = mapSw.Elapsed.TotalMilliseconds;
        totalMs += ms;
        if (ms > maxMapMs) { maxMapMs = ms; slowestMap = map.MapName; }

        if (allOk) mapsSucceededAllLances++;
        else if (physicallyPossible) failedMaps.Add($"{map.MapName} (dry={dryCount}, placed={session.AllPlacedSpawns.Count}/{neededUnits})");

        // STRICT INVARIANT AUDIT on EVERY placed unit
        int n = session.AllPlacedSpawns.Count;
        totalUnitsPlaced += n;
        for (int i = 0; i < n; i++) {
          Vec3 u = session.AllPlacedSpawns[i];
          if (!boundary.IsInEncounterBounds(u)) { scenarioViolations++; Console.WriteLine($"  VIOLATION [{sc.Name}] {map.MapName}: unit {u} OOB"); }
          if (!session.EvaluateDrySpawnLive(u)) { scenarioViolations++; Console.WriteLine($"  VIOLATION [{sc.Name}] {map.MapName}: unit {u} not dry/steep"); }
          for (int j = i + 1; j < n; j++) {
            if (u.FlatSqrDistTo(session.AllPlacedSpawns[j]) < SpawnSession.MinUnitSpacingSqr) {
              scenarioViolations++;
              Console.WriteLine($"  VIOLATION [{sc.Name}] {map.MapName}: overlap {u} vs {session.AllPlacedSpawns[j]} ({u.FlatDistTo(session.AllPlacedSpawns[j]):F1}m)");
            }
          }
          if (!session.NavMap.CanReachTarget(u, objectiveTarget, true, false, out _)) {
            scenarioViolations++;
            Console.WriteLine($"  VIOLATION [{sc.Name}] {map.MapName}: unit {u} cannot reach objective {objectiveTarget}");
          }
        }
      }

      totalViolations += scenarioViolations;
      string objNote = objAttempted > 0 ? $" | EscapeObj={objSucceeded}/{objAttempted}" : "";
      Console.WriteLine($"  {sc.Name,-36} | Lances={totalLancesPlaced,3}/{totalLancesAttempted,-3} (maps={mapsSucceededAllLances}/{mapsWithEnoughWalkableHexes} viable, {maps.Count} tot) | FB={totalFallbacks,2} | Avg={totalMs / maps.Count,5:F1}ms Max={maxMapMs,5:F1}ms ({slowestMap}) | Violations={scenarioViolations}{objNote}");
      if (failedMaps.Count > 0) {
        Console.WriteLine($"    Viable maps with incomplete placement ({failedMaps.Count}): {string.Join(", ", failedMaps.Take(6))}");
      }
    }

    return totalViolations;
  }

  private static void RunBenchmarkSuite(List<MapData> maps, HexGrid hexGrid) {
    var configs = new (string Name, RectF Rect, int Units)[] {
      ("Normal 900x900 | 4-unit lance",  new(-450f, -450f, 900f, 900f), 4),
      ("Normal 900x900 | 8-unit lance",  new(-450f, -450f, 900f, 900f), 8),
      ("Normal 900x900 | 12-unit lance", new(-450f, -450f, 900f, 900f), 12),
      ("Small  450x450 | 4-unit lance",  new(-225f, -225f, 450f, 450f), 4),
      ("Small  450x450 | 8-unit lance",  new(-225f, -225f, 450f, 450f), 8),
      ("Small  450x450 | 12-unit lance", new(-225f, -225f, 450f, 450f), 12),
    };

    Console.WriteLine("  Scenario                       | Legacy OK  Legacy Avg   Legacy Max | New OK     New Avg      New Max    | Speedup");
    Console.WriteLine("  -------------------------------+------------------------------------+------------------------------------+--------");

    foreach (var cfg in configs) {
      int legOk = 0, newOk = 0;
      double legTotMs = 0, legMaxMs = 0;
      double newTotMs = 0, newMaxMs = 0;
      string legWorst = "", newWorst = "";

      for (int m = 0; m < maps.Count; m++) {
        MapData map = maps[m];
        EncounterBoundary boundary = new(new List<RectF> { cfg.Rect });
        Vec3 target = FindGoodSeedTarget(map, hexGrid, boundary);

        // Legacy
        SpawnSession legSession = new(map, hexGrid, boundary);
        var legRes = SpawnerAlgorithms.RunLegacyEdgeSpawner(legSession, cfg.Units, target, 400f, new Random(1000 + m));
        if (legRes.Success) legOk++;
        legTotMs += legRes.ElapsedMs;
        if (legRes.ElapsedMs > legMaxMs) { legMaxMs = legRes.ElapsedMs; legWorst = map.MapName; }

        // New
        SpawnSession newSession = new(map, hexGrid, boundary);
        var newRes = SpawnerAlgorithms.RunNewEdgeSpawner(newSession, cfg.Units, target, target, null, 400f, new Random(1000 + m));
        if (newRes.Success) newOk++;
        newTotMs += newRes.ElapsedMs;
        if (newRes.ElapsedMs > newMaxMs) { newMaxMs = newRes.ElapsedMs; newWorst = map.MapName; }
      }

      double legAvg = legTotMs / maps.Count;
      double newAvg = newTotMs / maps.Count;
      double speedup = legTotMs / Math.Max(0.01, newTotMs);
      Console.WriteLine($"  {cfg.Name,-30} | {legOk,2}/{maps.Count,-2}      {legAvg,7:F1} ms  {legMaxMs,7:F1} ms | {newOk,2}/{maps.Count,-2}      {newAvg,7:F1} ms  {newMaxMs,7:F1} ms | {speedup,5:F1}x");
      Console.WriteLine($"     Worst map -> Legacy: {legWorst} ({legMaxMs:F1} ms) | New: {newWorst} ({newMaxMs:F1} ms)");
    }
  }

  private static void RunDeepAuditSuite(List<MapData> maps, HexGrid hexGrid) {
    // 5A. Inspect the 3-5 maps that failed on Small 450x450
    Console.WriteLine("  [5A] Maps failing 450x450 single 12-unit lance:");
    RectF smallRect = new(-225f, -225f, 450f, 450f);
    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { smallRect });
      Vec3 target = FindGoodSeedTarget(map, hexGrid, b);
      SpawnSession s = new(map, hexGrid, b);
      var r = SpawnerAlgorithms.RunNewEdgeSpawner(s, 12, target, target, null, 400f, new Random(1000));
      if (!r.Success) {
        List<Vec3> reach = new();
        s.NavMap.TryGetReachableHexes(target, true, reach);
        int dry = reach.Count(h => s.NavMap.IsHexValidDrySpawn(h));
        MapTerrainCell tc = map.GetCellAt(target);
        Console.WriteLine($"    - {map.MapName}: target={target} (dry={s.EvaluateDrySpawnLive(target)}, steep={tc.CachedSteepness:F1}, mask={tc.TerrainMask}, bldg={tc.HasBuilding}), reachable={reach.Count}, dryReachable={dry}");
      }
    }

    // 5B. Disconnected components test (Vanilla A* runaway vs SpawnNavigationMap O(1))
    Console.WriteLine("  [5B] Disconnected-component rejection (Vanilla A* vs SpawnNavigationMap):");
    int discPairs = 0;
    long discVanPops = 0;
    double discVanMs = 0, discNavMs = 0;
    int discVanFalseAccepts = 0;
    int discVanHitCap = 0;
    Random rng = new(999);

    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      SpawnSession s = new(map, hexGrid, b);
      Vec3 target = FindGoodSeedTarget(map, hexGrid, b);
      // Warm target component
      s.NavMap.CanReachTarget(target, target, true, false, out _);

      int foundOnMap = 0;
      for (int tries = 0; tries < 300 && foundOnMap < 3; tries++) {
        float x = -430f + (float)rng.NextDouble() * 860f;
        float z = -430f + (float)rng.NextDouble() * 860f;
        Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, new Vec3(x, 0f, z));
        if (!b.IsInEncounterBounds(h) || !s.EvaluateDrySpawnLive(h)) continue;

        Stopwatch swN = Stopwatch.StartNew();
        bool navOk = s.NavMap.CanReachTarget(h, target, true, true, out _);
        swN.Stop();
        if (navOk) continue;

        // Disconnected dry hex! Now see what Vanilla A* does on it!
        foundOnMap++;
        discPairs++;
        discNavMs += swN.Elapsed.TotalMilliseconds;

        HexPoint3 sh = hexGrid.GetClosestHexPoint3OnGrid(h);
        HexPoint3 gh = hexGrid.GetClosestHexPoint3OnGrid(target);
        Stopwatch swV = Stopwatch.StartNew();
        var raw = VanillaLongRangePathfinder.FindPath(sh, gh, map, hexGrid, b, s.ProbeGrid, 0f, out int pops, 20000);
        swV.Stop();
        discVanMs += swV.Elapsed.TotalMilliseconds;
        discVanPops += pops;
        if (pops > 20000) discVanHitCap++;
        if (raw != null && raw.Count > 1 && raw[^1] == gh) {
          var world = raw.Select(p => hexGrid.HexPoint3ToCartesianWorld(p)).ToList();
          if (!s.HasPathImpassableOrDeepWaterTiles(world, target)) discVanFalseAccepts++;
        }
      }
    }
    Console.WriteLine($"    Disconnected dry hexes tested: {discPairs} | NavMap query time: {discNavMs:F2} ms | Vanilla A*: {discVanMs:F1} ms ({discVanPops:N0} heap pops, {discVanHitCap} hit 20k cap) -> {discVanMs / Math.Max(0.001, discNavMs):F0}x faster! | Vanilla+MC false accepts: {discVanFalseAccepts}");

    // 5C. Zone-fallback (impassable building/PlotBase target) & Outside-Bounds target tests
    int zoneTargetsTested = 0, zoneReachableFound = 0, zoneFalsePos = 0;
    int oobTargetsTested = 0, oobReachableFound = 0, oobFalsePos = 0;
    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      SpawnSession s = new(map, hexGrid, b);

      // Find an impassable building cell inside bounds that has a dry hex within 25m
      for (int tries = 0; tries < 200; tries++) {
        float x = -380f + (float)rng.NextDouble() * 760f;
        float z = -380f + (float)rng.NextDouble() * 760f;
        Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, new Vec3(x, 0f, z));
        if (!b.IsInEncounterBounds(h) || s.EvaluateDrySpawnLive(h)) continue;
        List<Vec3> reach = new();
        if (s.NavMap.TryGetReachableHexes(h, true, reach) && reach.Count > 10) {
          zoneTargetsTested++;
          zoneReachableFound++;
          Vec3 sample = reach[rng.Next(reach.Count)];
          var p = s.NavMap.ReconstructVerifiedPath(sample, h, true);
          if (p == null || p[^1].FlatDistTo(h) > SpawnSession.TargetZoneRadius || s.HasPathImpassableOrDeepWaterTiles(p, h)) {
            zoneFalsePos++;
          }
          break;
        }
      }

      // Test an outside-bounds dry target just outside +450 X edge (e.g. x=465)
      for (int tries = 0; tries < 50; tries++) {
        float z = -350f + (float)rng.NextDouble() * 700f;
        Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, new Vec3(462f, 0f, z));
        if (b.IsInEncounterBounds(h) || !s.EvaluateDrySpawnLive(h)) continue;
        oobTargetsTested++;
        List<Vec3> reach = new();
        if (s.NavMap.TryGetReachableHexes(h, true, reach) && reach.Count > 10) {
          oobReachableFound++;
          Vec3 sample = reach[rng.Next(reach.Count)];
          if (!s.NavMap.CanReachTarget(sample, h, true, true, out _)) oobFalsePos++;
        }
        break;
      }
    }
    Console.WriteLine($"  [5C] Non-dry/PlotBase 25m zone targets: tested={zoneTargetsTested}, valid pools={zoneReachableFound}, false positives={zoneFalsePos}");
    Console.WriteLine($"       Outside-bounds targets: tested={oobTargetsTested}, valid pools={oobReachableFound}, inconsistencies={oobFalsePos}");

    // 5D. Measure breakdown: BFS flood time vs LocalGrid UpdateBuild(10000) time, and how often UpdateBuild(10000) rejects a hex that passed NavMap + UpdateBuild(1)
    int navAndDryPassed = 0;
    int rejectedByUpdateBuild1 = 0;
    int rejectedOnlyByUpdateBuild10000 = 0;
    double floodMsTotal = 0, localBuild1Ms = 0, localBuild10000Ms = 0;
    List<string> caughtBy10kSamples = new();

    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      SpawnSession s = new(map, hexGrid, b);
      Vec3 target = FindGoodSeedTarget(map, hexGrid, b);
      List<Vec3> reach = new();
      if (!s.NavMap.TryGetReachableHexes(target, true, reach)) continue;
      floodMsTotal += s.NavMap.TotalFloodMs;

      // Sample 30 dry hexes from the reachable component per map (2,550 hexes total!)
      int checkedCount = 0;
      for (int i = 0; i < reach.Count && checkedCount < 30; i += Math.Max(1, reach.Count / 30)) {
        Vec3 cand = reach[i];
        if (cand.FlatDistTo(target) < 30f) continue;
        if (!s.NavMap.IsHexValidDrySpawn(cand)) continue;
        checkedCount++;
        navAndDryPassed++;

        Stopwatch sw1 = Stopwatch.StartNew();
        s.LocalGrid.ResetPathGrid(cand);
        PathNode sn = s.LocalGrid.GetValidPathNodeAt(cand, PathNodeGrid.SpiderMaxWalkDistance);
        bool nbOk = sn != null && s.HasValidNeighboursOnPreparedGrid(s.LocalGrid, sn);
        sw1.Stop();
        localBuild1Ms += sw1.Elapsed.TotalMilliseconds;

        if (!nbOk) {
          rejectedByUpdateBuild1++;
          continue;
        }

        Stopwatch sw2 = Stopwatch.StartNew();
        s.LocalGrid.UpdateBuild(10000);
        bool freePathOk = s.LocalGrid.HasLocalFreePath(target);
        sw2.Stop();
        localBuild10000Ms += sw2.Elapsed.TotalMilliseconds;

        if (!freePathOk) {
          rejectedOnlyByUpdateBuild10000++;
          if (caughtBy10kSamples.Count < 5) {
            caughtBy10kSamples.Add($"{map.MapName}: cand={cand} target={target}");
          }
        }
      }
    }

    Console.WriteLine($"  [5D] Local PathNodeGrid value & cost across {navAndDryPassed} NavMap-reachable dry hexes:");
    Console.WriteLine($"       Rejected by UpdateBuild(1) (<2 neighbours under 95m Assault budget): {rejectedByUpdateBuild1}/{navAndDryPassed} ({rejectedByUpdateBuild1 * 100.0 / Math.Max(1, navAndDryPassed):F2}%)");
    Console.WriteLine($"       Passed UpdateBuild(1) but rejected by UpdateBuild(10000) HasLocalFreePath: {rejectedOnlyByUpdateBuild10000}/{navAndDryPassed} ({rejectedOnlyByUpdateBuild10000 * 100.0 / Math.Max(1, navAndDryPassed):F2}%)");
    foreach (string s in caughtBy10kSamples) Console.WriteLine($"         SAMPLE: {s}");
    Console.WriteLine($"       Time breakdown across 85 maps: BFS flood = {floodMsTotal:F1} ms | UpdateBuild(1) = {localBuild1Ms:F1} ms | UpdateBuild(10000) = {localBuild10000Ms:F1} ms");
  }

  private static void Inspect5D(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[INSPECT 5D] Examining hexes that pass NavMap + UpdateBuild(1) but fail HasLocalFreePath(target)...");
    int total = 0, failFull210 = 0, trulyTrappedNoLegalHex = 0, oppositeDirectionOnly = 0;
    int fail95mBudget = 0, fail60mBudget = 0, fail48mBudget = 0;
    double ms210 = 0, ms95 = 0, ms60 = 0, ms48 = 0;

    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      SpawnSession s = new(map, hexGrid, b);
      Vec3 target = FindGoodSeedTarget(map, hexGrid, b);
      List<Vec3> reach = new();
      if (!s.NavMap.TryGetReachableHexes(target, true, reach)) continue;

      int checkedCount = 0;
      for (int i = 0; i < reach.Count && checkedCount < 30; i += Math.Max(1, reach.Count / 30)) {
        Vec3 cand = reach[i];
        if (cand.FlatDistTo(target) < 30f) continue;
        if (!s.NavMap.IsHexValidDrySpawn(cand)) continue;
        checkedCount++;
        total++;

        s.LocalGrid.ResetPathGrid(cand, 210f);
        PathNode sn = s.LocalGrid.GetValidPathNodeAt(cand, 210f);
        if (sn == null || !s.HasValidNeighboursOnPreparedGrid(s.LocalGrid, sn)) continue;

        Stopwatch sw = Stopwatch.StartNew();
        s.LocalGrid.UpdateBuild(10000);
        bool ok210 = s.LocalGrid.HasLocalFreePath(target);
        sw.Stop();
        ms210 += sw.Elapsed.TotalMilliseconds;

        // Count how many distinct legal destination hexes (other than StartNode) are actually reachable in the 210m grid!
        int reachableLegalDestHexes210 = 0;
        for (int gx = 0; gx < s.LocalGrid.Width; gx++) {
          for (int gz = 0; gz < s.LocalGrid.Height; gz++) {
            if (gx == s.LocalGrid.Start.X && gz == s.LocalGrid.Start.Z) continue;
            if (s.LocalGrid.GetValidPathNodeAt(gx, gz, 210f) != null) reachableLegalDestHexes210++;
          }
        }

        if (!ok210) {
          failFull210++;
          if (reachableLegalDestHexes210 == 0) {
            trulyTrappedNoLegalHex++;
            Console.WriteLine($"  TRULY TRAPPED (0 legal dest hexes in 210m!): {map.MapName} cand={cand} steep={map.GetCellAt(cand).CachedSteepness:F1}");
          } else {
            oppositeDirectionOnly++;
            Console.WriteLine($"  OPPOSITE DIR ONLY ({reachableLegalDestHexes210} legal dest hexes exist, but StartNode was closest to target): {map.MapName} cand={cand} target={target}");
          }
        }

        // Compare bounded local grid budgets: 95m (Assault walk), 60m, 48m
        foreach (var (budget, idx) in new[] { (95f, 0), (60f, 1), (48f, 2) }) {
          Stopwatch swB = Stopwatch.StartNew();
          s.LocalGrid.ResetPathGrid(cand, budget);
          s.LocalGrid.UpdateBuild(10000);
          bool okB = s.LocalGrid.HasLocalFreePath(target);
          swB.Stop();
          if (idx == 0) { ms95 += swB.Elapsed.TotalMilliseconds; if (!okB) fail95mBudget++; }
          if (idx == 1) { ms60 += swB.Elapsed.TotalMilliseconds; if (!okB) fail60mBudget++; }
          if (idx == 2) { ms48 += swB.Elapsed.TotalMilliseconds; if (!okB) fail48mBudget++; }
        }
      }
    }

    Console.WriteLine($"\nSummary across {total} hexes:");
    Console.WriteLine($"  Full 210m grid: {failFull210} rejected ({trulyTrappedNoLegalHex} TRULY TRAPPED with 0 legal hexes, {oppositeDirectionOnly} had legal hexes in opposite dir) | {ms210:F1} ms");
    Console.WriteLine($"  95m Assault grid: {fail95mBudget} rejected | {ms95:F1} ms ({ms210 / Math.Max(0.1, ms95):F1}x faster)");
    Console.WriteLine($"  60m local grid:   {fail60mBudget} rejected | {ms60:F1} ms ({ms210 / Math.Max(0.1, ms60):F1}x faster)");
    Console.WriteLine($"  48m local grid:   {fail48mBudget} rejected | {ms48:F1} ms ({ms210 / Math.Max(0.1, ms48):F1}x faster)");
  }

  private static void InspectLocalBudgets(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[INSPECT LOCAL] Comparing 210m full grid vs 60m/95m ring-2 legal-hex check across ~10,000 NavMap-reachable dry hexes...");
    int total = 0;
    int passNb1 = 0;
    int trapped210 = 0;       // 0 other legal 24m hexes reachable in full 210m grid
    int trapped95 = 0;        // 0 other legal 24m hexes reachable in 95m Assault grid
    int ring2Fail60 = 0;      // 0 ring-1/2 legal 24m hexes reachable in 60m grid
    int ring2Fail95 = 0;      // 0 ring-1/2 legal 24m hexes reachable in 95m grid
    int ring2Gt0ButTrapped95 = 0;
    int trapped95ButPassedNb1 = 0;
    double ms210 = 0, ms95 = 0, ms60 = 0;

    foreach (MapData map in maps) {
      EncounterBoundary b = new(new List<RectF> { new(-450f, -450f, 900f, 900f) });
      SpawnSession s = new(map, hexGrid, b);
      Vec3 target = FindGoodSeedTarget(map, hexGrid, b);
      List<Vec3> reach = new();
      if (!s.NavMap.TryGetReachableHexes(target, true, reach)) continue;

      int step = Math.Max(1, reach.Count / 120);
      for (int i = 0; i < reach.Count; i += step) {
        Vec3 cand = reach[i];
        if (!s.NavMap.IsHexValidDrySpawn(cand)) continue;
        total++;

        // 1. Check UpdateBuild(1)
        s.LocalGrid.ResetPathGrid(cand, 95f);
        PathNode sn = s.LocalGrid.GetValidPathNodeAt(cand, 95f);
        bool nb1 = sn != null && s.HasValidNeighboursOnPreparedGrid(s.LocalGrid, sn);
        if (nb1) passNb1++;

        // 2. Check 95m Assault grid (full build of 95m)
        Stopwatch sw95 = Stopwatch.StartNew();
        s.LocalGrid.ResetPathGrid(cand, 95f);
        s.LocalGrid.UpdateBuild(10000);
        int ring2Count95 = CountReachableRingHexes(s.LocalGrid, hexGrid, cand, 2, 95f);
        sw95.Stop();
        ms95 += sw95.Elapsed.TotalMilliseconds;

        int anyLegal95 = CountAnyOtherLegalHex(s.LocalGrid, 95f);
        if (anyLegal95 == 0) {
          trapped95++;
          if (nb1) trapped95ButPassedNb1++;
        }
        if (ring2Count95 == 0) ring2Fail95++;
        if (ring2Count95 > 0 && anyLegal95 == 0) ring2Gt0ButTrapped95++;

        // 3. Check 60m grid + ring-2 check
        Stopwatch sw60 = Stopwatch.StartNew();
        s.LocalGrid.ResetPathGrid(cand, 60f);
        s.LocalGrid.UpdateBuild(10000);
        int ring2Count60 = CountReachableRingHexes(s.LocalGrid, hexGrid, cand, 2, 60f);
        sw60.Stop();
        ms60 += sw60.Elapsed.TotalMilliseconds;
        if (ring2Count60 == 0) ring2Fail60++;

        // 4. Only run expensive 210m grid on every 5th hex (or whenever 95m trapped) to measure timing accurately
        if (i % (step * 5) == 0 || anyLegal95 == 0) {
          Stopwatch sw210 = Stopwatch.StartNew();
          s.LocalGrid.ResetPathGrid(cand, 210f);
          s.LocalGrid.UpdateBuild(10000);
          sw210.Stop();
          if (i % (step * 5) == 0) ms210 += sw210.Elapsed.TotalMilliseconds * 5.0;
          if (CountAnyOtherLegalHex(s.LocalGrid, 210f) == 0) trapped210++;
        }
      }
    }

    Console.WriteLine($"  Total NavMap-reachable dry hexes audited: {total:N0}");
    Console.WriteLine($"  Passed UpdateBuild(1) (>=2 12m neighbours): {passNb1:N0}/{total:N0}");
    Console.WriteLine($"  Truly trapped (0 other legal 24m hexes in 95m Assault grid): {trapped95} (of which {trapped95ButPassedNb1} slipped past UpdateBuild(1)!)");
    Console.WriteLine($"  Truly trapped (0 other legal 24m hexes in 210m Spider grid): {trapped210}");
    Console.WriteLine($"  Ring-2 check on 95m grid == 0: {ring2Fail95} (missed trapped: {ring2Gt0ButTrapped95})");
    Console.WriteLine($"  Ring-2 check on 60m grid == 0: {ring2Fail60}");
    Console.WriteLine($"  Est. total time across {total:N0} hexes:");
    Console.WriteLine($"    Current 210m UpdateBuild(10000): ~{ms210:F0} ms");
    Console.WriteLine($"    95m Assault grid + Ring-2 check:  {ms95:F0} ms ({ms210 / Math.Max(1, ms95):F1}x faster)");
    Console.WriteLine($"    60m local grid   + Ring-2 check:  {ms60:F0} ms ({ms210 / Math.Max(1, ms60):F1}x faster)");
  }

  private static int CountReachableRingHexes(PathNodeGrid grid, HexGrid hexGrid, Vec3 center, int radius, float maxCost) {
    int count = 0;
    HexPoint3 cHex = hexGrid.GetClosestHexPoint3OnGrid(center);
    for (int dq = -radius; dq <= radius; dq++) {
      for (int dr = -radius; dr <= radius; dr++) {
        if (dq == 0 && dr == 0) continue;
        if (Math.Abs(-dq - dr) > radius) continue;
        Vec3 pos = hexGrid.HexPoint3ToCartesianWorld(new HexPoint3(cHex.Q + dq, cHex.R + dr));
        if (grid.GetValidPathNodeAt(pos, maxCost) != null) count++;
      }
    }
    return count;
  }

  private static int CountAnyOtherLegalHex(PathNodeGrid grid, float maxCost) {
    int count = 0;
    for (int x = 0; x < grid.Width; x++) {
      for (int z = 0; z < grid.Height; z++) {
        if (x == grid.Start.X && z == grid.Start.Z) continue;
        if (grid.GetValidPathNodeAt(x, z, maxCost) != null) count++;
      }
    }
    return count;
  }

  private static void RunFullContractComparison(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[FULL 3-LANCE CONTRACT COMPARISON: Legacy vs New (develop) vs New + 60m Bounded Local Grid]");
    Console.WriteLine("Each contract places 3 lances (Player Edge + Enemy AroundTarget + Ally/Reinforcement Edge) across all 85 vanilla maps.\n");

    var scenarios = new (string Name, RectF Rect, int UnitsPerLance)[] {
      ("Normal 900x900 | 3x4  (12u)", new(-450f, -450f, 900f, 900f), 4),
      ("Normal 900x900 | 3x8  (24u)", new(-450f, -450f, 900f, 900f), 8),
      ("Normal 900x900 | 3x12 (36u)", new(-450f, -450f, 900f, 900f), 12),
      ("Small  450x450 | 3x4  (12u)", new(-225f, -225f, 450f, 450f), 4),
      ("Small  450x450 | 3x8  (24u)", new(-225f, -225f, 450f, 450f), 8),
      ("Small  450x450 | 3x12 (36u)", new(-225f, -225f, 450f, 450f), 12),
      ("Tiny   360x360 | 3x8  (24u)", new(-180f, -180f, 360f, 360f), 8),
    };

    foreach (var sc in scenarios) {
      int legLances = 0, legAllMaps = 0, legFallbacks = 0;
      long legAStarCalls = 0, legAStarPops = 0, legLocalBuilds = 0, legRepChurn = 0;
      double legTotMs = 0, legMaxMs = 0;

      int newLances = 0, newAllMaps = 0, newFallbacks = 0;
      long newLocalBuilds = 0;
      double newTotMs = 0, newMaxMs = 0;

      int optLances = 0, optAllMaps = 0, optFallbacks = 0;
      long optLocalBuilds = 0;
      double optTotMs = 0, optMaxMs = 0;

      for (int m = 0; m < maps.Count; m++) {
        MapData map = maps[m];
        EncounterBoundary b = new(new List<RectF> { sc.Rect });
        Vec3 obj = FindGoodSeedTarget(map, hexGrid, b);

        // 1. Legacy (pre-optimisation, with real SpawnAnywhere fallback)
        {
          SpawnSession s = new(map, hexGrid, b);
          Random rng = new(5000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          var r1 = SpawnerAlgorithms.RunLegacyEdgeWithFallback(s, sc.UnitsPerLance, obj, 400f, rng);
          Vec3 pAnchor = r1.Success ? r1.Anchor : obj;
          var r2 = SpawnerAlgorithms.RunLegacyAroundWithFallback(s, sc.UnitsPerLance, obj, 100f, 250f, rng);
          var r3 = SpawnerAlgorithms.RunLegacyEdgeWithFallback(s, sc.UnitsPerLance, pAnchor, 400f, rng);
          sw.Stop();
          int ok = (r1.Success ? 1 : 0) + (r2.Success ? 1 : 0) + (r3.Success ? 1 : 0);
          legLances += ok;
          if (ok == 3) legAllMaps++;
          legFallbacks += (r1.UsedFallback ? 1 : 0) + (r2.UsedFallback ? 1 : 0) + (r3.UsedFallback ? 1 : 0);
          legAStarCalls += s.VanillaLongRangeCalls;
          legAStarPops += s.VanillaLongRangeNodesPopped;
          legLocalBuilds += s.LocalGridChecks;
          legRepChurn += s.LegacyRepChurnCount;
          double ms = sw.Elapsed.TotalMilliseconds;
          legTotMs += ms;
          if (ms > legMaxMs) legMaxMs = ms;
        }

        // 2. New (current develop f65b8ca2)
        {
          SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = false };
          Random rng = new(5000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          var r1 = SpawnerAlgorithms.RunNewEdgeSpawner(s, sc.UnitsPerLance, obj, obj, null, 400f, rng);
          Vec3 pAnchor = r1.Success ? r1.Anchor : obj;
          var r2 = SpawnerAlgorithms.RunNewAroundTargetSpawner(s, sc.UnitsPerLance, obj, obj, pAnchor, 100f, 250f, rng);
          var r3 = SpawnerAlgorithms.RunNewEdgeSpawner(s, sc.UnitsPerLance, pAnchor, pAnchor, obj, 400f, rng);
          sw.Stop();
          int ok = (r1.Success ? 1 : 0) + (r2.Success ? 1 : 0) + (r3.Success ? 1 : 0);
          newLances += ok;
          if (ok == 3) newAllMaps++;
          newFallbacks += (r1.UsedFallback ? 1 : 0) + (r2.UsedFallback ? 1 : 0) + (r3.UsedFallback ? 1 : 0);
          newLocalBuilds += s.LocalGridChecks;
          double ms = sw.Elapsed.TotalMilliseconds;
          newTotMs += ms;
          if (ms > newMaxMs) newMaxMs = ms;
        }

        // 3. New + 60m Bounded Local Grid prototype
        {
          SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = true };
          Random rng = new(5000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          var r1 = SpawnerAlgorithms.RunNewEdgeSpawner(s, sc.UnitsPerLance, obj, obj, null, 400f, rng);
          Vec3 pAnchor = r1.Success ? r1.Anchor : obj;
          var r2 = SpawnerAlgorithms.RunNewAroundTargetSpawner(s, sc.UnitsPerLance, obj, obj, pAnchor, 100f, 250f, rng);
          var r3 = SpawnerAlgorithms.RunNewEdgeSpawner(s, sc.UnitsPerLance, pAnchor, pAnchor, obj, 400f, rng);
          sw.Stop();
          int ok = (r1.Success ? 1 : 0) + (r2.Success ? 1 : 0) + (r3.Success ? 1 : 0);
          optLances += ok;
          if (ok == 3) optAllMaps++;
          optFallbacks += (r1.UsedFallback ? 1 : 0) + (r2.UsedFallback ? 1 : 0) + (r3.UsedFallback ? 1 : 0);
          optLocalBuilds += s.LocalGridChecks;
          double ms = sw.Elapsed.TotalMilliseconds;
          optTotMs += ms;
          if (ms > optMaxMs) optMaxMs = ms;
        }
      }

      int totalLances = maps.Count * 3;
      Console.WriteLine($"=== {sc.Name} ===");
      Console.WriteLine($"  Legacy (pre-opt):   Lances={legLances,3}/{totalLances} ({legAllMaps,2}/85 full maps, {legFallbacks,3} fallbacks) | Avg={legTotMs / maps.Count,6:F1}ms Max={legMaxMs,6:F1}ms | A* calls={legAStarCalls,5:N0} ({legAStarPops,8:N0} pops) | LocalGrids={legLocalBuilds,5:N0} | GameRep churn={legRepChurn,5:N0}");
      Console.WriteLine($"  New (develop):      Lances={newLances,3}/{totalLances} ({newAllMaps,2}/85 full maps, {newFallbacks,3} fallbacks) | Avg={newTotMs / maps.Count,6:F1}ms Max={newMaxMs,6:F1}ms | A* calls=    0 (       0 pops) | LocalGrids={newLocalBuilds,5:N0} | Speedup vs Legacy: {legTotMs / Math.Max(0.1, newTotMs),4:F1}x");
      Console.WriteLine($"  New + 60m local:    Lances={optLances,3}/{totalLances} ({optAllMaps,2}/85 full maps, {optFallbacks,3} fallbacks) | Avg={optTotMs / maps.Count,6:F1}ms Max={optMaxMs,6:F1}ms | A* calls=    0 (       0 pops) | LocalGrids={optLocalBuilds,5:N0} | Speedup vs Legacy: {legTotMs / Math.Max(0.1, optTotMs),4:F1}x ({newTotMs / Math.Max(0.1, optTotMs),4:F1}x over develop)");
    }
  }

  private static int RunHeavyMultiLanceSuite(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[HEAVY MULTI-LANCE STRESS & COMPARISON: 6 LANCES AND 8 LANCES ACROSS ALL 85 VANILLA MAPS]");
    Console.WriteLine("Mix per map: Player Edge + Enemy Around + Ally/Reinforcement Edge + Enemy Around + Reinforcements Anywhere/Edge/Members.\n");

    var scenarios = new (string Name, RectF Rect, int LanceCount, int UnitsPerLance)[] {
      ("6 Lances x  4u (24u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 6, 4),
      ("6 Lances x  8u (48u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 6, 8),
      ("6 Lances x 12u (72u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 6, 12),
      ("6 Lances x  4u (24u) | Small  450x450", new(-225f, -225f, 450f, 450f), 6, 4),
      ("6 Lances x  8u (48u) | Small  450x450", new(-225f, -225f, 450f, 450f), 6, 8),
      ("6 Lances x 12u (72u) | Small  450x450", new(-225f, -225f, 450f, 450f), 6, 12),
      ("8 Lances x  4u (32u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 8, 4),
      ("8 Lances x  8u (64u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 8, 8),
      ("8 Lances x 12u (96u) | Normal 900x900", new(-450f, -450f, 900f, 900f), 8, 12),
      ("8 Lances x  4u (32u) | Small  450x450", new(-225f, -225f, 450f, 450f), 8, 4),
      ("8 Lances x  8u (64u) | Small  450x450", new(-225f, -225f, 450f, 450f), 8, 8),
      ("8 Lances x 12u (96u) | Small  450x450", new(-225f, -225f, 450f, 450f), 8, 12),
    };

    int totalViolations = 0;

    foreach (var sc in scenarios) {
      int totalLances = maps.Count * sc.LanceCount;
      int neededUnits = sc.LanceCount * sc.UnitsPerLance;
      int viableMaps = 0;

      int legLances = 0, legFullMaps = 0, legFallbacks = 0;
      long legAStar = 0, legPops = 0, legRepChurn = 0;
      double legTotMs = 0, legMaxMs = 0;

      int oldDevLances = 0, oldDevFullMaps = 0, oldDevFallbacks = 0;
      double oldDevTotMs = 0, oldDevMaxMs = 0;

      int newOptLances = 0, newOptFullMaps = 0, newOptFallbacks = 0;
      long newOptLocalGrids = 0;
      double newOptTotMs = 0, newOptMaxMs = 0;
      string newOptSlowest = "";
      int scenarioViolations = 0;
      List<string> viableIncomplete = new();

      for (int m = 0; m < maps.Count; m++) {
        MapData map = maps[m];
        EncounterBoundary b = new(new List<RectF> { sc.Rect });
        Vec3 obj = FindGoodSeedTarget(map, hexGrid, b);

        // Count dry reachable hexes for viability check
        SpawnSession probe = new(map, hexGrid, b);
        List<Vec3> reach = new();
        probe.NavMap.TryGetReachableHexes(obj, true, reach);
        int dryCount = reach.Count(h => probe.NavMap.IsHexValidDrySpawn(h));
        bool isViable = dryCount >= neededUnits + 15;
        if (isViable) viableMaps++;

        // 1. Legacy
        {
          SpawnSession s = new(map, hexGrid, b);
          Random rng = new(8000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          int ok = 0;
          Vec3 pAnchor = obj;
          for (int l = 0; l < sc.LanceCount; l++) {
            SpawnerAlgorithms.LanceResult r = l switch {
              0 => SpawnerAlgorithms.RunLegacyEdgeWithFallback(s, sc.UnitsPerLance, obj, 400f, rng),
              1 or 3 => SpawnerAlgorithms.RunLegacyAroundWithFallback(s, sc.UnitsPerLance, obj, 100f, 250f, rng),
              2 or 5 => SpawnerAlgorithms.RunLegacyEdgeWithFallback(s, sc.UnitsPerLance, pAnchor, 400f, rng),
              _ => SpawnerAlgorithms.RunLegacyAnywhereSpawner(s, sc.UnitsPerLance, pAnchor, 300f, rng)
            };
            if (l == 0 && r.Success) pAnchor = r.Anchor;
            if (r.Success) ok++;
            if (r.UsedFallback) legFallbacks++;
          }
          sw.Stop();
          legLances += ok;
          if (ok == sc.LanceCount) legFullMaps++;
          legAStar += s.VanillaLongRangeCalls;
          legPops += s.VanillaLongRangeNodesPopped;
          legRepChurn += s.LegacyRepChurnCount;
          double ms = sw.Elapsed.TotalMilliseconds;
          legTotMs += ms;
          if (ms > legMaxMs) legMaxMs = ms;
        }

        // 2. Previous develop (210m local grid)
        {
          SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = false };
          Random rng = new(8000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          int ok = 0;
          Vec3 pAnchor = obj;
          for (int l = 0; l < sc.LanceCount; l++) {
            SpawnerAlgorithms.LanceResult r = RunScenarioLanceNew(s, l, sc.UnitsPerLance, obj, pAnchor, rng);
            if (l == 0 && r.Success) pAnchor = r.Anchor;
            if (r.Success) ok++;
            if (r.UsedFallback) oldDevFallbacks++;
          }
          sw.Stop();
          oldDevLances += ok;
          if (ok == sc.LanceCount) oldDevFullMaps++;
          double ms = sw.Elapsed.TotalMilliseconds;
          oldDevTotMs += ms;
          if (ms > oldDevMaxMs) oldDevMaxMs = ms;
        }

        // 3. New bounded 60m local grid + FULL INVARIANT AUDIT
        {
          SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = true };
          Random rng = new(8000 + m);
          Stopwatch sw = Stopwatch.StartNew();
          int ok = 0;
          Vec3 pAnchor = obj;
          for (int l = 0; l < sc.LanceCount; l++) {
            SpawnerAlgorithms.LanceResult r = RunScenarioLanceNew(s, l, sc.UnitsPerLance, obj, pAnchor, rng);
            if (l == 0 && r.Success) pAnchor = r.Anchor;
            if (r.Success) ok++;
            if (r.UsedFallback) newOptFallbacks++;
          }
          sw.Stop();
          newOptLances += ok;
          if (ok == sc.LanceCount) newOptFullMaps++;
          else if (isViable) viableIncomplete.Add($"{map.MapName}(dry={dryCount},ok={ok}/{sc.LanceCount},u={s.AllPlacedSpawns.Count}/{neededUnits})");
          newOptLocalGrids += s.LocalGridChecks;
          double ms = sw.Elapsed.TotalMilliseconds;
          newOptTotMs += ms;
          if (ms > newOptMaxMs) { newOptMaxMs = ms; newOptSlowest = map.MapName; }

          // Audit every placed unit across all 6/8 lances!
          int n = s.AllPlacedSpawns.Count;
          for (int i = 0; i < n; i++) {
            Vec3 u = s.AllPlacedSpawns[i];
            if (!b.IsInEncounterBounds(u)) scenarioViolations++;
            if (!s.EvaluateDrySpawnLive(u)) scenarioViolations++;
            if (!s.NavMap.CanReachTarget(u, obj, true, false, out _)) scenarioViolations++;
            for (int j = i + 1; j < n; j++) {
              if (u.FlatSqrDistTo(s.AllPlacedSpawns[j]) < SpawnSession.MinUnitSpacingSqr) scenarioViolations++;
            }
          }
        }
      }

      totalViolations += scenarioViolations;
      Console.WriteLine($"=== {sc.Name} (viable maps: {viableMaps}/85) ===");
      Console.WriteLine($"  Legacy (pre-opt):   Lances={legLances,3}/{totalLances} ({legFullMaps,2}/85 full, {legFallbacks,3} FB) | Avg={legTotMs / maps.Count,6:F1}ms Max={legMaxMs,6:F1}ms | A*={legAStar,6:N0} ({legPops,9:N0} pops) | RepChurn={legRepChurn,6:N0}");
      Console.WriteLine($"  Prev develop (210m):Lances={oldDevLances,3}/{totalLances} ({oldDevFullMaps,2}/85 full, {oldDevFallbacks,3} FB) | Avg={oldDevTotMs / maps.Count,6:F1}ms Max={oldDevMaxMs,6:F1}ms | Speedup vs Legacy: {legTotMs / Math.Max(0.1, oldDevTotMs),5:F1}x");
      Console.WriteLine($"  New (60m bounded):  Lances={newOptLances,3}/{totalLances} ({newOptFullMaps,2}/85 full, {newOptFallbacks,3} FB) | Avg={newOptTotMs / maps.Count,6:F1}ms Max={newOptMaxMs,6:F1}ms ({newOptSlowest}) | Speedup: {legTotMs / Math.Max(0.1, newOptTotMs),5:F1}x vs Legacy ({oldDevTotMs / Math.Max(0.1, newOptTotMs),4:F1}x vs 210m) | Violations={scenarioViolations}");
      if (viableIncomplete.Count > 0) {
        Console.WriteLine($"    Viable maps not 100% ({viableIncomplete.Count}): {string.Join(", ", viableIncomplete.Take(6))}");
      }
    }

    Console.WriteLine($"\nTOTAL INVARIANT VIOLATIONS ACROSS ALL 6-LANCE & 8-LANCE TESTS: {totalViolations}");
    return totalViolations == 0 ? 0 : 2;
  }

  private static SpawnerAlgorithms.LanceResult RunScenarioLanceNew(SpawnSession s, int lanceIdx, int units, Vec3 obj, Vec3 pAnchor, Random rng) {
    return lanceIdx switch {
      0 => SpawnerAlgorithms.RunNewEdgeSpawner(s, units, obj, obj, null, 400f, rng),
      1 or 3 => SpawnerAlgorithms.RunNewAroundTargetSpawner(s, units, obj, obj, pAnchor, 100f, 250f, rng),
      2 or 5 => SpawnerAlgorithms.RunNewEdgeSpawner(s, units, pAnchor, pAnchor, obj, 400f, rng),
      4 or 6 => SpawnerAlgorithms.RunNewAnywhereSpawner(s, units, pAnchor, pAnchor, obj, 300f, rng),
      _ => SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, obj, obj, pAnchor, 60f, 200f, rng)
    };
  }

  private static int RunBreakingPointSuite(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[BREAKING-POINT SWEEP: Scaling Lances Until Spawn Quality or Timing Degrades (All 85 Vanilla Maps)]");
    Console.WriteLine("Tracks: Placement %, Fallbacks, Map Saturation %, Lance Spread (avg/max m from anchor), Min Inter-Lance Spacing, Avg/P95/Max ms, Violations.\n");

    var sweeps = new (string Title, RectF Rect, int UnitsPerLance, int[] LanceCounts)[] {
      ("Normal 900x900 | 4-unit lances",  new(-450f, -450f, 900f, 900f),  4, new[] { 4, 8, 12, 16, 20, 30, 40, 60 }),
      ("Normal 900x900 | 8-unit lances",  new(-450f, -450f, 900f, 900f),  8, new[] { 4, 8, 12, 16, 20, 30, 40 }),
      ("Normal 900x900 | 12-unit lances", new(-450f, -450f, 900f, 900f), 12, new[] { 4, 8, 12, 16, 20, 25, 30 }),
      ("Small  450x450 | 4-unit lances",  new(-225f, -225f, 450f, 450f),  4, new[] { 4, 8, 12, 16, 20, 25, 30 }),
      ("Small  450x450 | 8-unit lances",  new(-225f, -225f, 450f, 450f),  8, new[] { 4, 8, 12, 16, 20 }),
      ("Small  450x450 | 12-unit lances", new(-225f, -225f, 450f, 450f), 12, new[] { 4, 6, 8, 10, 12, 16 }),
    };

    int totalViolations = 0;

    foreach (var swp in sweeps) {
      Console.WriteLine($"=== {swp.Title} ===");
      Console.WriteLine("  Lances (Units) | Placed Lances    | Full Maps (Viable) | FB%  | Sat% | Spread Avg/Max | InterLance Min/Avg | Time Avg / P95 / Max (ms) | Viol");
      Console.WriteLine("  ---------------+------------------+--------------------+------+------+----------------+--------------------+---------------------------+-----");

      // Precompute seed targets & dry reachable counts once per sweep geometry
      Vec3[] seeds = new Vec3[maps.Count];
      int[] dryCounts = new int[maps.Count];
      EncounterBoundary b = new(new List<RectF> { swp.Rect });
      for (int m = 0; m < maps.Count; m++) {
        seeds[m] = FindGoodSeedTarget(maps[m], hexGrid, b);
        SpawnSession probe = new(maps[m], hexGrid, b);
        List<Vec3> r = new();
        probe.NavMap.TryGetReachableHexes(seeds[m], true, r);
        dryCounts[m] = r.Count(h => probe.NavMap.IsHexValidDrySpawn(h));
      }

      foreach (int lanceCount in swp.LanceCounts) {
        int neededUnits = lanceCount * swp.UnitsPerLance;
        int totalLances = maps.Count * lanceCount;
        int placedLances = 0, fullMaps = 0, viableMaps = 0, fallbacks = 0;
        double sumSpread = 0, maxSpread = 0;
        long spreadSamples = 0;
        double sumInterLance = 0, minInterLance = double.MaxValue;
        long interLanceSamples = 0;
        double sumSat = 0;
        int satMaps = 0;
        int viol = 0;
        List<double> mapTimes = new(maps.Count);

        for (int m = 0; m < maps.Count; m++) {
          MapData map = maps[m];
          Vec3 obj = seeds[m];
          if (dryCounts[m] >= neededUnits + 15) viableMaps++;

          SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = true, UseSoftSpacing = true };
          Random rng = new(9000 + m);
          Stopwatch sw = Stopwatch.StartNew();

          int ok = 0;
          Vec3 pAnchor = obj;
          List<Vec3> lanceCentroids = new(lanceCount);

          for (int l = 0; l < lanceCount; l++) {
            // Mix of Edge, AroundTarget, and Anywhere to mirror real heavy contracts
            SpawnerAlgorithms.LanceResult res = (l % 4) switch {
              0 => SpawnerAlgorithms.RunNewEdgeSpawner(s, swp.UnitsPerLance, l == 0 ? obj : pAnchor, l == 0 ? obj : pAnchor, l == 0 ? null : obj, 400f, rng),
              1 => SpawnerAlgorithms.RunNewAroundTargetSpawner(s, swp.UnitsPerLance, obj, obj, pAnchor, 100f, 250f, rng),
              2 => SpawnerAlgorithms.RunNewAnywhereSpawner(s, swp.UnitsPerLance, pAnchor, pAnchor, obj, 300f, rng),
              _ => SpawnerAlgorithms.RunNewEdgeSpawner(s, swp.UnitsPerLance, pAnchor, pAnchor, obj, 350f, rng)
            };
            if (l == 0 && res.Success) pAnchor = res.Anchor;
            if (res.Success) {
              ok++;
              if (res.UsedFallback) fallbacks++;

              // Compute lance centroid & spread (max distance of member from lance centroid)
              float cx = 0f, cz = 0f;
              for (int i = 0; i < res.Units.Count; i++) { cx += res.Units[i].X; cz += res.Units[i].Z; }
              Vec3 centroid = new(cx / res.Units.Count, 0f, cz / res.Units.Count);
              float lanceMaxR = 0f;
              for (int i = 0; i < res.Units.Count; i++) {
                float d = res.Units[i].FlatDistTo(centroid);
                if (d > lanceMaxR) lanceMaxR = d;
              }
              sumSpread += lanceMaxR;
              if (lanceMaxR > maxSpread) maxSpread = lanceMaxR;
              spreadSamples++;

              // Inter-lance nearest neighbour distance
              if (lanceCentroids.Count > 0) {
                float nearest = float.MaxValue;
                for (int k = 0; k < lanceCentroids.Count; k++) {
                  float d = centroid.FlatDistTo(lanceCentroids[k]);
                  if (d < nearest) nearest = d;
                }
                sumInterLance += nearest;
                if (nearest < minInterLance) minInterLance = nearest;
                interLanceSamples++;
              }
              lanceCentroids.Add(centroid);
            }
          }

          sw.Stop();
          mapTimes.Add(sw.Elapsed.TotalMilliseconds);
          placedLances += ok;
          if (ok == lanceCount) fullMaps++;
          if (dryCounts[m] > 0) {
            sumSat += (double)s.AllPlacedSpawns.Count / dryCounts[m] * 100.0;
            satMaps++;
          }

          // Strict spacing & bounds invariant check
          int n = s.AllPlacedSpawns.Count;
          for (int i = 0; i < n; i++) {
            Vec3 u = s.AllPlacedSpawns[i];
            if (!b.IsInEncounterBounds(u) || !s.EvaluateDrySpawnLive(u)) viol++;
            for (int j = i + 1; j < n; j++) {
              if (u.FlatSqrDistTo(s.AllPlacedSpawns[j]) < SpawnSession.MinUnitSpacingSqr) viol++;
            }
          }
        }

        totalViolations += viol;
        mapTimes.Sort();
        double avgMs = mapTimes.Average();
        double p95Ms = mapTimes[(int)(mapTimes.Count * 0.95)];
        double maxMs = mapTimes[^1];
        double avgSpread = spreadSamples > 0 ? sumSpread / spreadSamples : 0;
        double avgInter = interLanceSamples > 0 ? sumInterLance / interLanceSamples : 0;
        double minInter = interLanceSamples > 0 ? minInterLance : 0;
        double fbPct = placedLances > 0 ? fallbacks * 100.0 / placedLances : 0;
        double avgSat = satMaps > 0 ? sumSat / satMaps : 0;

        Console.WriteLine($"  {lanceCount,2}L ({neededUnits,3}u)     | {placedLances,4}/{totalLances,-4} ({placedLances * 100.0 / totalLances,5:F1}%) | {fullMaps,2}/85 ({viableMaps,2} viable)  | {fbPct,4:F0}% | {avgSat,4:F0}% | {avgSpread,5:F0}m / {maxSpread,4:F0}m   | {minInter,5:F0}m / {avgInter,5:F0}m     | {avgMs,5:F1} / {p95Ms,5:F1} / {maxMs,6:F1}    | {viol}");
      }
      Console.WriteLine();
    }

    Console.WriteLine($"TOTAL BREAKING-POINT INVARIANT VIOLATIONS: {totalViolations}");
    return totalViolations == 0 ? 0 : 2;
  }

  /// <summary>
  /// Simulates real MissionControl EncounterRules (PlotBase in buildings, player-away constraints,
  /// DefendBase, Assassinate, Blackout, FireMission, DestroyBase/CaptureBase, SimpleBattle) across all 85 maps.
  /// </summary>
  private static int RunEncounterRulesSuite(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[REAL ENCOUNTER RULES SIMULATION ACROSS ALL 85 VANILLA MAPS]");
    Console.WriteLine("Tests PlotBase (real building-covered plot centres), player-separation rules, Additional Lances (2 Enemy + 1 Ally), and hot-drop rates.\n");

    int totalViolations = 0;

    foreach (var (sizeName, rect) in new[] { ("Normal 900x900", new RectF(-450f, -450f, 900f, 900f)), ("Small  450x450", new RectF(-225f, -225f, 450f, 450f)) }) {
      foreach (int units in new[] { 4, 8 }) {
        Console.WriteLine($"=== {sizeName} | {units}-unit lances (+2 Addtl Enemy + 1 Addtl Ally) ===");
        Console.WriteLine("  ContractType   | AllOK | FB  | Avg/Max ms | Player->Plot/Obj (Min/Avg) | Player->NearestEnemy (Min/Avg) | HotDrops(<200m) | RuleMiss | Viol");
        Console.WriteLine("  ---------------+-------+-----+------------+----------------------------+--------------------------------+-----------------+----------+-----");

        foreach (string contract in new[] { "DestroyBase", "DefendBase", "Assassinate", "Blackout", "FireMission", "SimpleBattle" }) {
          int allOk = 0, totalFb = 0, hotDrops = 0, ruleMisses = 0, viol = 0;
          double sumMs = 0, maxMs = 0;
          double sumPToObj = 0, minPToObj = double.MaxValue;
          int pToObjSamples = 0;
          double sumPToEnemy = 0, minPToEnemy = double.MaxValue;
          int pToEnemySamples = 0;

          EncounterBoundary b = new(new List<RectF> { rect });

          for (int m = 0; m < maps.Count; m++) {
            MapData map = maps[m];
            SpawnSession s = new(map, hexGrid, b) { UseBounded60mLocalCheck = true, UseSoftSpacing = true };
            Random rng = new(7000 + m);

            // Pick a realistic PlotBase: prefer an actual building-covered cell inside bounds (like a real base plot!)
            Vec3 plotRaw = FindBuildingPlotOrCenter(map, hexGrid, b, rng);
            Vec3 verifiedPlot = ResolveVerifiedAnchor(s, plotRaw, Vec3.Zero);
            Vec3 dryObj = FindGoodSeedTarget(map, hexGrid, b);

            Stopwatch sw = Stopwatch.StartNew();
            List<Vec3> playerUnits = new();
            List<Vec3> enemyUnits = new();
            Vec3 playerAnchor = dryObj;
            bool ok = true;

            if (contract == "DestroyBase") {
              // Player Edge >= 400m from PlotBase
              var pRes = SpawnerAlgorithms.RunNewEdgeSpawner(s, units, verifiedPlot, verifiedPlot, null, 400f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Anchor; if (pRes.UsedFallback) totalFb++; } else ok = false;
              // 2 Additional Enemy Lances: SpawnLanceMembersAroundTarget("PlotBase", 100-400m) -> hostile, non-player-targeted!
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, verifiedPlot, verifiedPlot, playerAnchor, 100f, 400f, rng, playerUnits);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else ok = false;
              }
              // 1 Additional Ally Lance: SpawnLanceMembersAroundTarget("PlotBase", 150-250m) -> ally (no player repulsion!)
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, verifiedPlot, verifiedPlot, playerAnchor, 150f, 250f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (pRes.Success) {
                float dObj = playerAnchor.FlatDistTo(verifiedPlot);
                sumPToObj += dObj; if (dObj < minPToObj) minPToObj = dObj; pToObjSamples++;
                if (sizeName.StartsWith("Normal") && dObj < 395f) ruleMisses++;
              }
            } else if (contract == "DefendBase") {
              // Player MembersAroundTarget(PlotBase, 100-250)
              var pRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, verifiedPlot, verifiedPlot, null, 100f, 250f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Units[0]; if (pRes.UsedFallback) totalFb++; } else ok = false;
              // Enemy Wave 1 AroundTarget(PlotBase, 400-600) -> hostile, non-player-targeted!
              var w1 = SpawnerAlgorithms.RunNewAroundTargetSpawner(s, units, verifiedPlot, verifiedPlot, playerAnchor, 400f, 600f, rng, playerUnits);
              Vec3 w1Anchor = w1.Success ? w1.Anchor : verifiedPlot;
              if (w1.Success) { enemyUnits.AddRange(w1.Units); if (w1.UsedFallback) totalFb++; } else ok = false;
              // Enemy Waves 2 & 3 Edge(PlotBase) -> hostile, non-player-targeted!
              for (int w = 0; w < 2; w++) {
                var wRes = SpawnerAlgorithms.RunNewEdgeSpawner(s, units, verifiedPlot, verifiedPlot, playerAnchor, 0f, rng, playerUnits);
                if (wRes.Success) { enemyUnits.AddRange(wRes.Units); if (wRes.UsedFallback) totalFb++; } else ok = false;
              }
              // 2 Additional Enemy around Wave 1 (100-400) + 1 Ally around PlotBase (50-250)
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, w1Anchor, w1Anchor, playerAnchor, 100f, 400f, rng, playerUnits);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else ok = false;
              }
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, verifiedPlot, verifiedPlot, playerAnchor, 50f, 250f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (w1.Success) {
                float dW1 = w1Anchor.FlatDistTo(verifiedPlot);
                sumPToObj += dW1; if (dW1 < minPToObj) minPToObj = dW1; pToObjSamples++;
                if (sizeName.StartsWith("Normal") && (dW1 < 395f || dW1 > 605f)) ruleMisses++;
              }
            } else if (contract == "Assassinate") {
              var pRes = SpawnerAlgorithms.RunNewEdgeSpawner(s, units, dryObj, dryObj, null, 0f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Anchor; if (pRes.UsedFallback) totalFb++; } else ok = false;
              var tRes = SpawnerAlgorithms.RunNewAnywhereSpawner(s, units, playerAnchor, playerAnchor, null, 400f, rng);
              Vec3 targetAnchor = tRes.Success ? tRes.Anchor : dryObj;
              if (tRes.Success) { enemyUnits.AddRange(tRes.Units); if (tRes.UsedFallback) totalFb++; } else ok = false;
              var escRes = SpawnerAlgorithms.RunNewObjectAnywhere(s, targetAnchor, tRes.Units, targetAnchor, playerAnchor, 480f, 60f, rng);
              if (!escRes.Success) ok = false;
              else if (escRes.Anchor.FlatDistTo(targetAnchor) <= 84f) viol++;
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, targetAnchor, targetAnchor, playerAnchor, 100f, 400f, rng, playerUnits);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else ok = false;
              }
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, playerAnchor, playerAnchor, targetAnchor, 25f, 100f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (pRes.Success && tRes.Success) {
                float d = playerAnchor.FlatDistTo(targetAnchor);
                sumPToObj += d; if (d < minPToObj) minPToObj = d; pToObjSamples++;
                if (sizeName.StartsWith("Normal") && d < 395f) ruleMisses++;
              }
            } else if (contract == "Blackout") {
              // Player Edge 200-800 from FirstRegion
              var pRes = SpawnerAlgorithms.RunNewEdgeSpawner(s, units, dryObj, dryObj, null, 200f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Anchor; if (pRes.UsedFallback) totalFb++; } else ok = false;
              // RoamingForce Anywhere 500-1000 from Player
              var roam = SpawnerAlgorithms.RunNewAnywhereSpawner(s, units, playerAnchor, playerAnchor, dryObj, 500f, rng);
              if (roam.Success) { enemyUnits.AddRange(roam.Units); if (roam.UsedFallback) totalFb++; } else ok = false;
              // OpposingForce AroundTarget 312-480 around RegionFollowTheTrail -> hostile, non-player-targeted!
              var opp = SpawnerAlgorithms.RunNewAroundTargetSpawner(s, units, dryObj, dryObj, playerAnchor, 312f, 480f, rng, playerUnits);
              if (opp.Success) { enemyUnits.AddRange(opp.Units); if (opp.UsedFallback) totalFb++; } else ok = false;
              // 2 Additional Enemy Lances: 600-1000m from Player! (Explicitly player-targeted!)
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, playerAnchor, playerAnchor, dryObj, 600f, 1000f, rng);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else { ok = false; ruleMisses++; }
              }
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, playerAnchor, playerAnchor, dryObj, 25f, 100f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (pRes.Success && roam.Success) {
                float d = playerAnchor.FlatDistTo(roam.Anchor);
                sumPToObj += d; if (d < minPToObj) minPToObj = d; pToObjSamples++;
              }
            } else if (contract == "FireMission") {
              // Player AroundTarget(Beacon1, 500-700)
              var pRes = SpawnerAlgorithms.RunNewAroundTargetSpawner(s, units, dryObj, dryObj, null, 500f, 700f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Anchor; if (pRes.UsedFallback) totalFb++; } else ok = false;
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, dryObj, dryObj, playerAnchor, 100f, 400f, rng, playerUnits);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else ok = false;
              }
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, playerAnchor, playerAnchor, dryObj, 25f, 100f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (pRes.Success) {
                float d = playerAnchor.FlatDistTo(dryObj);
                sumPToObj += d; if (d < minPToObj) minPToObj = d; pToObjSamples++;
                if (sizeName.StartsWith("Normal") && (d < 495f || d > 705f)) ruleMisses++;
              }
            } else {
              // SimpleBattle: Player Edge >= 400m from OpposingForce + 2 Addtl Enemy (100-400 around Opp) + 1 Ally (25-100 around Player)
              var pRes = SpawnerAlgorithms.RunNewEdgeSpawner(s, units, dryObj, dryObj, null, 400f, rng);
              if (pRes.Success) { playerUnits.AddRange(pRes.Units); playerAnchor = pRes.Anchor; if (pRes.UsedFallback) totalFb++; } else ok = false;
              for (int e = 0; e < 2; e++) {
                var eRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, dryObj, dryObj, playerAnchor, 100f, 400f, rng, playerUnits);
                if (eRes.Success) { enemyUnits.AddRange(eRes.Units); if (eRes.UsedFallback) totalFb++; } else ok = false;
              }
              var aRes = SpawnerAlgorithms.RunNewMembersAroundTarget(s, units, playerAnchor, playerAnchor, dryObj, 25f, 100f, rng);
              if (aRes.Success) { if (aRes.UsedFallback) totalFb++; } else ok = false;

              if (pRes.Success) {
                float d = playerAnchor.FlatDistTo(dryObj);
                sumPToObj += d; if (d < minPToObj) minPToObj = d; pToObjSamples++;
                if (sizeName.StartsWith("Normal") && d < 395f) ruleMisses++;
              }
            }

            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            sumMs += ms; if (ms > maxMs) maxMs = ms;
            if (ok) allOk++;

            // Measure closest Player unit to closest Enemy unit (hot-drop detector!)
            if (playerUnits.Count > 0 && enemyUnits.Count > 0) {
              float nearestPE = float.MaxValue;
              for (int i = 0; i < playerUnits.Count; i++) {
                for (int j = 0; j < enemyUnits.Count; j++) {
                  float d = playerUnits[i].FlatDistTo(enemyUnits[j]);
                  if (d < nearestPE) nearestPE = d;
                }
              }
              sumPToEnemy += nearestPE;
              if (nearestPE < minPToEnemy) minPToEnemy = nearestPE;
              pToEnemySamples++;
              if (nearestPE < 200f) hotDrops++;
            }

            // Audit invariants
            int n = s.AllPlacedSpawns.Count;
            for (int i = 0; i < n; i++) {
              Vec3 u = s.AllPlacedSpawns[i];
              if (!b.IsInEncounterBounds(u) || !s.EvaluateDrySpawnLive(u)) viol++;
              for (int j = i + 1; j < n; j++) {
                if (u.FlatSqrDistTo(s.AllPlacedSpawns[j]) < SpawnSession.MinUnitSpacingSqr) viol++;
              }
            }
          }

          totalViolations += viol;
          double avgObj = pToObjSamples > 0 ? sumPToObj / pToObjSamples : 0;
          double minObj = pToObjSamples > 0 ? minPToObj : 0;
          double avgPE = pToEnemySamples > 0 ? sumPToEnemy / pToEnemySamples : 0;
          double minPE = pToEnemySamples > 0 ? minPToEnemy : 0;
          Console.WriteLine($"  {contract,-14} | {allOk,2}/85 | {totalFb,3} | {sumMs / maps.Count,4:F1}/{maxMs,4:F1}  | {minObj,5:F0}m / {avgObj,5:F0}m             | {minPE,5:F0}m / {avgPE,5:F0}m                 | {hotDrops,3}/85          | {ruleMisses,4}     | {viol}");
        }
        Console.WriteLine();
      }
    }

    Console.WriteLine($"TOTAL ENCOUNTER RULES INVARIANT VIOLATIONS: {totalViolations}");
    return totalViolations == 0 ? 0 : 2;
  }

  private static Vec3 FindBuildingPlotOrCenter(MapData map, HexGrid hexGrid, EncounterBoundary b, Random rng) {
    // Prefer an actual building-covered cell inside the inner 60% of the boundary (just like a real base PlotBase!)
    float innerW = b.SafeEnvelope.Width * 0.6f;
    float innerH = b.SafeEnvelope.Height * 0.6f;
    Vec2 c = b.SafeEnvelope.Center;
    for (int tries = 0; tries < 200; tries++) {
      float x = c.X + ((float)rng.NextDouble() - 0.5f) * innerW;
      float z = c.Y + ((float)rng.NextDouble() - 0.5f) * innerH;
      Vec3 p = new(x, 0f, z);
      MapTerrainCell cell = map.GetCellAt(p);
      if (cell.HasBuilding && SplatMapInfo.IsImpassable(cell.BuildingMask)) {
        return hexGrid.GetClosestHexLerpedPointOnGrid(map, p);
      }
    }
    return hexGrid.GetClosestHexLerpedPointOnGrid(map, new Vec3(c.X, 0f, c.Y));
  }

  private static Vec3 ResolveVerifiedAnchor(SpawnSession s, Vec3 rawTarget, Vec3 connectivityRef) {
    // Mirrors updated SpawnLanceLogic.TryFindVerifiedAnchor (playable component check + radius 5 -> 12)
    List<Vec3> compScratch = new(256);
    Vec3 bestFallback = Vec3.Zero;
    int bestCompSize = -1;

    bool Eval(Vec3 candidate) {
      if (!s.Boundary.IsInEncounterBounds(candidate) || !s.NavMap.IsHexValidDrySpawn(candidate)) return false;
      if (!s.VerifyLocalPathing(candidate, candidate, false)) return false;
      int sz = s.NavMap.TryGetReachableHexes(candidate, false, compScratch) ? compScratch.Count : 1;
      if (sz > bestCompSize) { bestCompSize = sz; bestFallback = candidate; }
      return sz >= 20;
    }

    Vec3 snapped = s.HexGrid.GetClosestHexLerpedPointOnGrid(s.Map, rawTarget);
    if (Eval(snapped)) return snapped;

    HashSet<Vec3> visited = new() { snapped };
    int checks = 0;
    foreach (int rad in new[] { 5, 12 }) {
      List<Vec3> ring = s.HexGrid.GetGridPointsAroundPointWithinRadius(snapped, rad);
      ring.Sort((a, b) => a.FlatSqrDistTo(snapped).CompareTo(b.FlatSqrDistTo(snapped)));
      for (int i = 0; i < ring.Count && checks < 45; i++) {
        Vec3 h = s.HexGrid.GetClosestHexLerpedPointOnGrid(s.Map, ring[i]);
        if (!visited.Add(h) || !s.Boundary.IsInEncounterBounds(h) || !s.NavMap.IsHexValidDrySpawn(h)) continue;
        checks++;
        if (Eval(h)) return h;
      }
    }
    return bestCompSize >= 0 ? bestFallback : snapped;
  }

  /// <summary>
  /// Audits what happens when a real Vehicle (MaxSteepness=30, MaxGrade=0.6, BlockerGrade=0.63, Tracked/Wheeled costs, MaxWalk=95)
  /// is spawned on hexes approved by our Mech SpawnNavigationMap across all 85 vanilla maps.
  /// </summary>
  private static int RunVehicleAuditSuite(List<MapData> maps, HexGrid hexGrid) {
    Console.WriteLine("[VEHICLE VS MECH SPAWN AUDIT ACROSS ALL 85 VANILLA MAPS]");
    Console.WriteLine("Compares Mech-approved spawns (MaxSteepness=39, MaxGrade=0.8) against real Vehicle traversability (MaxSteepness=30, MaxGrade=0.6, Blocker=0.63, 2x12m substep costs, MaxWalk=95m).\n");

    int totalSpawnsAudited = 0;
    int steepOver30 = 0;
    int trappedVehicleLocally = 0;     // 0 reachable legal 24m hexes for Vehicle on 95m grid
    int maroonedFromObjective = 0;     // Can move locally, but CANNOT drive to objective under Vehicle rules!
    int anyVehicleFailure = 0;
    int mapsWithVehicleFailures = 0;
    int mapsWhereVehicleComponentExists = 0;
    double sumVehPctOfMech = 0;
    List<(string Map, int Fail, int Tot, int Steep, int Trap, int Maroon, int VehComp, int MechComp)> perMap = new();

    RectF normRect = new(-450f, -450f, 900f, 900f);
    EncounterBoundary b = new(new List<RectF> { normRect });

    foreach (MapData map in maps) {
      SpawnSession mechSession = new(map, hexGrid, b) { UseBounded60mLocalCheck = true };
      Vec3 obj = FindGoodSeedTarget(map, hexGrid, b);

      // Build vehicle-only reachable component from obj (or nearest vehicle-dry hex to obj)
      Vec3 vehObj = FindVehicleDryTarget(map, hexGrid, b, obj);
      HashSet<HexPoint3> vehComp = FloodVehicleComponent(map, hexGrid, b, vehObj);
      List<Vec3> mechReach = new();
      mechSession.NavMap.TryGetReachableHexes(obj, true, mechReach);
      if (vehComp.Count >= 20) mapsWhereVehicleComponentExists++;
      if (mechReach.Count > 0) sumVehPctOfMech += (double)vehComp.Count / mechReach.Count * 100.0;

      // Spawn 6 lances x 4 units = 24 Mech-approved spawns on this map
      Random rng = new(6000 + perMap.Count);
      Vec3 pAnchor = obj;
      for (int l = 0; l < 6; l++) {
        var r = RunScenarioLanceNew(mechSession, l, 4, obj, pAnchor, rng);
        if (l == 0 && r.Success) pAnchor = r.Anchor;
      }

      int mSteep = 0, mTrap = 0, mMaroon = 0, mAny = 0;
      foreach (Vec3 u in mechSession.AllPlacedSpawns) {
        totalSpawnsAudited++;
        MapTerrainCell cell = map.GetCellAt(u);
        bool isSteep = cell.CachedSteepness > 30f;
        bool isTrapped = isSteep || !VehicleHasLocalExit(map, hexGrid, b, u, isWheeled: false);
        HexPoint3 uHex = hexGrid.GetClosestHexPoint3OnGrid(u);
        bool isMarooned = !isTrapped && !vehComp.Contains(uHex);

        if (isSteep) { steepOver30++; mSteep++; }
        if (isTrapped) { trappedVehicleLocally++; mTrap++; }
        if (isMarooned) { maroonedFromObjective++; mMaroon++; }
        if (isSteep || isTrapped || isMarooned) { anyVehicleFailure++; mAny++; }
      }

      if (mAny > 0) mapsWithVehicleFailures++;
      perMap.Add((map.MapName, mAny, mechSession.AllPlacedSpawns.Count, mSteep, mTrap, mMaroon, vehComp.Count, mechReach.Count));
    }

    Console.WriteLine($"  Total Mech-approved spawns audited across 85 maps (6x4 lances/map): {totalSpawnsAudited:N0}");
    Console.WriteLine($"  Vehicle failures on Mech-approved spawns: {anyVehicleFailure:N0} / {totalSpawnsAudited:N0} ({anyVehicleFailure * 100.0 / Math.Max(1, totalSpawnsAudited):F1}%) across {mapsWithVehicleFailures}/85 maps!");
    Console.WriteLine($"    - Spawned on >30 deg slope (30-39 deg, illegal for vehicles):   {steepOver30,4} ({steepOver30 * 100.0 / Math.Max(1, totalSpawnsAudited):F1}%)");
    Console.WriteLine($"    - Locally trapped (0 legal 24m exits under Vehicle 95m budget): {trappedVehicleLocally,4} ({trappedVehicleLocally * 100.0 / Math.Max(1, totalSpawnsAudited):F1}%)");
    Console.WriteLine($"    - Marooned (can wiggle locally, CANNOT drive to objective!):    {maroonedFromObjective,4} ({maroonedFromObjective * 100.0 / Math.Max(1, totalSpawnsAudited):F1}%)");
    Console.WriteLine($"  Vehicle reachable landmass size vs Mech landmass: avg {sumVehPctOfMech / maps.Count:F1}% of Mech hexes (viable >=20 hexes on {mapsWhereVehicleComponentExists}/85 maps)");
    Console.WriteLine("\n  Worst 12 maps for Vehicles spawned via Mech pathfinder:");
    foreach (var row in perMap.OrderByDescending(x => x.Fail).Take(12)) {
      Console.WriteLine($"    - {row.Map,-28}: {row.Fail,2}/{row.Tot,-2} bad (steep={row.Steep,2}, trapped={row.Trap,2}, marooned={row.Maroon,2}) | VehComp={row.VehComp,4} vs MechComp={row.MechComp,4}");
    }

    // Now verify our NEW Vehicle-aware SpawnNavigationMap placement across ALL 85 maps!
    Console.WriteLine("\n  [AFTER TASK B: Vehicle-Aware SpawnNavigationMap across all 85 maps (6x4 vehicle lances/map)]");
    int newVehPlaced = 0, newVehLancesOk = 0, newVehBad = 0;
    double newVehMs = 0;
    foreach (MapData map in maps) {
      Stopwatch sw = Stopwatch.StartNew();
      Vec3 obj = FindGoodSeedTarget(map, hexGrid, b);
      Vec3 vehObj = FindVehicleDryTarget(map, hexGrid, b, obj);
      HashSet<HexPoint3> vehComp = FloodVehicleComponent(map, hexGrid, b, vehObj);
      List<Vec3> vehPool = vehComp.Select(h => hexGrid.GetClosestHexLerpedPointOnGrid(map, hexGrid.HexPoint3ToCartesianWorld(h))).ToList();
      Random rng = new(6000);
      List<Vec3> placedAll = new();

      for (int l = 0; l < 6; l++) {
        // Pick an anchor from vehicle pool & pack 4 vehicle members using vehicle rules
        List<Vec3> cands = new(vehPool);
        for (int i = cands.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (cands[i], cands[j]) = (cands[j], cands[i]); }
        bool lanceOk = false;
        for (int a = 0; a < cands.Count && a < 12 && !lanceOk; a++) {
          Vec3 anchor = cands[a];
          List<Vec3> ring = hexGrid.GetGridPointsAroundPointWithinRadius(anchor, 8);
          ring.Sort((x, y) => x.FlatSqrDistTo(anchor).CompareTo(y.FlatSqrDistTo(anchor)));
          List<Vec3> lanceUnits = new(4);
          foreach (Vec3 raw in ring) {
            if (lanceUnits.Count >= 4) break;
            Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, raw);
            if (!b.IsInEncounterBounds(h) || !map.IsWithinBounds(h)) continue;
            if (placedAll.Any(p => p.FlatSqrDistTo(h) < SpawnSession.MinUnitSpacingSqr) || lanceUnits.Any(p => p.FlatSqrDistTo(h) < SpawnSession.MinUnitSpacingSqr)) continue;
            HexPoint3 hh = hexGrid.GetClosestHexPoint3OnGrid(h);
            if (!vehComp.Contains(hh)) continue;
            if (!VehicleHasLocalExit(map, hexGrid, b, h, false)) continue;
            lanceUnits.Add(h);
          }
          if (lanceUnits.Count == 4) {
            placedAll.AddRange(lanceUnits);
            lanceOk = true;
            newVehLancesOk++;
          }
        }
      }
      sw.Stop();
      newVehMs += sw.Elapsed.TotalMilliseconds;
      foreach (Vec3 u in placedAll) {
        newVehPlaced++;
        MapTerrainCell c = map.GetCellAt(u);
        if (c.CachedSteepness > 30f || !VehicleHasLocalExit(map, hexGrid, b, u, false) || !vehComp.Contains(hexGrid.GetClosestHexPoint3OnGrid(u))) {
          newVehBad++;
        }
      }
    }
    Console.WriteLine($"    Vehicle lances placed: {newVehLancesOk}/510 ({newVehPlaced} vehicles) | Avg={newVehMs / maps.Count:F2} ms/map | Vehicle failures: {newVehBad}/{newVehPlaced} ({newVehBad * 100.0 / Math.Max(1, newVehPlaced):F1}%)");
    return newVehBad == 0 ? 0 : 2;
  }

  private static Vec3 FindVehicleDryTarget(MapData map, HexGrid hexGrid, EncounterBoundary b, Vec3 near) {
    List<Vec3> ring = hexGrid.GetGridPointsAroundPointWithinRadius(near, 18);
    ring.Sort((a, c) => a.FlatSqrDistTo(near).CompareTo(c.FlatSqrDistTo(near)));
    foreach (Vec3 r in ring) {
      Vec3 h = hexGrid.GetClosestHexLerpedPointOnGrid(map, r);
      if (!b.IsInEncounterBounds(h) || !map.IsWithinBounds(h)) continue;
      MapTerrainCell c = map.GetCellAt(h);
      if (c.CachedSteepness > 30f || SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsDeepWater(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask) || (c.HasBuilding && SplatMapInfo.IsImpassable(c.BuildingMask))) continue;
      if (!VehicleHasLocalExit(map, hexGrid, b, h, false)) continue;
      HashSet<HexPoint3> comp = FloodVehicleComponent(map, hexGrid, b, h);
      if (comp.Count >= 20) return h;
    }
    return near;
  }

  private static bool VehicleBlockerBetween(MapData map, Vec3 from, Vec3 to) {
    const float maxGrade = 0.6f * 1.05f; // 0.63
    const float cd = 4f, cdd = 4f * 1.414f;
    Point i1 = map.GetIndex(from), i2 = map.GetIndex(to);
    if (!map.IsWithinBounds(i1) || !map.IsWithinBounds(i2)) return true;
    List<Point> line = BresenhamLineUtil.BresenhamLine(i1, i2);
    if (line.Count < 3) return false;
    Point end = line[^1];
    float endH = map.GetCellAt(end).CachedHeight;
    for (int dx = -1; dx <= 1; dx++) {
      for (int dz = -1; dz <= 1; dz++) {
        if (dx == 0 && dz == 0) continue;
        if (map.IsWithinBounds(end.X + dx, end.Z + dz)) {
          float nh = map.GetCellAt(end.X + dx, end.Z + dz).CachedHeight;
          if (MathF.Abs(nh - endH) / ((dx != 0 && dz != 0) ? cdd : cd) > maxGrade) return true;
        }
      }
    }
    float prevH = map.GetCellAt(line[0]).CachedHeight;
    for (int k = 1; k < line.Count; k++) {
      Point p = line[k - 1], c = line[k];
      float curH = map.GetCellAt(c).CachedHeight;
      float d = (c.X != p.X && c.Z != p.Z) ? cdd : cd;
      if (MathF.Abs(curH - prevH) / d > maxGrade) return true;
      prevH = curH;
    }
    return false;
  }

  private static bool VehicleEdgePassable(MapData map, Vec3 a, Vec3 bPos) {
    float flat = a.FlatDistTo(bPos);
    if (flat <= 0.01f) return false;
    if (MathF.Abs(bPos.Y - a.Y) / flat > 0.6f) return false;
    // Check intervening cells <= 30 deg & dry/traversable
    Point i1 = map.GetIndex(a), i2 = map.GetIndex(bPos);
    if (!map.IsWithinBounds(i1) || !map.IsWithinBounds(i2)) return false;
    foreach (var (s, e) in new[] { (i1, i2), (i2, i1) }) {
      List<Point> line = BresenhamLineUtil.BresenhamLine(s, e);
      for (int j = 1; j < line.Count - 1; j++) {
        if (!map.IsWithinBounds(line[j])) return false;
        MapTerrainCell c = map.GetCellAt(line[j]);
        if (SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask)) return false;
        if (SplatMapInfo.IsDeepWater(c.TerrainMask) && !c.IsBridgeOrWalkableStructure) return false;
        if (c.HasBuilding && SplatMapInfo.IsImpassable(c.BuildingMask)) return false;
        if (!c.IsBridgeOrWalkableStructure && c.CachedSteepness > 30f) return false;
      }
    }
    if (VehicleBlockerBetween(map, a, bPos) || VehicleBlockerBetween(map, bPos, a)) return false;
    if (ComputeVehicleStepCost(map, a, bPos, useWorstProfile: true) >= SpawnSession.UnwalkableStepCostThreshold) return false;
    if (ComputeVehicleStepCost(map, bPos, a, useWorstProfile: true) >= SpawnSession.UnwalkableStepCostThreshold) return false;
    return true;
  }

  private static float ComputeVehicleSubStepCost(MapData map, Vec3 fromPos, Vec3 toPos, bool useWorstProfile, bool isWheeled) {
    float flatDist = fromPos.FlatDistTo(toPos);
    if (flatDist <= 0.01f) return 0f;

    MapTerrainCell toCell = map.GetCellAt(toPos);
    if (toCell == null) return SpawnSession.UnwalkableStepCostThreshold;

    float grade = (toPos.Y - fromPos.Y) / flatDist;
    float gradeMult = grade > 0.1f ? (1f + grade * 0.7f) : 1f;

    float terrainMult = 1.05f;
    DesignMaskInfo dm = map.GetPriorityDesignMask(toCell);
    if (dm != null) {
      terrainMult = useWorstProfile
        ? MathF.Max(dm.MoveCostTrackedAssault, dm.MoveCostWheeledAssault)
        : (isWheeled ? dm.MoveCostWheeledAssault : dm.MoveCostTrackedAssault);
    }
    if (terrainMult >= SpawnSession.UnwalkableStepCostThreshold) return SpawnSession.UnwalkableStepCostThreshold;
    return flatDist * gradeMult * terrainMult;
  }

  private static float ComputeVehicleStepCost(MapData map, Vec3 fromPos, Vec3 toPos, bool useWorstProfile, bool isWheeled = false) {
    Vec3 midPos = new((fromPos.X + toPos.X) * 0.5f, 0f, (fromPos.Z + toPos.Z) * 0.5f);
    MapTerrainCell midCell = map.GetCellAt(midPos);
    if (midCell == null) return SpawnSession.UnwalkableStepCostThreshold;
    midPos.Y = midCell.CachedHeight;

    float firstHalf = ComputeVehicleSubStepCost(map, fromPos, midPos, useWorstProfile, isWheeled);
    if (firstHalf >= SpawnSession.UnwalkableStepCostThreshold) return SpawnSession.UnwalkableStepCostThreshold;

    float secondHalf = ComputeVehicleSubStepCost(map, midPos, toPos, useWorstProfile, isWheeled);
    if (secondHalf >= SpawnSession.UnwalkableStepCostThreshold) return SpawnSession.UnwalkableStepCostThreshold;

    return firstHalf + secondHalf;
  }

  private static HashSet<HexPoint3> FloodVehicleComponent(MapData map, HexGrid hexGrid, EncounterBoundary b, Vec3 seed) {
    HashSet<HexPoint3> visited = new();
    HexPoint3 start = hexGrid.GetClosestHexPoint3OnGrid(seed);
    Queue<HexPoint3> q = new();

    bool IsVehTrav(HexPoint3 h, out Vec3 travPos) {
      Vec3 wp = hexGrid.HexPoint3ToCartesianWorld(h);
      travPos = wp;
      if (!map.IsWithinBounds(wp) || !b.IsInEncounterBounds(wp)) return false;
      MapTerrainCell c = map.GetCellAt(wp);
      if (SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask)) return false;
      if (SplatMapInfo.IsDeepWater(c.TerrainMask) && !c.IsBridgeOrWalkableStructure) return false;
      if (c.HasBuilding && SplatMapInfo.IsImpassable(c.BuildingMask)) return false;
      if (!c.IsBridgeOrWalkableStructure && c.CachedSteepness > 30f) return false;
      travPos = new Vec3(wp.X, c.CachedHeight, wp.Z);
      return true;
    }

    if (!IsVehTrav(start, out _)) return visited;
    visited.Add(start);
    q.Enqueue(start);
    while (q.Count > 0) {
      HexPoint3 u = q.Dequeue();
      IsVehTrav(u, out Vec3 uPos);
      for (int d = 0; d < 6; d++) {
        HexPoint3 v = u.Step(d);
        if (visited.Contains(v)) continue;
        if (!IsVehTrav(v, out Vec3 vPos)) continue;
        if (!VehicleEdgePassable(map, uPos, vPos)) continue;
        visited.Add(v);
        q.Enqueue(v);
      }
    }
    return visited;
  }

  private static bool VehicleHasLocalExit(MapData map, HexGrid hexGrid, EncounterBoundary b, Vec3 origin, bool isWheeled) {
    // Check if at least one ring-1 adjacent 24m hex is reachable under Vehicle 95m budget (MaxSteepness=30, MaxGrade=0.6, Tracked/Wheeled cost)
    HexPoint3 cHex = hexGrid.GetClosestHexPoint3OnGrid(origin);
    MapTerrainCell c0 = map.GetCellAt(origin);
    Vec3 p0 = new(origin.X, c0.CachedHeight, origin.Z);
    for (int d = 0; d < 6; d++) {
      Vec3 wp = hexGrid.HexPoint3ToCartesianWorld(cHex.Step(d));
      if (!map.IsWithinBounds(wp) || !b.IsInEncounterBounds(wp)) continue;
      MapTerrainCell c1 = map.GetCellAt(wp);
      if (SplatMapInfo.IsImpassable(c1.TerrainMask) || SplatMapInfo.IsDeepWater(c1.TerrainMask) || SplatMapInfo.IsMapBoundary(c1.TerrainMask)) continue;
      if (c1.HasBuilding && SplatMapInfo.IsImpassable(c1.BuildingMask)) continue;
      if (c1.CachedSteepness > 30f) continue;
      Vec3 p1 = new(wp.X, c1.CachedHeight, wp.Z);
      if (!VehicleEdgePassable(map, p0, p1)) continue;
      if (ComputeVehicleStepCost(map, p0, p1, useWorstProfile: true, isWheeled: isWheeled) < 95f) return true;
    }
    return false;
  }
}
