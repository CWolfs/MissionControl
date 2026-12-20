using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpawnHarness;

/// <summary>
/// Reusable terrain-, road-, bridge-, and building-aware patrol/column route auditor and A* route planner.
/// Works on any MissionControl / DeadClaim contractTypeBuilds directory against real BattleTech
/// _TerrainData.bin + RaycastInfo building/bridge overlays and vanilla hex slope/walkability rules.
/// </summary>
internal static class RoutePlannerSuite {
  private sealed class RouteDef {
    public string Name = "";
    public string ChunkName = "";
    public string Guid = "";
    public string TransitType = "OneWay";
    public List<string> PointGuids = new();
    public bool IsVehicleRoute;
  }

  private sealed class MapRouteInstance {
    public string FilePath = "";
    public string FileName = "";
    public string MapId = "";
    public RectF Boundary;
    public RouteDef Def = null!;
    public Vec3 RootPos;
    public bool UsesWorldPointObjects;
    public List<Vec3> WorldPoints = new(); // existing points loaded from map file (may be fewer than Def.PointGuids when expanding a Circuit)
    public List<int> LoadedIndices = new(); // indices into Def.PointGuids that existed in the map file
  }

  private sealed class RouteAuditMetrics {
    public int TotalPoints;
    public int BadPoints;
    public int BuildingPoints;
    public int CliffOrImpassablePoints;
    public int ForestPointsOnVehicle;
    public int OobPoints;
    public int RoadPoints;
    public int WaterPoints;
    public int ChordBuildingHits;
    public int ChordCliffHits;
    public int UnreachableLegs;
    public float PathRoadFraction;
  }

  private sealed class PathPlanContext {
    public List<Vec3> OriginalCorridor; // authored polyline for gentle corridor affinity
    public Dictionary<HexPoint3, int> SharedRouteHexUsage; // repulsion on hexes already used by sibling routes
    public Vec3 ConvergenceGoal;
    public float ConvergenceFreeRadius = 260f;
    public Vec3? PlayerSpawn;
    public float PlayerAvoidRadius = 190f;
  }

  private sealed class MapAnchors {
    public Vec3? PlayerSpawn;
    public Vec3? Staging;
    public Vec3? Extraction;
    public List<(string Name, Vec3 Pos)> EnemyWaveStarts = new();
    public List<(string Name, Vec3 Pos)> LeopardProps = new();
  }

  public static int Run(
    List<MapData> maps,
    HexGrid hexGrid,
    bool applyFixes,
    string buildsDirArg = null,
    string filterContract = null,
    string filterMap = null,
    string reportJsonPath = null
  ) {
    string buildsRoot = ResolveBuildsRoot(buildsDirArg);
    if (buildsRoot == null) {
      if (!string.IsNullOrWhiteSpace(buildsDirArg)) {
        Console.Error.WriteLine($"[RoutePlannerSuite] Specified --builds-dir does not exist: '{buildsDirArg}'. Aborting without modifying any files.");
      } else {
        Console.Error.WriteLine("[RoutePlannerSuite] Could not locate contractTypeBuilds/ directory. Pass --builds-dir <path>.");
      }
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

    Console.WriteLine($"[ROUTE {(applyFixes ? "FIX" : "AUDIT")} SUITE]");
    Console.WriteLine($"Builds directory: {buildsRoot}");
    if (!string.IsNullOrEmpty(filterContract)) Console.WriteLine($"Contract filter:  {filterContract}");
    if (!string.IsNullOrEmpty(filterMap)) Console.WriteLine($"Map filter:       {filterMap}");
    Console.WriteLine();

    var contractDirs = Directory.GetDirectories(buildsRoot)
      .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
      .ToList();

    int totalRoutes = 0;
    int routesWithIssuesBefore = 0;
    int routesFixed = 0;
    int routesRejectedOrFailed = 0;
    int routesWithIssuesAfter = 0;
    int totalBadPointsBefore = 0, totalBadPointsAfter = 0;
    int totalChordCliffBefore = 0, totalChordCliffAfter = 0;
    int totalChordBldgBefore = 0, totalChordBldgAfter = 0;
    int totalUnreachBefore = 0, totalUnreachAfter = 0;
    double sumRoadBefore = 0, sumRoadAfter = 0;
    int totalInterceptWarnings = 0;

    var reportEntries = new List<object>();

    foreach (string ctDir in contractDirs) {
      string ctName = Path.GetFileName(ctDir);
      if (!string.IsNullOrEmpty(filterContract) && !ctName.Equals(filterContract, StringComparison.OrdinalIgnoreCase)) {
        continue;
      }

      string commonPath = Path.Combine(ctDir, "common.jsonc");
      if (!File.Exists(commonPath)) continue;

      List<RouteDef> routeDefs = LoadRouteDefs(commonPath, out Dictionary<string, string> nodeNameByGuid);
      if (routeDefs.Count == 0) continue;

      Console.WriteLine($"=== {ctName} ({routeDefs.Count} route definitions) ===");

      var mapFiles = Directory.GetFiles(ctDir, "*.jsonc")
        .Where(f => !Path.GetFileName(f).Equals("common.jsonc", StringComparison.OrdinalIgnoreCase))
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
        .ToList();

      foreach (string mapFile in mapFiles) {
        string mapFileName = Path.GetFileName(mapFile);
        if (!string.IsNullOrEmpty(filterMap) && !mapFileName.Contains(filterMap, StringComparison.OrdinalIgnoreCase)) {
          continue;
        }

        List<MapRouteInstance> instances = LoadMapRouteInstances(mapFile, routeDefs, nodeNameByGuid);
        if (instances.Count == 0) continue;

        string mapId = instances[0].MapId;
        if (!mapById.TryGetValue(mapId, out MapData mapData)) {
          Console.Error.WriteLine($"  WARNING: Map '{mapId}' ({mapFileName}) not found in BattleTech_Data.");
          continue;
        }

        EncounterBoundary boundary = new(new List<RectF> { instances[0].Boundary });
        MapAnchors anchors = LoadMapAnchors(mapFile, nodeNameByGuid);
        var plannedUpdates = new Dictionary<string, (Vec3 newRoot, List<Vec3> newPoints)>(StringComparer.Ordinal);
        var finalPolylinesByRoute = new Dictionary<string, List<Vec3>>(StringComparer.Ordinal);

        // Track hexes used by sibling OneWay routes on the same map so they stay on separate flanks
        // and converge near the goal instead of piling onto one road 700m upstream.
        var sharedOneWayUsage = new Dictionary<HexPoint3, int>(2048);

        foreach (MapRouteInstance inst in instances) {
          totalRoutes++;
          var before = AuditRoute(inst.WorldPoints, inst.Def, mapData, hexGrid, boundary);
          bool hadIssues = HasIssues(before);
          if (hadIssues) routesWithIssuesBefore++;
          totalBadPointsBefore += before.BadPoints;
          totalChordCliffBefore += before.ChordCliffHits;
          totalChordBldgBefore += before.ChordBuildingHits;
          totalUnreachBefore += before.UnreachableLegs;
          sumRoadBefore += before.PathRoadFraction;

          List<Vec3> newPoints = inst.WorldPoints;
          RouteAuditMetrics after = before;
          List<Vec3> fullAStarPolyline = null;
          string fixOutcome = "UNCHANGED";

          if (applyFixes) {
            bool isMultiOneWay = inst.Def.TransitType.Equals("OneWay", StringComparison.OrdinalIgnoreCase)
              && instances.Count(x => x.Def.TransitType.Equals("OneWay", StringComparison.OrdinalIgnoreCase)) > 1;

            var ctx = new PathPlanContext {
              OriginalCorridor = inst.WorldPoints,
              SharedRouteHexUsage = isMultiOneWay ? sharedOneWayUsage : null,
              ConvergenceGoal = inst.WorldPoints.Count > 0 ? inst.WorldPoints[^1] : Vec3.Zero,
              ConvergenceFreeRadius = 260f,
              PlayerSpawn = anchors.PlayerSpawn,
              PlayerAvoidRadius = 190f
            };

            if (TryPlanRoute(inst, mapData, hexGrid, boundary, ctx, out List<Vec3> planned, out fullAStarPolyline)) {
              RouteAuditMetrics candidateAfter = AuditRoute(planned, inst.Def, mapData, hexGrid, boundary);
              bool expanded = planned.Count > inst.WorldPoints.Count;
              bool acceptable = IsAcceptableRoutePlan(before, candidateAfter, expanded);

              if (acceptable) {
                after = candidateAfter;
                newPoints = planned;
                Vec3 newRoot = inst.UsesWorldPointObjects ? inst.RootPos : planned[0];
                plannedUpdates[inst.Def.Name] = (newRoot, planned);
                routesFixed++;
                fixOutcome = HasIssues(after) ? "IMPRV" : "FIXED";

                // Record this route's corridor footprint (plus 1-hex halo) for sibling route separation
                if (isMultiOneWay && fullAStarPolyline != null) {
                  var routeHexes = new HashSet<HexPoint3>();
                  foreach (Vec3 p in fullAStarPolyline) {
                    HexPoint3 hp = hexGrid.GetClosestHexPoint3OnGrid(p);
                    routeHexes.Add(hp);
                    for (int d = 0; d < 6; d++) routeHexes.Add(hp.Step(d));
                  }
                  foreach (HexPoint3 hp in routeHexes) {
                    sharedOneWayUsage[hp] = sharedOneWayUsage.TryGetValue(hp, out int c) ? c + 1 : 1;
                  }
                }
              } else {
                fixOutcome = "REJCT";
                routesRejectedOrFailed++;
              }
            } else {
              fixOutcome = "FAIL ";
              routesRejectedOrFailed++;
            }
          }

          if (HasIssues(after)) routesWithIssuesAfter++;
          totalBadPointsAfter += after.BadPoints;
          totalChordCliffAfter += after.ChordCliffHits;
          totalChordBldgAfter += after.ChordBuildingHits;
          totalUnreachAfter += after.UnreachableLegs;
          sumRoadAfter += after.PathRoadFraction;

          string tag = inst.Def.IsVehicleRoute ? "VEH" : "MECH";
          if (!applyFixes) {
            string status = hadIssues ? "WARN" : "OK  ";
            Console.WriteLine(
              $"  [{status}] {mapFileName,-38} {inst.Def.Name,-20} ({tag,-4} {inst.Def.TransitType,-8} {inst.WorldPoints.Count}pts) " +
              $"badPts={before.BadPoints} (bldg={before.BuildingPoints},cliff={before.CliffOrImpassablePoints},vehFor={before.ForestPointsOnVehicle},oob={before.OobPoints}) " +
              $"chordHits(cliff={before.ChordCliffHits},bldg={before.ChordBuildingHits}) unreach={before.UnreachableLegs} " +
              $"road={before.PathRoadFraction * 100f:F0}%"
            );
          } else {
            Console.WriteLine(
              $"  [{fixOutcome,-5}] {mapFileName,-36} {inst.Def.Name,-18} ({tag,-4} {inst.Def.TransitType,-8} {inst.WorldPoints.Count}->{newPoints.Count}pts) " +
              $"badPts {before.BadPoints}->{after.BadPoints} | chord(cliff {before.ChordCliffHits}->{after.ChordCliffHits}, bldg {before.ChordBuildingHits}->{after.ChordBuildingHits}) | " +
              $"unreach {before.UnreachableLegs}->{after.UnreachableLegs} | road {before.PathRoadFraction * 100f:F0}%->{after.PathRoadFraction * 100f:F0}%"
            );
          }

          // Always evaluate intercept fairness against the saved waypoints so --audit-routes and --fix-routes agree
          finalPolylinesByRoute[inst.Def.Name] = newPoints;

          if (reportJsonPath != null) {
            reportEntries.Add(new {
              contractType = ctName,
              mapFile = mapFileName,
              mapId = mapId,
              routeName = inst.Def.Name,
              transitType = inst.Def.TransitType,
              isVehicle = inst.Def.IsVehicleRoute,
              beforePoints = inst.WorldPoints.Select(p => new { x = Math.Round(p.X, 1), y = Math.Round(p.Y, 1), z = Math.Round(p.Z, 1) }).ToList(),
              afterPoints = newPoints.Select(p => new { x = Math.Round(p.X, 1), y = Math.Round(p.Y, 1), z = Math.Round(p.Z, 1) }).ToList(),
              aStarPoints = fullAStarPolyline?.Select(p => new { x = Math.Round(p.X, 1), z = Math.Round(p.Z, 1) }).ToList(),
              beforeRoadPct = Math.Round(before.PathRoadFraction * 100f, 1),
              afterRoadPct = Math.Round(after.PathRoadFraction * 100f, 1),
              beforeBadPts = before.BadPoints,
              afterBadPts = after.BadPoints,
              beforeChordCliff = before.ChordCliffHits,
              afterChordCliff = after.ChordCliffHits,
              beforeChordBldg = before.ChordBuildingHits,
              afterChordBldg = after.ChordBuildingHits
            });
          }
        }

        if (applyFixes && plannedUpdates.Count > 0) {
          ApplyUpdatesToMapFile(mapFile, instances, plannedUpdates, nodeNameByGuid);
        }

        totalInterceptWarnings += AuditMapInterceptFairness(mapFileName, mapData, hexGrid, boundary, instances, anchors, finalPolylinesByRoute);
      }
      Console.WriteLine();
    }

    Console.WriteLine("======================================================================");
    Console.WriteLine($"  Routes scanned:           {totalRoutes}");
    if (!applyFixes) {
      Console.WriteLine($"  Routes with issues:       {routesWithIssuesBefore}/{totalRoutes}");
      Console.WriteLine($"  Bad waypoints:            {totalBadPointsBefore}");
      Console.WriteLine($"  Unreachable legs:         {totalUnreachBefore}");
      Console.WriteLine($"  Chord cliff crossings:    {totalChordCliffBefore}");
      Console.WriteLine($"  Chord building crossings: {totalChordBldgBefore}");
      if (totalRoutes > 0) Console.WriteLine($"  Mean road utilisation:    {sumRoadBefore / totalRoutes * 100.0:F1}%");
    } else {
      Console.WriteLine($"  Routes re-planned:        {routesFixed}/{totalRoutes} (rejected/failed: {routesRejectedOrFailed})");
      Console.WriteLine($"  Routes with issues:       {routesWithIssuesBefore} -> {routesWithIssuesAfter}");
      Console.WriteLine($"  Bad waypoints:            {totalBadPointsBefore} -> {totalBadPointsAfter}");
      Console.WriteLine($"  Unreachable legs:         {totalUnreachBefore} -> {totalUnreachAfter}");
      Console.WriteLine($"  Chord cliff crossings:    {totalChordCliffBefore} -> {totalChordCliffAfter}");
      Console.WriteLine($"  Chord building crossings: {totalChordBldgBefore} -> {totalChordBldgAfter}");
      if (totalRoutes > 0) Console.WriteLine($"  Mean road utilisation:    {sumRoadBefore / totalRoutes * 100.0:F1}% -> {sumRoadAfter / totalRoutes * 100.0:F1}%");
    }
    Console.WriteLine($"  Intercept fairness warns: {totalInterceptWarnings}");
    Console.WriteLine("======================================================================");

    if (reportJsonPath != null) {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportJsonPath))!);
      File.WriteAllText(reportJsonPath, JsonSerializer.Serialize(reportEntries, new JsonSerializerOptions { WriteIndented = true }));
      Console.WriteLine($"Wrote route report to {reportJsonPath}");
    }

    return (applyFixes && routesRejectedOrFailed > 0) ? 2 : 0;
  }

  private static bool IsAcceptableRoutePlan(RouteAuditMetrics before, RouteAuditMetrics after, bool expandedPointCount) {
    // Never accept a proposal that introduces unreachable legs or worsens bad waypoints
    if (after.UnreachableLegs > before.UnreachableLegs) return false;
    if (after.UnreachableLegs > 0 && before.UnreachableLegs == 0) return false;
    if (after.BadPoints > before.BadPoints) return false;

    // When preserving point count (not expanding e.g. 3->9 Circuit), do not accept regressions in chord obstacles
    // unless bad points or unreachable legs improved
    if (!expandedPointCount && after.BadPoints == before.BadPoints && after.UnreachableLegs == before.UnreachableLegs) {
      int beforeChord = before.ChordCliffHits + before.ChordBuildingHits;
      int afterChord = after.ChordCliffHits + after.ChordBuildingHits;
      if (afterChord > beforeChord + 1) return false;
    }

    return true;
  }

  private static bool HasIssues(RouteAuditMetrics m) =>
    m.BadPoints > 0 || m.UnreachableLegs > 0 || m.ChordCliffHits > 0 || m.ChordBuildingHits > 0;

  // ------------------------------------------------------------------
  // Terrain, Road, Bridge, Building, and Slope Helpers
  // ------------------------------------------------------------------

  private static bool IsBridgeCell(MapTerrainCell c) =>
    c != MapData.InvalidCell && (c.IsBridgeOrWalkableStructure || c.BuildingMask == TerrainMaskFlags.Road);

  private static bool IsRoadOrBridgeCell(MapTerrainCell c) =>
    c != MapData.InvalidCell && (SplatMapInfo.IsRoad(c.TerrainMask) || IsBridgeCell(c));

  private static bool IsRoadNear(MapData map, Vec3 pos, float radiusMeters = 8f) {
    int rCells = Math.Max(1, (int)MathF.Ceiling(radiusMeters / MapData.CellSize));
    Point center = map.GetIndex(pos);
    float rSq = radiusMeters * radiusMeters;
    for (int dz = -rCells; dz <= rCells; dz++) {
      for (int dx = -rCells; dx <= rCells; dx++) {
        int nx = center.X + dx, nz = center.Z + dz;
        if (!map.IsWithinBounds(nx, nz)) continue;
        float distSq = (dx * MapData.CellSize) * (dx * MapData.CellSize) + (dz * MapData.CellSize) * (dz * MapData.CellSize);
        if (distSq > rSq) continue;
        if (IsRoadOrBridgeCell(map.Cells[nz, nx])) return true;
      }
    }
    return false;
  }

  private static bool IsBridgeNear(MapData map, Vec3 pos, float radiusMeters = 8f) {
    int rCells = Math.Max(1, (int)MathF.Ceiling(radiusMeters / MapData.CellSize));
    Point center = map.GetIndex(pos);
    float rSq = radiusMeters * radiusMeters;
    for (int dz = -rCells; dz <= rCells; dz++) {
      for (int dx = -rCells; dx <= rCells; dx++) {
        int nx = center.X + dx, nz = center.Z + dz;
        if (!map.IsWithinBounds(nx, nz)) continue;
        float distSq = (dx * MapData.CellSize) * (dx * MapData.CellSize) + (dz * MapData.CellSize) * (dz * MapData.CellSize);
        if (distSq > rSq) continue;
        if (IsBridgeCell(map.Cells[nz, nx])) return true;
      }
    }
    return false;
  }

  private static bool HasBuildingNear(MapData map, Vec3 pos, float radiusMeters) {
    int rCells = Math.Max(1, (int)MathF.Ceiling(radiusMeters / MapData.CellSize));
    Point center = map.GetIndex(pos);
    float rSq = radiusMeters * radiusMeters;
    for (int dz = -rCells; dz <= rCells; dz++) {
      for (int dx = -rCells; dx <= rCells; dx++) {
        int nx = center.X + dx, nz = center.Z + dz;
        if (!map.IsWithinBounds(nx, nz)) continue;
        float distSq = (dx * MapData.CellSize) * (dx * MapData.CellSize) + (dz * MapData.CellSize) * (dz * MapData.CellSize);
        if (distSq > rSq) continue;
        MapTerrainCell c = map.Cells[nz, nx];
        if (c.HasBuilding && c.BuildingMask == TerrainMaskFlags.Impassable) return true;
        if (SplatMapInfo.IsDestroyedBuilding(c.TerrainMask)) return true;
      }
    }
    return false;
  }

  private static bool HasHardObstacleNear(MapData map, Vec3 pos, float radiusMeters, bool forbidBuildings) {
    int rCells = Math.Max(1, (int)MathF.Ceiling(radiusMeters / MapData.CellSize));
    Point center = map.GetIndex(pos);
    float rSq = radiusMeters * radiusMeters;
    for (int dz = -rCells; dz <= rCells; dz++) {
      for (int dx = -rCells; dx <= rCells; dx++) {
        int nx = center.X + dx, nz = center.Z + dz;
        if (!map.IsWithinBounds(nx, nz)) return true;
        float distSq = (dx * MapData.CellSize) * (dx * MapData.CellSize) + (dz * MapData.CellSize) * (dz * MapData.CellSize);
        if (distSq > rSq) continue;
        MapTerrainCell c = map.Cells[nz, nx];
        if (IsBridgeCell(c)) continue;
        TerrainMaskFlags m = c.TerrainMask;
        if (SplatMapInfo.IsImpassable(m) || SplatMapInfo.IsMapBoundary(m) || SplatMapInfo.IsDeepWater(m) || SplatMapInfo.IsDestroyedBuilding(m)) {
          return true;
        }
        if (forbidBuildings && c.HasBuilding && c.BuildingMask == TerrainMaskFlags.Impassable) {
          return true;
        }
      }
    }
    return false;
  }

  private static bool IsHexWalkable(
    MapData map,
    EncounterBoundary boundary,
    Vec3 hexPos,
    bool isVehicle,
    bool strictBuildings,
    bool strictVehicleForest
  ) {
    if (!map.IsWithinBounds(hexPos) || !boundary.IsInEncounterBounds(hexPos)) return false;
    MapTerrainCell cell = map.GetCellAt(hexPos);
    if (cell == MapData.InvalidCell) return false;

    bool onBridge = IsBridgeCell(cell) || IsBridgeNear(map, hexPos, 6f);
    bool onRoad = IsRoadOrBridgeCell(cell) || IsRoadNear(map, hexPos, 6f);

    TerrainMaskFlags tm = cell.TerrainMask;
    if (SplatMapInfo.IsMapBoundary(tm) || SplatMapInfo.IsDestroyedBuilding(tm)) {
      return false;
    }
    // Bridges span impassable gorges/riverbanks and deep water safely
    if (!onBridge && (SplatMapInfo.IsImpassable(tm) || SplatMapInfo.IsDeepWater(tm))) {
      return false;
    }
    if (!onBridge && cell.HasBuilding && cell.BuildingMask == TerrainMaskFlags.Impassable) {
      return false;
    }

    // Do not reject bridge decks or narrow roads due to adjacent guardrails/parapets within 10m
    if (strictBuildings && !onBridge && !onRoad && HasHardObstacleNear(map, hexPos, 10f, forbidBuildings: true)) {
      return false;
    }

    // Reject locally steep cells on non-bridge ground so waypoints never land on jagged cliffs
    if (!onBridge) {
      float localMaxGrade = isVehicle ? (strictVehicleForest ? 0.52f : 0.68f) : (strictBuildings ? 0.72f : 0.80f);
      if (HasSteepSlopeAtCell(map, hexPos, localMaxGrade)) {
        return false;
      }
    }

    if (isVehicle && !onBridge && !onRoad) {
      if (strictVehicleForest && SplatMapInfo.IsForest(tm)) return false;
      DesignMaskInfo mask = map.GetPriorityDesignMask(cell);
      if (mask != null && (mask.MoveCostTrackedAssault >= 50f || mask.MoveCostWheeledAssault >= 50f)) {
        if (strictVehicleForest || SplatMapInfo.IsImpassable(tm) || SplatMapInfo.IsDeepWater(tm)) return false;
      }
    } else if (!onBridge && !onRoad) {
      DesignMaskInfo mask = map.GetPriorityDesignMask(cell);
      if (mask != null && mask.MoveCostMechLight >= 50f) return false;
    }

    return true;
  }

  private static bool HasSteepBlockerBetween(MapData map, Vec3 from, Vec3 to, float maxCellGrade) {
    Point idx1 = map.GetIndex(from);
    Point idx2 = map.GetIndex(to);
    if (!map.IsWithinBounds(idx1) || !map.IsWithinBounds(idx2)) return true;

    List<Point> line = BresenhamLineUtil.BresenhamLine(idx1, idx2);
    if (line.Count < 2) return false;

    Point endPt = line[^1];
    MapTerrainCell endCell = map.GetCellAt(endPt);
    bool endOnBridge = IsBridgeCell(endCell) || IsBridgeNear(map, to, 6f);

    if (!endOnBridge) {
      float endH = endCell.CachedHeight;
      for (int i = -1; i <= 1; i++) {
        for (int j = -1; j <= 1; j++) {
          if (i == 0 && j == 0) continue;
          int nx = endPt.X + i, nz = endPt.Z + j;
          if (!map.IsWithinBounds(nx, nz)) continue;
          MapTerrainCell nc = map.GetCellAt(nx, nz);
          if (IsBridgeCell(nc)) continue;
          float delta = (i != 0 && j != 0) ? PathNodeGrid.CellDeltaDiag : PathNodeGrid.CellDelta;
          if (MathF.Abs(nc.CachedHeight - endH) / delta > maxCellGrade) return true;
        }
      }
    }

    float prevH = map.GetCellAt(line[0]).CachedHeight;
    for (int k = 1; k < line.Count; k++) {
      Point prev = line[k - 1];
      Point cur = line[k];
      MapTerrainCell c = map.GetCellAt(cur);
      bool bridge = IsBridgeCell(c);
      if (!bridge && (SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsDeepWater(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask))) {
        return true;
      }
      if (!bridge && c.HasBuilding && c.BuildingMask == TerrainMaskFlags.Impassable) {
        return true;
      }
      float curH = c.CachedHeight;
      float delta = (cur.X != prev.X && cur.Z != prev.Z) ? PathNodeGrid.CellDeltaDiag : PathNodeGrid.CellDelta;
      // Bridges smoothly connect approaches; allow slight deck-step transition when entering/leaving bridge cells
      float limit = bridge || IsBridgeCell(map.GetCellAt(prev)) ? MathF.Max(maxCellGrade, 1.1f) : maxCellGrade;
      if (MathF.Abs(curH - prevH) / delta > limit) return true;
      prevH = curH;
    }
    return false;
  }

  private static bool IsStepTraversable(
    MapData map,
    EncounterBoundary boundary,
    Vec3 fromWorld,
    Vec3 toWorld,
    bool isVehicle,
    bool strictMode
  ) {
    if (!IsHexWalkable(map, boundary, toWorld, isVehicle, strictBuildings: strictMode, strictVehicleForest: strictMode)) {
      return false;
    }

    float maxCellGrade = isVehicle
      ? (strictMode ? 0.52f : 0.72f)
      : (strictMode ? 0.72f : 0.84f);
    float maxHexGrade = isVehicle
      ? (strictMode ? 0.36f : 0.55f)
      : (strictMode ? 0.55f : 0.72f);

    float fromH = map.GetLerpedHeightAt(fromWorld);
    float toH = map.GetLerpedHeightAt(toWorld);
    float flatDist = MathF.Max(1f, fromWorld.FlatDistTo(toWorld));
    if (MathF.Abs(toH - fromH) / flatDist > maxHexGrade) return false;

    if (HasSteepBlockerBetween(map, fromWorld, toWorld, maxCellGrade)) return false;
    if (HasSteepBlockerBetween(map, toWorld, fromWorld, maxCellGrade)) return false;

    return true;
  }

  private static float ComputeStepCost(
    MapData map,
    EncounterBoundary boundary,
    HexGrid hexGrid,
    HexPoint3 toHex,
    Vec3 fromWorld,
    Vec3 toWorld,
    bool isVehicle,
    PathPlanContext ctx
  ) {
    float flatDist = fromWorld.FlatDistTo(toWorld);
    MapTerrainCell cell = map.GetCellAt(toWorld);
    bool isBridge = IsBridgeCell(cell) || IsBridgeNear(map, toWorld, 6f);
    bool isRoad = isBridge || IsRoadNear(map, toWorld, 8f);

    float mult;
    if (isBridge) {
      mult = 0.45f; // Strongly prefer bridges over wading across rivers
    } else if (isRoad) {
      mult = 0.55f; // Strong preference for nearby roads without huge backwards detours
    } else if (SplatMapInfo.IsWater(cell.TerrainMask)) {
      mult = isVehicle ? 4.2f : 2.1f; // Shallow water is walkable for mechs (good for flanking fords), avoided by vehicles when bridges/roads exist
    } else if (SplatMapInfo.IsRough(cell.TerrainMask)) {
      mult = isVehicle ? 2.4f : 1.75f;
    } else if (SplatMapInfo.IsForest(cell.TerrainMask)) {
      mult = isVehicle ? 4.5f : 1.55f;
    } else {
      mult = 1.0f;
    }

    // Smooth slope penalty so routes naturally follow valleys and gentle passes
    float fromH = map.GetLerpedHeightAt(fromWorld);
    float toH = map.GetLerpedHeightAt(toWorld);
    float grade = MathF.Abs(toH - fromH) / MathF.Max(1f, flatDist);
    mult += grade * (isRoad ? 1.0f : 3.0f);

    // Building / base avoidance buffer (bridges & roads running past a base stay cheap)
    if (!isBridge) {
      if (HasBuildingNear(map, toWorld, 24f)) {
        mult += isRoad ? 0.35f : 3.5f;
      } else if (!isRoad && HasBuildingNear(map, toWorld, 48f)) {
        mult += 1.25f;
      }
    }

    // Mild cliff-hugging avoidance on off-road ground
    if (!isRoad && !isBridge) {
      int blockedNeighbors = 0;
      for (int d = 0; d < 6; d++) {
        Vec3 nPos = hexGrid.HexPoint3ToCartesianWorld(toHex.Step(d));
        if (!map.IsWithinBounds(nPos) || !boundary.IsInEncounterBounds(nPos)) {
          blockedNeighbors++;
          continue;
        }
        MapTerrainCell nc = map.GetCellAt(nPos);
        if (SplatMapInfo.IsImpassable(nc.TerrainMask) || SplatMapInfo.IsDeepWater(nc.TerrainMask) || (nc.HasBuilding && nc.BuildingMask == TerrainMaskFlags.Impassable)) {
          blockedNeighbors++;
        }
      }
      if (blockedNeighbors >= 2) {
        mult += 0.35f * blockedNeighbors;
      }
    }

    // Gentle corridor affinity: keep each route near its intended flank unless terrain/buildings require detouring,
    // and ramp harder beyond 320m so sibling repulsion never triggers massive cross-map loops.
    if (ctx?.OriginalCorridor != null && ctx.OriginalCorridor.Count >= 2) {
      float dCorr = DistanceToPolyline2D(toWorld, ctx.OriginalCorridor);
      if (dCorr > 110f) {
        float mild = MathF.Min(1.2f, ((dCorr - 110f) / 210f) * 0.70f);
        float far = dCorr > 320f ? MathF.Min(2.4f, ((dCorr - 320f) / 180f) * 1.40f) : 0f;
        mult += mild + far;
      }
    }

    // Sibling route separation: repel from hexes already claimed by earlier routes on this map
    // until within ConvergenceFreeRadius (~260m) of the shared goal so routes stay distinct until the choke/staging area.
    if (ctx?.SharedRouteHexUsage != null && ctx.SharedRouteHexUsage.TryGetValue(toHex, out int usage) && usage > 0) {
      float distToGoal = toWorld.FlatDistTo(ctx.ConvergenceGoal);
      if (distToGoal > ctx.ConvergenceFreeRadius) {
        float ramp = Math.Clamp((distToGoal - ctx.ConvergenceFreeRadius) / 140f, 0f, 1f);
        mult += ramp * MathF.Min(1.9f, 1.05f * usage);
      }
    }

    // Avoid routing enemy columns right through or behind the player's starting spawn (unless staging itself is right there)
    if (ctx?.PlayerSpawn != null && ctx.PlayerAvoidRadius > 0f) {
      float dPlayer = toWorld.FlatDistTo(ctx.PlayerSpawn.Value);
      float distToGoal = toWorld.FlatDistTo(ctx.ConvergenceGoal);
      if (dPlayer < ctx.PlayerAvoidRadius && distToGoal > 180f) {
        float prox = 1f - (dPlayer / ctx.PlayerAvoidRadius);
        mult += 0.8f + prox * 3.2f;
      }
    }

    return flatDist * mult;
  }

  private static float DistanceToPolyline2D(Vec3 p, List<Vec3> poly) {
    float best = float.MaxValue;
    for (int i = 0; i < poly.Count - 1; i++) {
      float d = PointToSegmentDist2D(p, poly[i], poly[i + 1]);
      if (d < best) best = d;
    }
    return best;
  }

  private static HexPoint3 SnapToNearestWalkableHex(
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    Vec3 rawPos,
    bool isVehicle,
    bool preferRoad,
    int maxRing = 10
  ) {
    HexPoint3 center = hexGrid.GetClosestHexPoint3OnGrid(rawPos);
    Vec3 centerWorld = hexGrid.HexPoint3ToCartesianWorld(center);

    foreach (bool strict in new[] { true, false }) {
      if (IsHexWalkable(map, boundary, centerWorld, isVehicle, strict, strict)) {
        bool centerRoad = IsRoadNear(map, centerWorld, 8f);
        if (!preferRoad || centerRoad || maxRing <= 0) return center;
      }

      HexPoint3 best = center;
      float bestScore = float.MaxValue;
      bool found = false;

      for (int ring = 0; ring <= maxRing; ring++) {
        List<Vec3> ringPts = hexGrid.GetGridPointsAroundPointWithinRadius(rawPos, ring);
        foreach (Vec3 rp in ringPts) {
          HexPoint3 hp = hexGrid.GetClosestHexPoint3OnGrid(rp);
          Vec3 hw = hexGrid.HexPoint3ToCartesianWorld(hp);
          if (!IsHexWalkable(map, boundary, hw, isVehicle, strict, strict)) continue;
          int deg = 0;
          for (int d = 0; d < 6; d++) {
            Vec3 nw = hexGrid.HexPoint3ToCartesianWorld(hp.Step(d));
            if (IsStepTraversable(map, boundary, hw, nw, isVehicle, strict)) deg++;
          }
          if (deg < 2 && strict) continue;

          float dist = hw.FlatDistTo(rawPos);
          float score = dist;
          if (preferRoad && IsRoadNear(map, hw, 8f) && dist <= 72f) score -= 36f;
          if (HasBuildingNear(map, hw, 24f)) score += 60f;
          if (SplatMapInfo.IsWater(map.GetCellAt(hw).TerrainMask) && !IsBridgeNear(map, hw, 6f)) score += 50f;
          if (score < bestScore) {
            bestScore = score;
            best = hp;
            found = true;
          }
        }
        if (found && ring >= 2) break;
      }
      if (found) return best;
    }

    return center;
  }

  // ------------------------------------------------------------------
  // Road-, Bridge-, Terrain-, and Building-Aware A* Pathfinder
  // ------------------------------------------------------------------

  private static List<Vec3> FindSmartAStarPath(
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    Vec3 startWorld,
    Vec3 goalWorld,
    bool isVehicle,
    bool strictMode,
    PathPlanContext ctx = null,
    int maxPops = 45000
  ) {
    HexPoint3 startHex = hexGrid.GetClosestHexPoint3OnGrid(startWorld);
    HexPoint3 goalHex = hexGrid.GetClosestHexPoint3OnGrid(goalWorld);
    Vec3 startSnap = hexGrid.HexPoint3ToCartesianWorld(startHex);
    Vec3 goalSnap = hexGrid.HexPoint3ToCartesianWorld(goalHex);

    if (startHex == goalHex) {
      return IsHexWalkable(map, boundary, startSnap, isVehicle, strictBuildings: strictMode, strictVehicleForest: strictMode)
        ? new List<Vec3> { WithHeight(map, startSnap) }
        : null;
    }

    if (!IsHexWalkable(map, boundary, goalSnap, isVehicle, strictBuildings: strictMode, strictVehicleForest: strictMode)) {
      return null;
    }

    var open = new PriorityQueue<(HexPoint3 Hex, float G), float>();
    var bestG = new Dictionary<HexPoint3, float>(2048);
    var cameFrom = new Dictionary<HexPoint3, HexPoint3>(2048);

    const float MinMult = 0.45f; // Admissible heuristic bound matching bridge minimum cost multiplier
    bestG[startHex] = 0f;
    open.Enqueue((startHex, 0f), startSnap.FlatDistTo(goalSnap) * MinMult);

    HexPoint3? reachedGoal = null;
    float bestGoalG = float.MaxValue;
    int pops = 0;

    while (open.Count > 0) {
      var (curHex, curG) = open.Dequeue();
      pops++;
      if (pops > maxPops) break;
      if (curG > bestG[curHex] + 0.001f) continue;
      if (curG >= bestGoalG) continue;

      Vec3 curWorld = hexGrid.HexPoint3ToCartesianWorld(curHex);

      for (int d = 0; d < 6; d++) {
        HexPoint3 nbHex = curHex.Step(d);
        Vec3 nbWorld = hexGrid.HexPoint3ToCartesianWorld(nbHex);
        if (!IsStepTraversable(map, boundary, curWorld, nbWorld, isVehicle, strictMode)) continue;

        float stepCost = ComputeStepCost(map, boundary, hexGrid, nbHex, curWorld, nbWorld, isVehicle, ctx);
        float nextG = curG + stepCost;
        if (nextG >= bestGoalG) continue;
        if (bestG.TryGetValue(nbHex, out float prevG) && nextG >= prevG - 0.001f) continue;

        bestG[nbHex] = nextG;
        cameFrom[nbHex] = curHex;

        if (nbHex == goalHex) {
          if (nextG < bestGoalG) {
            bestGoalG = nextG;
            reachedGoal = nbHex;
          }
        } else {
          float distToGoal = nbWorld.FlatDistTo(goalSnap);
          float f = nextG + distToGoal * MinMult;
          open.Enqueue((nbHex, nextG), f);
        }
      }
    }

    if (!reachedGoal.HasValue) return null;

    var hexPath = new List<HexPoint3>();
    HexPoint3 trace = reachedGoal.Value;
    hexPath.Add(trace);
    while (cameFrom.TryGetValue(trace, out HexPoint3 prev)) {
      hexPath.Add(prev);
      trace = prev;
      if (trace == startHex) break;
    }
    hexPath.Reverse();

    var worldPath = new List<Vec3>(hexPath.Count);
    foreach (HexPoint3 hp in hexPath) {
      worldPath.Add(WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(hp)));
    }
    return worldPath;
  }

  private static HashSet<HexPoint3> ComputeLargestWalkableComponent(
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    bool isVehicle,
    bool strictMode
  ) {
    var visited = new HashSet<HexPoint3>(4096);
    HashSet<HexPoint3> largest = new();
    var queue = new Queue<HexPoint3>(1024);

    for (float z = boundary.SafeEnvelope.YMin; z <= boundary.SafeEnvelope.YMax; z += 24f) {
      for (float x = boundary.SafeEnvelope.XMin; x <= boundary.SafeEnvelope.XMax; x += 24f) {
        HexPoint3 seed = hexGrid.GetClosestHexPoint3OnGrid(new Vec3(x, 0f, z));
        if (visited.Contains(seed)) continue;
        Vec3 seedW = hexGrid.HexPoint3ToCartesianWorld(seed);
        if (!IsHexWalkable(map, boundary, seedW, isVehicle, strictBuildings: strictMode, strictVehicleForest: strictMode)) {
          visited.Add(seed);
          continue;
        }

        var comp = new HashSet<HexPoint3>();
        visited.Add(seed);
        comp.Add(seed);
        queue.Enqueue(seed);

        while (queue.Count > 0) {
          HexPoint3 cur = queue.Dequeue();
          Vec3 curW = hexGrid.HexPoint3ToCartesianWorld(cur);
          for (int d = 0; d < 6; d++) {
            HexPoint3 nb = cur.Step(d);
            if (visited.Contains(nb)) continue;
            Vec3 nbW = hexGrid.HexPoint3ToCartesianWorld(nb);
            if (!IsStepTraversable(map, boundary, curW, nbW, isVehicle, strictMode)) continue;
            visited.Add(nb);
            comp.Add(nb);
            queue.Enqueue(nb);
          }
        }

        if (comp.Count > largest.Count) {
          largest = comp;
        }
      }
    }
    return largest;
  }

  private static HexPoint3 SnapToComponent(MapData map, HexGrid hexGrid, Vec3 rawPos, HashSet<HexPoint3> comp, bool preferRoad) {
    HexPoint3 best = default;
    float bestScore = float.MaxValue;
    foreach (HexPoint3 hp in comp) {
      Vec3 hw = hexGrid.HexPoint3ToCartesianWorld(hp);
      float dist = hw.FlatDistTo(rawPos);
      float score = dist;
      if (preferRoad && IsRoadNear(map, hw, 8f) && dist <= 120f) score -= 40f;
      if (HasBuildingNear(map, hw, 24f)) score += 60f;
      if (score < bestScore) {
        bestScore = score;
        best = hp;
      }
    }
    return best;
  }

  private static Vec3 WithHeight(MapData map, Vec3 p) => new(p.X, map.GetLerpedHeightAt(p), p.Z);

  // ------------------------------------------------------------------
  // Route Auditing
  // ------------------------------------------------------------------

  private static (int cliffHits, int bldgHits) EvaluateChord(MapData map, Vec3 a, Vec3 b, bool isVehicle) {
    float dist = a.FlatDistTo(b);
    int samples = Math.Max(4, (int)MathF.Ceiling(dist / 12f));
    int cliffHits = 0, bldgHits = 0;
    float maxCellGrade = isVehicle ? 0.62f : 0.84f;
    float prevH = map.GetLerpedHeightAt(a);
    float stepLen = dist / samples;

    for (int s = 1; s < samples; s++) {
      float t = (float)s / samples;
      Vec3 p = new(a.X + (b.X - a.X) * t, 0f, a.Z + (b.Z - a.Z) * t);
      MapTerrainCell c = map.GetCellAt(p);
      bool bridge = IsBridgeCell(c) || IsBridgeNear(map, p, 6f);
      float curH = map.GetLerpedHeightAt(p);

      if (!bridge) {
        if (SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsDeepWater(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask)) {
          cliffHits++;
        } else if (stepLen > 1f && MathF.Abs(curH - prevH) / stepLen > maxCellGrade) {
          cliffHits++;
        }
        if (c.HasBuilding && c.BuildingMask == TerrainMaskFlags.Impassable) {
          bldgHits++;
        }
      }
      prevH = curH;
    }
    return (cliffHits, bldgHits);
  }

  private static RouteAuditMetrics AuditRoute(
    List<Vec3> worldPts,
    RouteDef def,
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary
  ) {
    var m = new RouteAuditMetrics { TotalPoints = worldPts.Count };

    for (int i = 0; i < worldPts.Count; i++) {
      Vec3 p = worldPts[i];
      bool bad = false;
      if (!map.IsWithinBounds(p) || !boundary.IsInEncounterBounds(p)) {
        m.OobPoints++;
        bad = true;
      } else {
        MapTerrainCell c = map.GetCellAt(p);
        bool bridge = IsBridgeCell(c) || IsBridgeNear(map, p, 6f);
        if (IsRoadNear(map, p, 8f)) m.RoadPoints++;
        if (!bridge && SplatMapInfo.IsWater(c.TerrainMask)) m.WaterPoints++;
        if (!bridge && HasBuildingNear(map, p, 10f) && !IsRoadNear(map, p, 6f)) {
          m.BuildingPoints++;
          bad = true;
        }
        if (!bridge && (SplatMapInfo.IsImpassable(c.TerrainMask) || SplatMapInfo.IsDeepWater(c.TerrainMask) || SplatMapInfo.IsMapBoundary(c.TerrainMask) || HasSteepSlopeAtCell(map, p, def.IsVehicleRoute ? 0.60f : 0.80f))) {
          m.CliffOrImpassablePoints++;
          bad = true;
        }
        if (def.IsVehicleRoute && !bridge && SplatMapInfo.IsForest(c.TerrainMask) && !IsRoadNear(map, p, 8f)) {
          m.ForestPointsOnVehicle++;
          bad = true;
        }
      }
      if (bad) m.BadPoints++;
    }

    int legCount = def.TransitType.Equals("Circuit", StringComparison.OrdinalIgnoreCase)
      ? worldPts.Count
      : Math.Max(0, worldPts.Count - 1);

    int roadSamples = 0, totalSamples = 0;
    for (int i = 0; i < legCount; i++) {
      Vec3 a = worldPts[i];
      Vec3 b = worldPts[(i + 1) % worldPts.Count];
      var (chCliff, chBldg) = EvaluateChord(map, a, b, def.IsVehicleRoute);
      if (chCliff > 0) m.ChordCliffHits++;
      if (chBldg > 0) m.ChordBuildingHits++;

      float dist = a.FlatDistTo(b);
      int steps = Math.Max(2, (int)MathF.Ceiling(dist / 24f));
      for (int s = 0; s <= steps; s++) {
        float t = (float)s / steps;
        Vec3 sp = new(a.X + (b.X - a.X) * t, 0f, a.Z + (b.Z - a.Z) * t);
        totalSamples++;
        if (IsRoadNear(map, sp, 12f)) roadSamples++;
      }

      var path = FindSmartAStarPath(map, hexGrid, boundary, a, b, def.IsVehicleRoute, strictMode: true)
        ?? FindSmartAStarPath(map, hexGrid, boundary, a, b, def.IsVehicleRoute, strictMode: false);
      if (path == null) m.UnreachableLegs++;
    }

    m.PathRoadFraction = totalSamples > 0 ? (float)roadSamples / totalSamples : 0f;
    return m;
  }

  private static bool HasSteepSlopeAtCell(MapData map, Vec3 p, float maxCellGrade) {
    Point idx = map.GetIndex(p);
    if (!map.IsWithinBounds(idx)) return true;
    MapTerrainCell center = map.GetCellAt(idx);
    if (IsBridgeCell(center)) return false;
    float h = center.CachedHeight;
    for (int dz = -1; dz <= 1; dz++) {
      for (int dx = -1; dx <= 1; dx++) {
        if (dx == 0 && dz == 0) continue;
        int nx = idx.X + dx, nz = idx.Z + dz;
        if (!map.IsWithinBounds(nx, nz)) continue;
        MapTerrainCell nc = map.GetCellAt(nx, nz);
        if (IsBridgeCell(nc)) continue;
        float delta = (dx != 0 && dz != 0) ? PathNodeGrid.CellDeltaDiag : PathNodeGrid.CellDelta;
        if (MathF.Abs(nc.CachedHeight - h) / delta > maxCellGrade) return true;
      }
    }
    return false;
  }

  // ------------------------------------------------------------------
  // Route Planning (OneWay, PingPong, and Multi-Leg Circuit)
  // ------------------------------------------------------------------

  private static bool TryPlanRoute(
    MapRouteInstance inst,
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    PathPlanContext ctx,
    out List<Vec3> plannedPoints,
    out List<Vec3> fullAStarPath
  ) {
    plannedPoints = null;
    fullAStarPath = null;
    int targetCount = inst.Def.PointGuids.Count;
    if (targetCount < 2 || inst.WorldPoints.Count < 2) return false;

    bool isVehicle = inst.Def.IsVehicleRoute;

    // Circuit routes: determine the patrol anchor stops, snap each to clean walkable ground,
    // and if there are intermediate waypoint slots between anchors (e.g. 9-point Circuit with 3 anchors),
    // run full road/bridge/building-aware A* on every leg so the circuit follows real bridges & roads!
    if (inst.Def.TransitType.Equals("Circuit", StringComparison.OrdinalIgnoreCase)) {
      List<(int anchorTargetIdx, Vec3 anchorRaw)> anchors = ResolveCircuitAnchors(inst);
      var snappedAnchors = new List<Vec3>(anchors.Count);
      for (int k = 0; k < anchors.Count; k++) {
        HexPoint3 hp = SnapToNearestWalkableHex(map, hexGrid, boundary, anchors[k].anchorRaw, isVehicle, preferRoad: true, maxRing: 6);
        snappedAnchors.Add(WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(hp)));
      }

      if (anchors.Count == targetCount) {
        plannedPoints = snappedAnchors;
        return true;
      }

      var result = new Vec3[targetCount];
      var combinedAStar = new List<Vec3>();

      for (int leg = 0; leg < anchors.Count; leg++) {
        int startIdx = anchors[leg].anchorTargetIdx;
        int nextIdx = anchors[(leg + 1) % anchors.Count].anchorTargetIdx;
        int slotsInLeg = ((nextIdx - startIdx + targetCount) % targetCount); // includes start, excludes end
        int legWaypoints = slotsInLeg + 1; // includes both start and end for DP

        Vec3 legStart = snappedAnchors[leg];
        Vec3 legEnd = snappedAnchors[(leg + 1) % anchors.Count];

        List<Vec3> legPath = FindSmartAStarPath(map, hexGrid, boundary, legStart, legEnd, isVehicle, strictMode: true)
          ?? FindSmartAStarPath(map, hexGrid, boundary, legStart, legEnd, isVehicle, strictMode: false);

        if (legPath == null || legPath.Count < 2) {
          HashSet<HexPoint3> mainComp = ComputeLargestWalkableComponent(map, hexGrid, boundary, isVehicle, strictMode: false);
          if (mainComp.Count > 0) {
            legStart = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(SnapToComponent(map, hexGrid, legStart, mainComp, preferRoad: true)));
            legEnd = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(SnapToComponent(map, hexGrid, legEnd, mainComp, preferRoad: true)));
            legPath = FindSmartAStarPath(map, hexGrid, boundary, legStart, legEnd, isVehicle, strictMode: false);
          }
        }

        List<Vec3> chosenLeg;
        if (legPath != null && legPath.Count >= 2) {
          combinedAStar.AddRange(legPath);
          chosenLeg = legPath.Count <= legWaypoints
            ? SelectEvenly(legPath, legWaypoints)
            : SelectOptimalWaypointsDP(map, legPath, legWaypoints, isVehicle);
        } else {
          // Never fabricate a straight line across unwalkable terrain for a failed circuit leg
          return false;
        }

        for (int s = 0; s < slotsInLeg; s++) {
          result[(startIdx + s) % targetCount] = chosenLeg[s];
        }
      }

      plannedPoints = result.ToList();
      fullAStarPath = combinedAStar;
      return true;
    }

    // OneWay / PingPong routes
    HexPoint3 startHex = SnapToNearestWalkableHex(map, hexGrid, boundary, inst.WorldPoints[0], isVehicle, preferRoad: isVehicle, maxRing: isVehicle ? 12 : 6);
    HexPoint3 endHex = SnapToNearestWalkableHex(map, hexGrid, boundary, inst.WorldPoints[^1], isVehicle, preferRoad: isVehicle, maxRing: isVehicle ? 12 : 6);
    Vec3 startPos = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(startHex));
    Vec3 endPos = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(endHex));

    List<Vec3> aStar = FindSmartAStarPath(map, hexGrid, boundary, startPos, endPos, isVehicle, strictMode: true, ctx: ctx)
      ?? FindSmartAStarPath(map, hexGrid, boundary, startPos, endPos, isVehicle, strictMode: false, ctx: ctx);

    if (aStar == null || aStar.Count < 2) {
      // Keep vehicle traversability mandatory for vehicle routes — never fall back to mech traversability
      HashSet<HexPoint3> mainComp = ComputeLargestWalkableComponent(map, hexGrid, boundary, isVehicle, strictMode: false);
      if (mainComp.Count > 0) {
        HexPoint3 sMain = SnapToComponent(map, hexGrid, inst.WorldPoints[0], mainComp, preferRoad: isVehicle);
        HexPoint3 eMain = SnapToComponent(map, hexGrid, inst.WorldPoints[^1], mainComp, preferRoad: isVehicle);
        startPos = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(sMain));
        endPos = WithHeight(map, hexGrid.HexPoint3ToCartesianWorld(eMain));
        aStar = FindSmartAStarPath(map, hexGrid, boundary, startPos, endPos, isVehicle, strictMode: true, ctx: ctx)
          ?? FindSmartAStarPath(map, hexGrid, boundary, startPos, endPos, isVehicle, strictMode: false, ctx: ctx);
      }
    }

    if (aStar == null || aStar.Count < 2) return false;

    fullAStarPath = aStar;

    if (targetCount == 2 || aStar.Count <= targetCount) {
      plannedPoints = SelectEvenly(aStar, targetCount);
      return true;
    }

    plannedPoints = SelectOptimalWaypointsDP(map, aStar, targetCount, isVehicle);
    return true;
  }

  private static List<(int anchorTargetIdx, Vec3 anchorRaw)> ResolveCircuitAnchors(MapRouteInstance inst) {
    int targetCount = inst.Def.PointGuids.Count;
    // Case 1: map file currently has only the base site anchors (e.g. indices 0, 3, 6 of a newly expanded 9-pt circuit)
    if (inst.LoadedIndices.Count < targetCount && inst.LoadedIndices.Count >= 2) {
      var list = new List<(int, Vec3)>(inst.LoadedIndices.Count);
      for (int i = 0; i < inst.LoadedIndices.Count; i++) {
        list.Add((inst.LoadedIndices[i], inst.WorldPoints[i]));
      }
      return list;
    }
    // Case 2: known 3-site patrol circuit (e.g. GuerillaWarfare Route_Hunter_Patrol) already expanded to 9 points
    if (inst.Def.Name.Equals("Route_Hunter_Patrol", StringComparison.Ordinal) && targetCount >= 6 && targetCount % 3 == 0) {
      int stride = targetCount / 3;
      return new List<(int, Vec3)> {
        (0, inst.WorldPoints[0]),
        (stride, inst.WorldPoints[stride]),
        (stride * 2, inst.WorldPoints[stride * 2])
      };
    }
    // Fallback: every existing point is an anchor
    var all = new List<(int, Vec3)>(inst.WorldPoints.Count);
    for (int i = 0; i < inst.WorldPoints.Count; i++) all.Add((i, inst.WorldPoints[i]));
    return all;
  }

  private static List<Vec3> SelectEvenly(List<Vec3> path, int count) {
    var result = new List<Vec3>(count);
    for (int k = 0; k < count; k++) {
      int idx = (int)MathF.Round((float)k * (path.Count - 1) / (count - 1));
      result.Add(path[Math.Clamp(idx, 0, path.Count - 1)]);
    }
    return result;
  }

  private static List<Vec3> SelectOptimalWaypointsDP(MapData map, List<Vec3> path, int n, bool isVehicle) {
    int m = path.Count;
    float idealSeg = (float)(m - 1) / (n - 1);

    float[,] segCost = new float[m, m];
    for (int a = 0; a < m - 1; a++) {
      for (int b = a + 1; b < m; b++) {
        float maxDev = 0f;
        for (int p = a + 1; p < b; p++) {
          float dev = PointToSegmentDist2D(path[p], path[a], path[b]);
          if (dev > maxDev) maxDev = dev;
        }

        var (cliffHits, bldgHits) = EvaluateChord(map, path[a], path[b], isVehicle);

        float segLen = b - a;
        float spacingPenalty = MathF.Abs(segLen - idealSeg) * 3.5f;
        if (segLen < MathF.Max(2f, idealSeg * 0.35f)) {
          spacingPenalty += 400f;
        }

        float obstaclePenalty = cliffHits * 1800f + bldgHits * 2500f;
        segCost[a, b] = (maxDev * maxDev * 0.25f) + obstaclePenalty + spacingPenalty;
      }
    }

    float[,] dp = new float[n, m];
    int[,] prev = new int[n, m];
    for (int k = 0; k < n; k++) {
      for (int i = 0; i < m; i++) {
        dp[k, i] = float.MaxValue / 4f;
        prev[k, i] = -1;
      }
    }
    dp[0, 0] = 0f;

    for (int k = 1; k < n; k++) {
      int minI = (k == n - 1) ? m - 1 : k;
      int maxI = (k == n - 1) ? m - 1 : m - (n - k);
      for (int i = minI; i <= maxI; i++) {
        float best = float.MaxValue / 4f;
        int bestA = -1;
        int minA = (k == 1) ? 0 : k - 1;
        for (int a = minA; a < i; a++) {
          float cand = dp[k - 1, a] + segCost[a, i];
          if (k < n - 1 && IsRoadNear(map, path[i], 8f)) cand -= 20f;
          if (cand < best) {
            best = cand;
            bestA = a;
          }
        }
        dp[k, i] = best;
        prev[k, i] = bestA;
      }
    }

    int[] chosen = new int[n];
    chosen[n - 1] = m - 1;
    for (int k = n - 1; k >= 1; k--) {
      int p = prev[k, chosen[k]];
      if (p < 0) return SelectEvenly(path, n);
      chosen[k - 1] = p;
    }

    var result = new List<Vec3>(n);
    for (int k = 0; k < n; k++) result.Add(path[chosen[k]]);
    return result;
  }

  private static float PointToSegmentDist2D(Vec3 p, Vec3 a, Vec3 b) {
    float abx = b.X - a.X, abz = b.Z - a.Z;
    float lenSq = abx * abx + abz * abz;
    if (lenSq < 0.0001f) return p.FlatDistTo(a);
    float t = Math.Clamp(((p.X - a.X) * abx + (p.Z - a.Z) * abz) / lenSq, 0f, 1f);
    float cx = a.X + abx * t, cz = a.Z + abz * t;
    float dx = p.X - cx, dz = p.Z - cz;
    return MathF.Sqrt(dx * dx + dz * dz);
  }

  // ------------------------------------------------------------------
  // JSONC Loading & Saving
  // ------------------------------------------------------------------

  private static string ResolveBuildsRoot(string buildsDirArg) {
    if (!string.IsNullOrWhiteSpace(buildsDirArg)) {
      // Never silently fall back to MissionControl's own builds when an explicit --builds-dir was supplied
      return Directory.Exists(buildsDirArg) ? Path.GetFullPath(buildsDirArg) : null;
    }
    string dir = AppContext.BaseDirectory;
    for (int i = 0; i < 8 && dir != null; i++) {
      string cand = Path.Combine(dir, "contractTypeBuilds");
      if (Directory.Exists(cand)) return cand;
      dir = Directory.GetParent(dir)?.FullName;
    }
    string cwdCand = Path.Combine(Directory.GetCurrentDirectory(), "contractTypeBuilds");
    if (Directory.Exists(cwdCand)) return cwdCand;
    string mcCand = Path.Combine(Directory.GetCurrentDirectory(), "MissionControl", "contractTypeBuilds");
    if (Directory.Exists(mcCand)) return mcCand;
    return null;
  }

  private static JsonDocument ParseJsonc(string path) {
    string raw = File.ReadAllText(path);
    return JsonDocument.Parse(raw, new JsonDocumentOptions {
      CommentHandling = JsonCommentHandling.Skip,
      AllowTrailingCommas = true
    });
  }

  private static List<RouteDef> LoadRouteDefs(string commonPath, out Dictionary<string, string> nodeNameByGuid) {
    using JsonDocument doc = ParseJsonc(commonPath);
    var routes = new List<RouteDef>();
    var vehicleRouteGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    nodeNameByGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var guidMap = nodeNameByGuid;

    void Scan(JsonElement arr, string chunkName) {
      foreach (JsonElement node in arr.EnumerateArray()) {
        string type = node.TryGetProperty("Type", out var tEl) ? (tEl.GetString() ?? "") : "";
        string subType = node.TryGetProperty("SubType", out var stEl) ? (stEl.GetString() ?? "") : "";
        string name = node.TryGetProperty("Name", out var nEl) ? (nEl.GetString() ?? "") : "";
        string guid = node.TryGetProperty("Guid", out var gNodeEl) ? (gNodeEl.GetString() ?? "") : "";
        if (!string.IsNullOrEmpty(guid) && !string.IsNullOrEmpty(name)) {
          guidMap[guid] = name;
        }

        if (type == "Navigation" && subType == "Route") {
          var rd = new RouteDef {
            Name = name,
            ChunkName = chunkName,
            Guid = node.TryGetProperty("Guid", out var gEl) ? (gEl.GetString() ?? "") : "",
            TransitType = node.TryGetProperty("TransitType", out var ttEl) ? (ttEl.GetString() ?? "OneWay") : "OneWay"
          };
          if (node.TryGetProperty("RoutePointGuids", out var guidsEl)) {
            foreach (JsonElement g in guidsEl.EnumerateArray()) {
              rd.PointGuids.Add(g.GetString() ?? "");
            }
          }
          routes.Add(rd);
        } else if (type == "Spawner") {
          string hint = node.TryGetProperty("SpawnUnitTypeHint", out var hEl) ? (hEl.GetString() ?? "") : "";
          if (hint.Equals("Vehicle", StringComparison.OrdinalIgnoreCase) && node.TryGetProperty("AI", out var aiEl)) {
            foreach (JsonElement ai in aiEl.EnumerateArray()) {
              if (ai.TryGetProperty("Type", out var at) && at.GetString() == "SetPatrolRoute"
                && ai.TryGetProperty("RouteGuid", out var rg)) {
                vehicleRouteGuids.Add(rg.GetString() ?? "");
              }
            }
          }
        }

        if (node.TryGetProperty("Children", out var childrenEl) && childrenEl.ValueKind == JsonValueKind.Array) {
          Scan(childrenEl, type == "Chunk" ? name : chunkName);
        }
      }
    }

    if (doc.RootElement.TryGetProperty("Chunks", out var chunksEl)) {
      Scan(chunksEl, "");
    }

    foreach (RouteDef r in routes) {
      if (vehicleRouteGuids.Contains(r.Guid)) r.IsVehicleRoute = true;
    }
    return routes;
  }

  private static string ResolveTargetNameFromPath(string path, Dictionary<string, string> nodeNameByGuid) {
    MatchCollection nameMatches = Regex.Matches(path, @"@\.Name == '([^']+)'");
    if (nameMatches.Count > 0) return nameMatches[^1].Groups[1].Value;
    MatchCollection guidMatches = Regex.Matches(path, @"@\.Guid == '([^']+)'");
    if (guidMatches.Count > 0 && nodeNameByGuid != null
      && nodeNameByGuid.TryGetValue(guidMatches[^1].Groups[1].Value, out string resolved)) {
      return resolved;
    }
    return null;
  }

  private static List<MapRouteInstance> LoadMapRouteInstances(string mapFile, List<RouteDef> routeDefs, Dictionary<string, string> nodeNameByGuid) {
    using JsonDocument doc = ParseJsonc(mapFile);
    string layerId = doc.RootElement.GetProperty("EncounterLayerId").GetString() ?? "";
    string mapId = layerId.Split('.')[0];

    RectF boundary = new(-950f, -950f, 1900f, 1900f);
    var routeByName = routeDefs.ToDictionary(r => r.Name, StringComparer.Ordinal);
    var result = new List<MapRouteInstance>();

    if (!doc.RootElement.TryGetProperty("Overrides", out var overridesEl)) return result;

    foreach (JsonElement ov in overridesEl.EnumerateArray()) {
      string path = ov.TryGetProperty("Path", out var pEl) ? (pEl.GetString() ?? "") : "";
      if (path.Contains("EncounterBoundaryRect", StringComparison.Ordinal) && ov.TryGetProperty("Value", out var val)) {
        Vec3 pos = ReadVec3(val, "Position");
        float w = val.TryGetProperty("Width", out var wEl) ? wEl.GetSingle() : 1900f;
        float l = val.TryGetProperty("Length", out var lEl) ? lEl.GetSingle() : 1900f;
        boundary = new RectF(pos.X - w * 0.5f, pos.Z - l * 0.5f, w, l);
      }
    }

    foreach (JsonElement ov in overridesEl.EnumerateArray()) {
      string path = ov.TryGetProperty("Path", out var pEl) ? (pEl.GetString() ?? "") : "";
      if (!ov.TryGetProperty("Value", out var val) || !val.TryGetProperty("RoutePointPositions", out var rpp)) continue;

      string routeName = ResolveTargetNameFromPath(path, nodeNameByGuid);
      if (string.IsNullOrEmpty(routeName) || !routeByName.TryGetValue(routeName, out RouteDef def)) continue;

      Vec3 rootPos = ReadVec3(val, "Position");
      bool usesWorldObj = false;
      var worldPts = new List<Vec3>();
      var loadedIndices = new List<int>();

      for (int idx = 0; idx < def.PointGuids.Count; idx++) {
        string guid = def.PointGuids[idx];
        if (!rpp.TryGetProperty(guid, out var ptEl)) continue;
        if (ptEl.TryGetProperty("Type", out var ptTypeEl) && ptEl.TryGetProperty("Value", out var ptValEl)) {
          usesWorldObj = true;
          Vec3 v = ReadRawVec3(ptValEl);
          bool isLocal = string.Equals(ptTypeEl.GetString(), "Local", StringComparison.OrdinalIgnoreCase);
          worldPts.Add(isLocal ? rootPos + v : v);
        } else {
          Vec3 offset = ReadRawVec3(ptEl);
          worldPts.Add(rootPos + offset);
        }
        loadedIndices.Add(idx);
      }

      if (worldPts.Count >= 2) {
        result.Add(new MapRouteInstance {
          FilePath = mapFile,
          FileName = Path.GetFileName(mapFile),
          MapId = mapId,
          Boundary = boundary,
          Def = def,
          RootPos = rootPos,
          UsesWorldPointObjects = usesWorldObj,
          WorldPoints = worldPts,
          LoadedIndices = loadedIndices
        });
      }
    }

    return result;
  }

  private static Vec3 ReadVec3(JsonElement parent, string propName) {
    if (!parent.TryGetProperty(propName, out var el)) return Vec3.Zero;
    if (el.TryGetProperty("Value", out var valEl)) return ReadRawVec3(valEl);
    return ReadRawVec3(el);
  }

  private static Vec3 ReadRawVec3(JsonElement el) {
    float x = el.TryGetProperty("x", out var xEl) ? xEl.GetSingle() : 0f;
    float y = el.TryGetProperty("y", out var yEl) ? yEl.GetSingle() : 0f;
    float z = el.TryGetProperty("z", out var zEl) ? zEl.GetSingle() : 0f;
    return new Vec3(x, y, z);
  }

  private static void ApplyUpdatesToMapFile(
    string mapFile,
    List<MapRouteInstance> instances,
    Dictionary<string, (Vec3 newRoot, List<Vec3> newPoints)> updates,
    Dictionary<string, string> nodeNameByGuid
  ) {
    string raw = File.ReadAllText(mapFile);
    string eol = raw.Contains("\r\n") ? "\r\n" : "\n";

    JsonNode rootNode = JsonNode.Parse(raw, documentOptions: new JsonDocumentOptions {
      CommentHandling = JsonCommentHandling.Skip,
      AllowTrailingCommas = true
    })!;

    JsonArray overrides = rootNode["Overrides"]!.AsArray();
    var instByName = instances.ToDictionary(i => i.Def.Name, StringComparer.Ordinal);

    foreach (JsonNode ovNode in overrides) {
      if (ovNode is not JsonObject ovObj) continue;
      string path = ovObj["Path"]?.GetValue<string>() ?? "";
      string routeName = ResolveTargetNameFromPath(path, nodeNameByGuid);
      if (string.IsNullOrEmpty(routeName)) continue;
      if (!updates.TryGetValue(routeName, out var upd)) continue;
      if (!instByName.TryGetValue(routeName, out var inst)) continue;

      JsonObject valObj = ovObj["Value"]!.AsObject();
      JsonObject posVal = valObj["Position"]!["Value"]!.AsObject();
      posVal["x"] = Math.Round(upd.newRoot.X, 3);
      posVal["y"] = Math.Round(upd.newRoot.Y, 3);
      posVal["z"] = Math.Round(upd.newRoot.Z, 3);

      var newRpp = new JsonObject();
      for (int i = 0; i < inst.Def.PointGuids.Count; i++) {
        string guid = inst.Def.PointGuids[i];
        Vec3 wp = upd.newPoints[i];
        if (inst.UsesWorldPointObjects) {
          newRpp[guid] = new JsonObject {
            ["Type"] = "World",
            ["Value"] = new JsonObject {
              ["x"] = Math.Round(wp.X, 3),
              ["y"] = 0,
              ["z"] = Math.Round(wp.Z, 3)
            }
          };
        } else {
          Vec3 rel = wp - upd.newRoot;
          newRpp[guid] = new JsonObject {
            ["x"] = Math.Round(rel.X, 3),
            ["y"] = 0,
            ["z"] = Math.Round(rel.Z, 3)
          };
        }
      }
      valObj["RoutePointPositions"] = newRpp;
    }

    string serialized = rootNode.ToJsonString(new JsonSerializerOptions {
      WriteIndented = true,
      Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
    if (eol == "\n") {
      serialized = serialized.Replace("\r\n", "\n");
    } else if (!serialized.Contains("\r\n")) {
      serialized = serialized.Replace("\n", "\r\n");
    }
    string tempFile = mapFile + ".tmp";
    File.WriteAllText(tempFile, serialized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    File.Move(tempFile, mapFile, overwrite: true);
  }

  private static MapAnchors LoadMapAnchors(string mapFile, Dictionary<string, string> nodeNameByGuid) {
    var anchors = new MapAnchors();
    using JsonDocument doc = ParseJsonc(mapFile);
    if (!doc.RootElement.TryGetProperty("Overrides", out var overridesEl)) return anchors;

    foreach (JsonElement ov in overridesEl.EnumerateArray()) {
      string path = ov.TryGetProperty("Path", out var pEl) ? (pEl.GetString() ?? "") : "";
      if (!ov.TryGetProperty("Value", out var val) || val.ValueKind != JsonValueKind.Object) continue;
      if (!val.TryGetProperty("Position", out _)) continue;
      string name = ResolveTargetNameFromPath(path, nodeNameByGuid);
      if (string.IsNullOrEmpty(name)) continue;
      Vec3 pos = ReadVec3(val, "Position");

      if (name == "Spawner_PlayerLance") anchors.PlayerSpawn = pos;
      else if (name == "Region_Staging") anchors.Staging = pos;
      else if (name == "Region_Extraction") anchors.Extraction = pos;
      else if (name.StartsWith("Spawner_Enemy_", StringComparison.Ordinal)) anchors.EnemyWaveStarts.Add((name, pos));
      else if (name.StartsWith("Region_Steal_Leopard_", StringComparison.Ordinal)) anchors.LeopardProps.Add((name, pos));
    }

    return anchors;
  }

  /// <summary>
  /// Checks defensive intercept fairness on maps where multiple OneWay routes converge on a shared staging/goal region
  /// (e.g. Hold the Line). Flags player spawns that sit too far from staging or the far lanes to realistically intercept,
  /// hot drops too close to enemy wave starts, evac zones overlapping player spawn, or routes swinging right over player spawn.
  /// </summary>
  private static int AuditMapInterceptFairness(
    string mapFileName,
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    List<MapRouteInstance> instances,
    MapAnchors anchors,
    Dictionary<string, List<Vec3>> polylinesByRoute
  ) {
    if (!anchors.PlayerSpawn.HasValue || !anchors.Staging.HasValue) return 0;
    var oneWayRoutes = instances
      .Where(i => i.Def.TransitType.Equals("OneWay", StringComparison.OrdinalIgnoreCase))
      .ToList();
    if (oneWayRoutes.Count < 2) return 0;

    Vec3 player = anchors.PlayerSpawn.Value;
    Vec3 staging = anchors.Staging.Value;
    var warnings = new List<string>();

    if (!IsHexWalkable(map, boundary, player, isVehicle: false, strictBuildings: true, strictVehicleForest: true)) {
      warnings.Add($"PlayerSpawn ({player.X:F0},{player.Z:F0}) not on clean walkable hex");
    }
    float terrainY = map.GetLerpedHeightAt(player);
    if (MathF.Abs(player.Y - terrainY) > 3f) {
      warnings.Add($"PlayerSpawn Y={player.Y:F1} differs from terrainY={terrainY:F1}");
    }

    float playerToStaging = player.FlatDistTo(staging);
    if (playerToStaging > 650f) {
      warnings.Add($"P->Staging={playerToStaging:F0}m (>650m)");
    }

    if (anchors.Extraction.HasValue) {
      float playerToEvac = player.FlatDistTo(anchors.Extraction.Value);
      if (playerToEvac < 150f) {
        warnings.Add($"P->Extraction={playerToEvac:F0}m (<150m overlap)");
      }
    }

    foreach (var (wName, wPos) in anchors.EnemyWaveStarts) {
      float dWave = player.FlatDistTo(wPos);
      if (dWave < 380f) {
        warnings.Add($"HotDrop {wName}={dWave:F0}m (<380m)");
      }
    }

    float worstIntercept = 0f;
    string worstRoute = "";
    foreach (MapRouteInstance inst in oneWayRoutes) {
      List<Vec3> pts = polylinesByRoute.TryGetValue(inst.Def.Name, out var pl) && pl.Count >= 2 ? pl : inst.WorldPoints;
      if (pts.Count < 2) continue;

      float[] cum = new float[pts.Count];
      for (int i = 1; i < pts.Count; i++) {
        cum[i] = cum[i - 1] + pts[i - 1].FlatDistTo(pts[i]);
      }
      float totalLen = cum[^1];

      float bestDist = float.MaxValue;
      float bestDistAlong = 0f;
      for (int i = 0; i < pts.Count - 1; i++) {
        Vec3 a = pts[i], b = pts[i + 1];
        float abx = b.X - a.X, abz = b.Z - a.Z;
        float lenSq = abx * abx + abz * abz;
        float t = lenSq > 0.0001f
          ? Math.Clamp(((player.X - a.X) * abx + (player.Z - a.Z) * abz) / lenSq, 0f, 1f)
          : 0f;
        float cx = a.X + abx * t, cz = a.Z + abz * t;
        float d = MathF.Sqrt((player.X - cx) * (player.X - cx) + (player.Z - cz) * (player.Z - cz));
        if (d < bestDist) {
          bestDist = d;
          bestDistAlong = cum[i] + MathF.Sqrt(lenSq) * t;
        }
      }

      float remToStaging = totalLen - bestDistAlong;
      if (bestDist > worstIntercept) {
        worstIntercept = bestDist;
        worstRoute = inst.Def.Name;
      }

      if (bestDist > 580f) {
        warnings.Add($"{inst.Def.Name} P->Closest={bestDist:F0}m (>580m, rem={remToStaging:F0}m)");
      } else if (bestDist > 420f && remToStaging < 320f) {
        warnings.Add($"{inst.Def.Name} late intercept P->Closest={bestDist:F0}m with only {remToStaging:F0}m left");
      }

      if (bestDist < 120f && remToStaging > 240f) {
        warnings.Add($"{inst.Def.Name} passes {bestDist:F0}m over/behind PlayerSpawn");
      }
    }

    if (warnings.Count == 0) {
      Console.WriteLine($"  [INTERCEPT OK  ] {mapFileName,-36} P->Staging={playerToStaging:F0}m | worstLane={worstRoute}({worstIntercept:F0}m)");
    } else {
      Console.WriteLine($"  [INTERCEPT WARN] {mapFileName,-36} P->Staging={playerToStaging:F0}m | {string.Join("; ", warnings)}");
    }

    return warnings.Count;
  }
}
