using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SpawnHarness;

/// <summary>
/// Exact port of MissionControl's PathFinderManager + SpawnNavigationMap + SpawnLanceLogic (new)
/// plus the pre-optimisation LegacySpawner for side-by-side comparison.
/// </summary>
public sealed class SpawnSession {
  public const float MaxSlopeForPathfinding = 39f;
  public const float MinMechWalkDistance = 95f;
  public const float UnwalkableStepCostThreshold = 99999f;
  public const float TargetZoneRadius = 25f;
  public const float MinUnitSpacingSqr = 13f * 13f;

  public MapData Map { get; }
  public HexGrid HexGrid { get; }
  public EncounterBoundary Boundary { get; }
  public PathNodeGrid ProbeGrid { get; }
  public PathNodeGrid LocalGrid { get; }
  public SpawnNavigationMap NavMap { get; }
  public List<Vec3> AllPlacedSpawns { get; } = new();
  public List<Vec3> PlacedLanceAnchors { get; } = new();

  // Telemetry
  public int LocalGridChecks;
  public int VanillaLongRangeCalls;
  public long VanillaLongRangeNodesPopped;
  public int LegacyRepChurnCount;
  public bool UseBounded60mLocalCheck;
  public bool UseSoftSpacing;

  private readonly List<Point> interveningScratch = new(32);

  public SpawnSession(MapData map, HexGrid hexGrid, EncounterBoundary boundary) {
    Map = map;
    HexGrid = hexGrid;
    Boundary = boundary;
    ProbeGrid = new PathNodeGrid(map, hexGrid, boundary);
    LocalGrid = new PathNodeGrid(map, hexGrid, boundary);
    NavMap = new SpawnNavigationMap(this);
  }

  public bool IsCellImpassableOrDeepWater(MapTerrainCell cell, bool allowTraversableStructureOverWater) {
    TerrainMaskFlags tm = cell.TerrainMask;
    TerrainMaskFlags bm = cell.HasBuilding ? cell.BuildingMask : TerrainMaskFlags.None;
    bool traversableOverWater = allowTraversableStructureOverWater && cell.IsBridgeOrWalkableStructure;
    return SplatMapInfo.IsImpassable(tm)
      || SplatMapInfo.IsImpassable(bm)
      || SplatMapInfo.IsMapBoundary(tm)
      || (SplatMapInfo.IsDeepWater(tm) && !traversableOverWater)
      || SplatMapInfo.IsDeepWater(bm);
  }

  public bool IsTraversableStructureCell(MapTerrainCell cell) =>
    cell.HasBuilding && cell.IsBridgeOrWalkableStructure;

  public bool EvaluateDrySpawnLive(Vec3 pos) {
    if (!Map.IsWithinBounds(pos)) return false;
    MapTerrainCell cell = Map.GetCellAt(pos);
    if (cell == null || cell == MapData.InvalidCell) return false;
    if (cell.CachedSteepness > MaxSlopeForPathfinding) return false;
    if (IsCellImpassableOrDeepWater(cell, allowTraversableStructureOverWater: false)) return false;
    if (cell.CachedHeight > cell.TerrainHeight + 50f) return false;
    return true;
  }

  public bool HasImpassableInterveningCells(Vec3 fromPos, Vec3 toPos, float maxSteepness) {
    Point fromIdx = Map.GetIndex(fromPos);
    Point toIdx = Map.GetIndex(toPos);
    if (!Map.IsWithinBounds(fromIdx) || !Map.IsWithinBounds(toIdx)) return true;
    List<Point> line = BresenhamLineUtil.BresenhamLine(fromIdx, toIdx, interveningScratch);
    for (int j = 1; j < line.Count - 1; j++) {
      Point cellIdx = line[j];
      if (!Map.IsWithinBounds(cellIdx)) return true;
      MapTerrainCell stepCell = Map.GetCellAt(cellIdx);
      if (stepCell == null) return true;
      if (IsCellImpassableOrDeepWater(stepCell, allowTraversableStructureOverWater: true)) return true;
      if (!IsTraversableStructureCell(stepCell) && stepCell.CachedSteepness > maxSteepness) return true;
    }
    return false;
  }

  public bool HasPathImpassableOrDeepWaterTiles(List<Vec3> path, Vec3 validityPosition) {
    if (path == null || path.Count == 0) return true;
    bool targetInBounds = Boundary.IsInEncounterBounds(validityPosition);
    float maxSteepness = MathF.Min(MaxSlopeForPathfinding, PathNodeGrid.CapMaxSteepness);
    float maxGrade = PathNodeGrid.CapMaxGrade;

    MapTerrainCell prevCell = null;
    Vec3 prevPosWithHeight = Vec3.Zero;

    for (int i = 0; i < path.Count; i++) {
      Vec3 pos = path[i];
      if (!Boundary.IsInEncounterBounds(pos)) {
        if (i < path.Count - 1 || targetInBounds) return true;
      }
      MapTerrainCell cell = Map.GetCellAt(pos);
      if (cell == null || cell == MapData.InvalidCell) return true;
      if (IsCellImpassableOrDeepWater(cell, allowTraversableStructureOverWater: true)) return true;
      bool isStruct = IsTraversableStructureCell(cell);
      if (!isStruct && cell.CachedSteepness > maxSteepness) return true;

      Vec3 posH = new(pos.X, cell.CachedHeight, pos.Z);
      if (i > 0 && prevCell != null) {
        float flatDist = prevPosWithHeight.FlatDistTo(posH);
        if (flatDist > 0.01f) {
          float realGrade = MathF.Abs(posH.Y - prevPosWithHeight.Y) / flatDist;
          if (realGrade > maxGrade) return true;
          if (HasImpassableInterveningCells(prevPosWithHeight, posH, maxSteepness)) return true;
          if (!isStruct) {
            float stepCost = ProbeGrid.GetTerrainModifiedCost(prevPosWithHeight, posH);
            if (stepCost >= UnwalkableStepCostThreshold) return true;
          } else if (ProbeGrid.FindBlockerReciprocal(prevPosWithHeight, posH)) {
            return true;
          }
        }
      }
      prevCell = cell;
      prevPosWithHeight = posH;
    }
    return false;
  }

  public bool HasValidNeighboursOnPreparedGrid(PathNodeGrid grid, PathNode startNode) {
    grid.UpdateBuild(1);
    float maxCost = MathF.Min(PathNodeGrid.SpiderMaxWalkDistance, MinMechWalkDistance);
    int count = 0;
    for (int i = 0; i < grid.Open.Count; i++) {
      float cost = grid.GetTerrainModifiedCost(startNode, grid.Open[i], maxCost);
      if (cost < maxCost) count++;
      if (count >= 2) return true;
    }
    return false;
  }

  public bool VerifyLocalPathing(Vec3 pos, Vec3 validityTarget, bool requireLocalFreePath) {
    if ((!requireLocalFreePath || UseBounded60mLocalCheck) && NavMap.TryGetCachedLocalNeighbours(pos, out bool cached)) {
      return cached;
    }

    LocalGridChecks++;
    if (UseBounded60mLocalCheck) {
      LocalGrid.ResetPathGrid(pos, 60f);
      PathNode startNode60 = LocalGrid.GetValidPathNodeAt(pos, 60f);
      if (startNode60 == null || !HasValidNeighboursOnPreparedGrid(LocalGrid, startNode60)) {
        NavMap.SetCachedLocalNeighbours(pos, false);
        return false;
      }
      bool hasLegalDest = HasRing1Or2Dest(LocalGrid, HexGrid, pos, 60f);
      if (!hasLegalDest) {
        LocalGrid.ResetPathGrid(pos, 95f);
        hasLegalDest = HasRing1Or2Dest(LocalGrid, HexGrid, pos, 95f);
      }
      NavMap.SetCachedLocalNeighbours(pos, hasLegalDest);
      return hasLegalDest;
    }

    LocalGrid.ResetPathGrid(pos);
    PathNode startNode = LocalGrid.GetValidPathNodeAt(pos, PathNodeGrid.SpiderMaxWalkDistance);
    if (startNode == null) {
      NavMap.SetCachedLocalNeighbours(pos, false);
      return false;
    }

    bool hasNb = HasValidNeighboursOnPreparedGrid(LocalGrid, startNode);
    NavMap.SetCachedLocalNeighbours(pos, hasNb);
    if (!hasNb) return false;

    if (!requireLocalFreePath) return true;

    LocalGrid.UpdateBuild(10000);
    return LocalGrid.HasLocalFreePath(validityTarget);
  }

  private static bool HasRing1Or2Dest(PathNodeGrid grid, HexGrid hexGrid, Vec3 pos, float budget) {
    HexPoint3 cHex = hexGrid.GetClosestHexPoint3OnGrid(pos);
    for (int batch = 0; batch < 3; batch++) {
      grid.UpdateBuild(2000);
      for (int dir = 0; dir < 6; dir++) {
        Vec3 r1Pos = hexGrid.HexPoint3ToCartesianWorld(cHex.Step(dir));
        if (grid.GetValidPathNodeAt(r1Pos, budget) != null) return true;
      }
      for (int dq = -2; dq <= 2; dq++) {
        for (int dr = -2; dr <= 2; dr++) {
          int ds = -dq - dr;
          if ((Math.Abs(dq) + Math.Abs(dr) + Math.Abs(ds)) / 2 != 2) continue;
          Vec3 nPos = hexGrid.HexPoint3ToCartesianWorld(new HexPoint3(cHex.Q + dq, cHex.R + dr));
          if (grid.GetValidPathNodeAt(nPos, budget) != null) return true;
        }
      }
      if (grid.Open.Count == 0) return false;
    }
    return false;
  }

  public bool IsTooCloseToExistingSpawns(Vec3 candidate, List<Vec3> extraPlaced = null) {
    for (int i = 0; i < AllPlacedSpawns.Count; i++) {
      if (candidate.FlatSqrDistTo(AllPlacedSpawns[i]) < MinUnitSpacingSqr) return true;
    }
    if (extraPlaced != null) {
      for (int i = 0; i < extraPlaced.Count; i++) {
        if (candidate.FlatSqrDistTo(extraPlaced[i]) < MinUnitSpacingSqr) return true;
      }
    }
    return false;
  }

  public bool IsHexValidForSpawnSession(
    Vec3 candidate,
    Vec3 primaryTarget,
    Vec3? secondaryTarget,
    List<Vec3> extraPlaced,
    bool requireNonTrivialPrimary = true,
    bool requireNonTrivialSecondary = false
  ) {
    if (!Boundary.IsInEncounterBounds(candidate)) return false;
    if (IsTooCloseToExistingSpawns(candidate, extraPlaced)) return false;
    if (!NavMap.IsHexValidDrySpawn(candidate)) return false;
    if (!NavMap.CanReachTarget(candidate, primaryTarget, allowTargetZoneFallback: true, requireNonTrivialPrimary, out _)) {
      return false;
    }
    if (secondaryTarget.HasValue
        && !NavMap.CanReachTarget(candidate, secondaryTarget.Value, allowTargetZoneFallback: true, requireNonTrivialSecondary, out _)) {
      return false;
    }
    return VerifyLocalPathing(candidate, primaryTarget, requireLocalFreePath: true);
  }

  /// <summary>
  /// Exact legacy pre-optimisation IsSpawnValid (calls vanilla DynamicLongRangePathfinder + HasPathImpassable + full local grid).
  /// </summary>
  public bool IsSpawnValidLegacy(
    Vec3 pos,
    Vec3 target,
    out bool targetUnreachable,
    out string failReason,
    int maxAStarPops = 12000
  ) {
    targetUnreachable = false;
    failReason = "";
    if (!Boundary.IsInEncounterBounds(pos)) { failReason = "OOB"; return false; }
    if (!EvaluateDrySpawnLive(pos)) { failReason = "NotDry"; return false; }

    LocalGridChecks++;
    LegacyRepChurnCount++; // Pre-Commit 1 destroyed & recreated pathFinderMech GameRep on every IsSpawnValid!
    LocalGrid.ResetPathGrid(pos);
    PathNode startNode = LocalGrid.GetValidPathNodeAt(pos, PathNodeGrid.SpiderMaxWalkDistance);
    if (startNode == null) { failReason = "NoStartNode"; return false; }

    bool targetDry = EvaluateDrySpawnLive(target);
    float radius = targetDry ? 0f : TargetZoneRadius;
    HexPoint3 startHex = HexGrid.GetClosestHexPoint3OnGrid(startNode.Position);
    HexPoint3 goalHex = HexGrid.GetClosestHexPoint3OnGrid(target);

    VanillaLongRangeCalls++;
    List<HexPoint3> rawPath = VanillaLongRangePathfinder.FindPath(
      startHex, goalHex, Map, HexGrid, Boundary, ProbeGrid, radius, out int popped, maxAStarPops
    );
    VanillaLongRangeNodesPopped += popped;

    if (rawPath == null || rawPath.Count == 0) {
      targetUnreachable = true;
      failReason = popped > maxAStarPops ? "AStarRunaway" : "NoPath";
      return false;
    }

    bool reachedExact = rawPath[rawPath.Count - 1] == goalHex;
    List<Vec3> worldPath = new(rawPath.Count);
    for (int i = 0; i < rawPath.Count; i++) {
      worldPath.Add(HexGrid.HexPoint3ToCartesianWorld(rawPath[i]));
    }

    if (HasPathImpassableOrDeepWaterTiles(worldPath, target)) {
      failReason = "PathBlockedOrCliff";
      return false;
    }

    bool endpointMatches = targetDry ? reachedExact : (worldPath[worldPath.Count - 1].FlatDistTo(target) <= TargetZoneRadius);
    if (worldPath.Count <= 1 || !endpointMatches) {
      failReason = "TrivialOrMissedEndpoint";
      return false;
    }

    if (!HasValidNeighboursOnPreparedGrid(LocalGrid, startNode)) {
      failReason = "No2Neighbours";
      return false;
    }

    LocalGrid.UpdateBuild(10000);
    if (!LocalGrid.HasLocalFreePath(target)) {
      failReason = "NoLocalFreePath";
      return false;
    }
    return true;
  }
}

public sealed class SpawnNavigationMap {
  private const byte TRAV_UNKNOWN = 0, TRAV_NO = 1, TRAV_YES = 2;
  private const byte TRI_UNKNOWN = 0, TRI_NO = 1, TRI_YES = 2;
  private const float OnHexEpsSqr = 0.5f * 0.5f;

  private struct HexNode {
    public HexPoint3 Hex;
    public Vec3 WorldPos;
    public Vec3 TraversalPos;
    public byte TraversableState;
    public byte DrySpawnState;
    public byte LocalNeighboursState;
    public bool IsTraversableStructure;
    public byte EdgesCheckedMask;
    public byte WalkableNeighbourMask;
    public int ComponentId;
  }

  private readonly SpawnSession session;
  private readonly MapData map;
  private readonly HexGrid hexGrid;
  private readonly EncounterBoundary boundary;
  private readonly float maxSteepness;
  private readonly float maxGrade;
  private readonly int targetZoneHexRadius;

  private readonly Dictionary<HexPoint3, int> hexToIndex = new(2048);
  private readonly List<HexNode> nodes = new(2048);
  private readonly Dictionary<int, List<int>> componentNodes = new();
  private readonly Dictionary<HexPoint3, int[]> exactTargetCache = new();
  private readonly Dictionary<HexPoint3, int[]> zoneTargetCache = new();
  private readonly Queue<int> bfsQueue = new(1024);

  private int nextComponentId;
  public int HexNodesEvaluated { get; private set; }
  public int EdgesEvaluated { get; private set; }
  public int ComponentsFlooded => nextComponentId;
  public double TotalFloodMs { get; private set; }

  public SpawnNavigationMap(SpawnSession session) {
    this.session = session;
    map = session.Map;
    hexGrid = session.HexGrid;
    boundary = session.Boundary;
    maxSteepness = MathF.Min(SpawnSession.MaxSlopeForPathfinding, PathNodeGrid.CapMaxSteepness);
    maxGrade = PathNodeGrid.CapMaxGrade;
    targetZoneHexRadius = Math.Max(2, (int)MathF.Ceiling(SpawnSession.TargetZoneRadius / hexGrid.HexWidth) + 1);
  }

  public bool IsHexValidDrySpawn(Vec3 pos) {
    HexPoint3 hex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(pos));
    int idx = GetOrCreate(hex);
    if (pos.FlatSqrDistTo(nodes[idx].WorldPos) > OnHexEpsSqr) {
      return session.EvaluateDrySpawnLive(pos);
    }
    return IsNodeDry(idx);
  }

  public bool TryGetCachedLocalNeighbours(Vec3 pos, out bool valid) {
    valid = false;
    HexPoint3 hex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(pos));
    int idx = GetOrCreate(hex);
    if (pos.FlatSqrDistTo(nodes[idx].WorldPos) > OnHexEpsSqr) return false;
    if (nodes[idx].LocalNeighboursState == TRI_UNKNOWN) return false;
    valid = nodes[idx].LocalNeighboursState == TRI_YES;
    return true;
  }

  public void SetCachedLocalNeighbours(Vec3 pos, bool valid) {
    HexPoint3 hex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(pos));
    int idx = GetOrCreate(hex);
    if (pos.FlatSqrDistTo(nodes[idx].WorldPos) > OnHexEpsSqr) return;
    HexNode n = nodes[idx];
    n.LocalNeighboursState = valid ? TRI_YES : TRI_NO;
    nodes[idx] = n;
  }

  public bool CanReachTarget(Vec3 candidate, Vec3 target, bool allowTargetZoneFallback, bool requireNonTrivialPath, out bool targetHasNoComp) {
    targetHasNoComp = false;
    HexPoint3 candHex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(candidate));
    int candIdx = GetOrCreate(candHex);
    if (nodes[candIdx].TraversableState != TRAV_YES) return false;

    int[] targetComps = ResolveTargetComponents(target, allowTargetZoneFallback, out bool usedExact, out HexPoint3 targetHex, out Vec3 targetSnapped);
    if (targetComps == null || targetComps.Length == 0) {
      targetHasNoComp = true;
      return false;
    }

    if (requireNonTrivialPath) {
      if (usedExact) {
        if (candHex == targetHex) return false;
      } else {
        if (nodes[candIdx].WorldPos.FlatSqrDistTo(targetSnapped) < SpawnSession.TargetZoneRadius * SpawnSession.TargetZoneRadius) {
          return false;
        }
      }
    }

    int candComp = nodes[candIdx].ComponentId;
    if (candComp == 0) return false;
    for (int i = 0; i < targetComps.Length; i++) {
      if (targetComps[i] == candComp) return true;
    }
    return false;
  }

  public bool TryGetReachableHexes(Vec3 target, bool allowTargetZoneFallback, List<Vec3> results) {
    results.Clear();
    int[] comps = ResolveTargetComponents(target, allowTargetZoneFallback, out _, out _, out _);
    if (comps == null || comps.Length == 0) return false;
    for (int c = 0; c < comps.Length; c++) {
      if (!componentNodes.TryGetValue(comps[c], out List<int> list)) continue;
      for (int i = 0; i < list.Count; i++) {
        int idx = list[i];
        if (nodes[idx].WalkableNeighbourMask != 0) results.Add(nodes[idx].WorldPos);
      }
    }
    return results.Count > 0;
  }

  /// <summary>
  /// Independently reconstructs a BFS path on the undirected SpawnNavigationMap graph to verify reachability & path invariants.
  /// </summary>
  public List<Vec3> ReconstructVerifiedPath(Vec3 from, Vec3 to, bool allowZone) {
    HexPoint3 startHex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(from));
    int startIdx = GetOrCreate(startHex);
    if (nodes[startIdx].TraversableState != TRAV_YES) return null;

    HexPoint3 goalHex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(to));
    int goalIdx = GetOrCreate(goalHex);
    bool goalDry = IsNodeDry(goalIdx);
    bool useExact = goalDry || !allowZone;

    HashSet<int> goalSet = new();
    if (useExact && nodes[goalIdx].TraversableState == TRAV_YES) {
      goalSet.Add(goalIdx);
    } else if (!useExact) {
      float maxSqr = SpawnSession.TargetZoneRadius * SpawnSession.TargetZoneRadius;
      Vec3 snapped = nodes[goalIdx].WorldPos;
      for (int dq = -targetZoneHexRadius; dq <= targetZoneHexRadius; dq++) {
        for (int dr = -targetZoneHexRadius; dr <= targetZoneHexRadius; dr++) {
          if (Math.Abs(-dq - dr) > targetZoneHexRadius) continue;
          int ni = GetOrCreate(new HexPoint3(goalHex.Q + dq, goalHex.R + dr));
          if (nodes[ni].TraversableState != TRAV_YES) continue;
          if (nodes[ni].WorldPos.FlatSqrDistTo(to) <= maxSqr && nodes[ni].WorldPos.FlatSqrDistTo(snapped) < maxSqr) {
            goalSet.Add(ni);
          }
        }
      }
    }
    if (goalSet.Count == 0) return null;

    Dictionary<int, int> prev = new() { [startIdx] = -1 };
    Queue<int> q = new();
    q.Enqueue(startIdx);
    int hit = -1;
    while (q.Count > 0) {
      int u = q.Dequeue();
      if (goalSet.Contains(u)) { hit = u; break; }
      EnsureEdges(u);
      byte mask = nodes[u].WalkableNeighbourMask;
      HexPoint3 uh = nodes[u].Hex;
      for (int d = 0; d < 6; d++) {
        if ((mask & (1 << d)) == 0) continue;
        if (!hexToIndex.TryGetValue(uh.Step(d), out int v)) continue;
        if (prev.ContainsKey(v)) continue;
        prev[v] = u;
        q.Enqueue(v);
      }
    }
    if (hit < 0) return null;
    List<Vec3> path = new();
    for (int cur = hit; cur != -1; cur = prev[cur]) path.Add(nodes[cur].WorldPos);
    path.Reverse();
    return path;
  }

  private int[] ResolveTargetComponents(Vec3 target, bool allowZone, out bool usedExact, out HexPoint3 targetHex, out Vec3 targetSnapped) {
    targetHex = Normalize(hexGrid.GetClosestHexPoint3OnGrid(target));
    int targetIdx = GetOrCreate(targetHex);
    targetSnapped = nodes[targetIdx].WorldPos;
    bool onCenter = target.FlatSqrDistTo(targetSnapped) <= OnHexEpsSqr;
    bool targetDry = onCenter ? IsNodeDry(targetIdx) : session.EvaluateDrySpawnLive(target);

    usedExact = targetDry || !allowZone;
    if (usedExact) {
      if (exactTargetCache.TryGetValue(targetHex, out int[] cached)) return cached;
      int[] resolved;
      if (nodes[targetIdx].TraversableState == TRAV_YES) {
        int comp = GetOrFloodComponent(targetIdx);
        resolved = comp != 0 ? new[] { comp } : Array.Empty<int>();
      } else if (targetDry && !boundary.IsInEncounterBounds(targetSnapped) && map.IsWithinBounds(targetSnapped)) {
        resolved = ResolveOutsideTarget(targetHex, targetSnapped);
      } else {
        resolved = Array.Empty<int>();
      }
      exactTargetCache[targetHex] = resolved;
      return resolved;
    }

    if (onCenter && zoneTargetCache.TryGetValue(targetHex, out int[] cachedZone)) return cachedZone;

    List<int> found = new(2);
    float maxSqr = SpawnSession.TargetZoneRadius * SpawnSession.TargetZoneRadius;
    for (int dq = -targetZoneHexRadius; dq <= targetZoneHexRadius; dq++) {
      for (int dr = -targetZoneHexRadius; dr <= targetZoneHexRadius; dr++) {
        if (Math.Abs(-dq - dr) > targetZoneHexRadius) continue;
        HexPoint3 nh = new(targetHex.Q + dq, targetHex.R + dr);
        int ni = GetOrCreate(nh);
        if (nodes[ni].TraversableState != TRAV_YES) continue;
        Vec3 np = nodes[ni].WorldPos;
        if (np.FlatSqrDistTo(target) > maxSqr) continue;
        if (np.FlatSqrDistTo(targetSnapped) >= maxSqr) continue;
        int comp = GetOrFloodComponent(ni);
        if (comp != 0 && !found.Contains(comp)) found.Add(comp);
      }
    }
    int[] res = found.Count > 0 ? found.ToArray() : Array.Empty<int>();
    if (onCenter) zoneTargetCache[targetHex] = res;
    return res;
  }

  private int[] ResolveOutsideTarget(HexPoint3 targetHex, Vec3 targetWorld) {
    MapTerrainCell cell = map.GetCellAt(targetWorld);
    if (cell == null || session.IsCellImpassableOrDeepWater(cell, true)) return Array.Empty<int>();
    bool isStruct = session.IsTraversableStructureCell(cell);
    if (!isStruct && cell.CachedSteepness > maxSteepness) return Array.Empty<int>();
    Vec3 tPos = new(targetWorld.X, cell.CachedHeight, targetWorld.Z);
    List<int> found = new(2);
    for (int d = 0; d < 6; d++) {
      int insideIdx = GetOrCreate(targetHex.Step(d));
      if (nodes[insideIdx].TraversableState != TRAV_YES) continue;
      if (!EvaluateEdge(nodes[insideIdx].TraversalPos, nodes[insideIdx].IsTraversableStructure, tPos, isStruct)) continue;
      int comp = GetOrFloodComponent(insideIdx);
      if (comp != 0 && !found.Contains(comp)) found.Add(comp);
    }
    return found.Count > 0 ? found.ToArray() : Array.Empty<int>();
  }

  private int GetOrFloodComponent(int seedIdx) {
    if (nodes[seedIdx].TraversableState != TRAV_YES) return 0;
    if (nodes[seedIdx].ComponentId != 0) return nodes[seedIdx].ComponentId;

    Stopwatch sw = Stopwatch.StartNew();
    int compId = ++nextComponentId;
    List<int> members = new(512);
    componentNodes[compId] = members;

    bfsQueue.Clear();
    HexNode sn = nodes[seedIdx];
    sn.ComponentId = compId;
    nodes[seedIdx] = sn;
    bfsQueue.Enqueue(seedIdx);

    while (bfsQueue.Count > 0) {
      int u = bfsQueue.Dequeue();
      members.Add(u);
      EnsureEdges(u);
      byte mask = nodes[u].WalkableNeighbourMask;
      HexPoint3 uh = nodes[u].Hex;
      for (int d = 0; d < 6; d++) {
        if ((mask & (1 << d)) == 0) continue;
        if (!hexToIndex.TryGetValue(uh.Step(d), out int v)) continue;
        if (nodes[v].ComponentId != 0) continue;
        HexNode vn = nodes[v];
        vn.ComponentId = compId;
        nodes[v] = vn;
        bfsQueue.Enqueue(v);
      }
    }
    sw.Stop();
    TotalFloodMs += sw.Elapsed.TotalMilliseconds;
    return compId;
  }

  private bool IsNodeDry(int idx) {
    HexNode n = nodes[idx];
    if (n.DrySpawnState != TRI_UNKNOWN) return n.DrySpawnState == TRI_YES;
    bool valid = map.IsWithinBounds(n.WorldPos) && session.EvaluateDrySpawnLive(n.WorldPos);
    n.DrySpawnState = valid ? TRI_YES : TRI_NO;
    nodes[idx] = n;
    return valid;
  }

  private int GetOrCreate(HexPoint3 hex) {
    hex = Normalize(hex);
    if (hexToIndex.TryGetValue(hex, out int idx)) return idx;
    idx = nodes.Count;
    hexToIndex[hex] = idx;
    HexNodesEvaluated++;

    Vec3 wp = hexGrid.HexPoint3ToCartesianWorld(hex);
    bool inMap = map.IsWithinBounds(wp);
    Vec3 lerped = inMap ? new Vec3(wp.X, map.GetLerpedHeightAt(wp), wp.Z) : wp;

    HexNode node = new() {
      Hex = hex,
      WorldPos = lerped,
      TraversalPos = lerped,
      TraversableState = TRAV_NO,
      DrySpawnState = TRI_UNKNOWN,
      LocalNeighboursState = TRI_UNKNOWN
    };

    if (inMap && boundary.IsInEncounterBounds(wp)) {
      MapTerrainCell cell = map.GetCellAt(wp);
      if (cell != null && !session.IsCellImpassableOrDeepWater(cell, true)) {
        bool isStruct = session.IsTraversableStructureCell(cell);
        if (isStruct || cell.CachedSteepness <= maxSteepness) {
          node.TraversableState = TRAV_YES;
          node.IsTraversableStructure = isStruct;
          node.TraversalPos = new Vec3(wp.X, cell.CachedHeight, wp.Z);
        }
      }
    }
    nodes.Add(node);
    return idx;
  }

  private void EnsureEdges(int u) {
    HexNode un = nodes[u];
    if (un.EdgesCheckedMask == 0x3F || un.TraversableState != TRAV_YES) return;
    HexPoint3 uh = un.Hex;
    Vec3 uPos = un.TraversalPos;
    bool uStruct = un.IsTraversableStructure;

    for (int d = 0; d < 6; d++) {
      byte uBit = (byte)(1 << d);
      if ((nodes[u].EdgesCheckedMask & uBit) != 0) continue;
      int v = GetOrCreate(uh.Step(d));
      byte vBit = (byte)(1 << HexPoint3.Opposite(d));

      bool pass = false;
      if (nodes[v].TraversableState == TRAV_YES) {
        EdgesEvaluated++;
        pass = EvaluateEdge(uPos, uStruct, nodes[v].TraversalPos, nodes[v].IsTraversableStructure);
      }

      HexNode updU = nodes[u];
      updU.EdgesCheckedMask |= uBit;
      if (pass) updU.WalkableNeighbourMask |= uBit;
      nodes[u] = updU;

      HexNode updV = nodes[v];
      updV.EdgesCheckedMask |= vBit;
      if (pass) updV.WalkableNeighbourMask |= vBit;
      nodes[v] = updV;
    }
  }

  private bool EvaluateEdge(Vec3 a, bool structA, Vec3 b, bool structB) {
    float flatDist = a.FlatDistTo(b);
    if (flatDist <= 0.01f) return false;
    if (MathF.Abs(b.Y - a.Y) / flatDist > maxGrade) return false;
    if (session.HasImpassableInterveningCells(a, b, maxSteepness)) return false;
    if (session.HasImpassableInterveningCells(b, a, maxSteepness)) return false;

    bool checkedBlocker = false;
    if (!structB) {
      if (session.ProbeGrid.GetTerrainModifiedCost(a, b) >= SpawnSession.UnwalkableStepCostThreshold) return false;
      checkedBlocker = true;
    }
    if (!structA) {
      if (session.ProbeGrid.GetTerrainModifiedCost(b, a) >= SpawnSession.UnwalkableStepCostThreshold) return false;
      checkedBlocker = true;
    }
    if (!checkedBlocker && session.ProbeGrid.FindBlockerReciprocal(a, b)) return false;
    return true;
  }

  private static HexPoint3 Normalize(HexPoint3 h) => h.Y == 0 ? h : new HexPoint3(h.Q, h.R);
}

/// <summary>
/// Spawner drivers matching our exact new MissionControl SpawnLanceLogic / Edge / Around / Anywhere / Members / Object
/// plus a faithful simulation of the pre-optimisation Legacy spawner.
/// </summary>
public static class SpawnerAlgorithms {
  public sealed class LanceResult {
    public bool Success;
    public bool UsedFallback;
    public Vec3 Anchor;
    public List<Vec3> Units = new();
    public double ElapsedMs;
    public int LocalProbes;
  }

  // Standard 4/8/12-unit formation offsets around lance root (like vanilla / ExtendedLances / BTA / RT)
  public static Vec3[] MakeFormationOffsets(int unitCount) {
    Vec3[] offsets = new Vec3[unitCount];
    // 24m staggered hex-like formation rows
    int cols = unitCount <= 4 ? 2 : (unitCount <= 8 ? 4 : 4);
    for (int i = 0; i < unitCount; i++) {
      int row = i / cols;
      int col = i % cols;
      float x = (col - (cols - 1) * 0.5f) * 28f + ((row % 2 == 1) ? 14f : 0f);
      float z = -row * 28f;
      offsets[i] = new Vec3(x, 0f, z);
    }
    return offsets;
  }

  public static void GetClampedBoundaryBuffers(RectF rect, out float minBuffer, out float maxBuffer, float configMin = 100f, float configMax = 200f) {
    float minHalf = MathF.Min(rect.Width, rect.Height) * 0.5f;
    float maxAxis = MathF.Max(0f, minHalf - 24f);
    float scaledCap = MathF.Min(maxAxis, minHalf * 0.5f);
    if (configMax <= scaledCap) {
      minBuffer = configMin;
      maxBuffer = configMax;
      return;
    }
    float scale = configMax > 0.001f ? scaledCap / configMax : 0f;
    maxBuffer = scaledCap;
    minBuffer = configMin * scale;
  }

  private static float GetExposedEdgeDistance(Vec2 pt, List<RectF> rects) {
    if (rects.Count == 1) {
      RectF r = rects[0];
      return MathF.Min(MathF.Min(pt.X - r.XMin, r.XMax - pt.X), MathF.Min(pt.Y - r.YMin, r.YMax - pt.Y));
    }
    float best = float.MaxValue;
    const float eps = 1f;
    for (int i = 0; i < rects.Count; i++) {
      RectF r = rects[i];
      if (!r.Contains(pt)) continue;
      float dl = pt.X - r.XMin;
      if (dl < best && !Covered(new Vec2(r.XMin - eps, pt.Y), rects, i)) best = dl;
      float dr = r.XMax - pt.X;
      if (dr < best && !Covered(new Vec2(r.XMax + eps, pt.Y), rects, i)) best = dr;
      float db = pt.Y - r.YMin;
      if (db < best && !Covered(new Vec2(pt.X, r.YMin - eps), rects, i)) best = db;
      float dt = r.YMax - pt.Y;
      if (dt < best && !Covered(new Vec2(pt.X, r.YMax + eps), rects, i)) best = dt;
    }
    return best == float.MaxValue ? 0f : best;
  }

  private static bool Covered(Vec2 p, List<RectF> rects, int skip) {
    for (int i = 0; i < rects.Count; i++) if (i != skip && rects[i].Contains(p)) return true;
    return false;
  }

  private static bool InAnyRect(Vec2 p, List<RectF> rects) {
    for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(p)) return true;
    return false;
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

  private static float MinDistSqr(Vec3 cand, IReadOnlyList<Vec3> pts) {
    float best = float.MaxValue;
    for (int i = 0; i < pts.Count; i++) {
      float d2 = cand.FlatSqrDistTo(pts[i]);
      if (d2 < best) best = d2;
    }
    return best;
  }

  private static void PrioritiseCandidatesBySpacing(
    List<Vec3> candidates,
    SpawnSession session,
    IReadOnlyList<Vec3> playerClearancePoints,
    bool isLanceAnchor,
    int count = -1
  ) {
    if (!session.UseSoftSpacing || candidates == null) return;
    int limit = (count < 0 || count > candidates.Count) ? candidates.Count : count;
    if (limit <= 1) return;

    bool checkPlayer = playerClearancePoints != null && playerClearancePoints.Count > 0;
    bool checkLances = session.PlacedLanceAnchors.Count > 0;
    if (!checkPlayer && !checkLances) return;

    float pPrim = isLanceAnchor ? 285f : 250f;
    float pSec = isLanceAnchor ? 180f : 150f;
    float pPrimSqr = pPrim * pPrim;
    float pSecSqr = pSec * pSec;
    float lanceSqr = 96f * 96f;

    List<Vec3>[] buckets = new List<Vec3>[6];
    for (int i = 0; i < limit; i++) {
      Vec3 c = candidates[i];
      int pTier = 0;
      if (checkPlayer) {
        float d2 = MinDistSqr(c, playerClearancePoints);
        pTier = d2 >= pPrimSqr ? 0 : (d2 >= pSecSqr ? 1 : 2);
      }
      int lTier = (checkLances && MinDistSqr(c, session.PlacedLanceAnchors) < lanceSqr) ? 1 : 0;
      int b = (pTier * 2) + lTier;
      buckets[b] ??= new List<Vec3>(32);
      buckets[b].Add(c);
    }

    int w = 0;
    for (int b = 0; b < 6; b++) {
      if (buckets[b] == null) continue;
      for (int i = 0; i < buckets[b].Count; i++) candidates[w++] = buckets[b][i];
    }
  }

  /// <summary>
  /// Exact port of SpawnLanceLogic.TryPackLanceAroundAnchor + TrySelectAndPackFromAnchors.
  /// </summary>
  public static bool TryPackLanceAroundAnchor(
    SpawnSession session,
    Vec3 anchor,
    Vec3[] offsets,
    Vec3 primaryTarget,
    Vec3? secondaryTarget,
    ref int probeBudget,
    bool requireNonTrivialPrimary,
    bool allowRepack,
    out List<Vec3> placed
  ) {
    placed = new List<Vec3>(offsets.Length);
    if (probeBudget <= 0) return false;
    Vec3 snappedAnchor = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, anchor);
    bool reqSec = secondaryTarget.HasValue;

    List<int> unplaced = new(offsets.Length);
    for (int i = 0; i < offsets.Length; i++) {
      Vec3 desired = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, snappedAnchor + offsets[i]);
      bool ok = false;
      if (!session.IsTooCloseToExistingSpawns(desired, placed) && probeBudget > 0) {
        probeBudget--;
        ok = session.IsHexValidForSpawnSession(desired, primaryTarget, secondaryTarget, placed, requireNonTrivialPrimary, reqSec);
      }
      if (ok) {
        placed.Add(desired);
      } else {
        if (!allowRepack) return false;
        unplaced.Add(i);
      }
    }

    if (unplaced.Count > 0) {
      HashSet<Vec3> tried = new(placed);
      int initialRadius = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(offsets.Length)) + 4, 6, 10);
      int[] radii = { initialRadius, Math.Max(initialRadius + 4, 14) };
      int next = 0;

      for (int pass = 0; pass < radii.Length && next < unplaced.Count && probeBudget > 0; pass++) {
        List<Vec3> ring = session.HexGrid.GetGridPointsAroundPointWithinRadius(snappedAnchor, radii[pass]);
        ring.Sort((a, b) => a.FlatSqrDistTo(snappedAnchor).CompareTo(b.FlatSqrDistTo(snappedAnchor)));

        for (int r = 0; r < ring.Count && next < unplaced.Count && probeBudget > 0; r++) {
          Vec3 hex = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, ring[r]);
          if (!tried.Add(hex)) continue;
          if (!session.Boundary.IsInEncounterBounds(hex)) continue;
          if (session.IsTooCloseToExistingSpawns(hex, placed)) continue;
          if (!session.NavMap.IsHexValidDrySpawn(hex)) continue;

          probeBudget--;
          if (!session.IsHexValidForSpawnSession(hex, primaryTarget, secondaryTarget, placed, requireNonTrivialPrimary, reqSec)) {
            continue;
          }
          placed.Add(hex);
          next++;
        }
      }

      if (next < unplaced.Count) return false;
    }

    return true;
  }

  public static bool TrySelectAndPackFromAnchors(
    SpawnSession session,
    List<Vec3> candidates,
    int maxAnchors,
    Vec3[] offsets,
    Vec3 primaryTarget,
    Vec3? secondaryTarget,
    ref int probeBudget,
    List<Vec3> failedAnchors,
    bool allowRepack,
    out Vec3 chosenAnchor,
    out List<Vec3> placed
  ) {
    chosenAnchor = Vec3.Zero;
    placed = null;
    const float minFailSqr = 48f * 48f;
    int attempts = 0;

    for (int i = 0; i < candidates.Count && attempts < maxAnchors && probeBudget > 0; i++) {
      Vec3 anchor = candidates[i];
      bool nearFailed = false;
      for (int f = 0; f < failedAnchors.Count; f++) {
        if (anchor.FlatSqrDistTo(failedAnchors[f]) < minFailSqr) { nearFailed = true; break; }
      }
      if (nearFailed) continue;
      attempts++;
      if (TryPackLanceAroundAnchor(session, anchor, offsets, primaryTarget, secondaryTarget, ref probeBudget, true, allowRepack, out placed)) {
        chosenAnchor = anchor;
        return true;
      }
      failedAnchors.Add(anchor);
    }
    return false;
  }

  public static LanceResult RunNewEdgeSpawner(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float mustBeBeyond,
    Random rng,
    IReadOnlyList<Vec3> playerClearancePoints = null
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);

    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) {
      sw.Stop(); res.ElapsedMs = sw.Elapsed.TotalMilliseconds; return res;
    }

    GetClampedBoundaryBuffers(session.Boundary.UsableEnvelope, out float minBuf, out float maxBuf);
    float relaxedMax = MathF.Max(maxBuf, 48f);

    List<Vec3> tier1 = new(256), tier2 = new(256), tier3 = new(256), tier4 = new(256);
    for (int i = 0; i < reachable.Count; i++) {
      Vec3 hex = reachable[i];
      Vec2 pt = new(hex.X, hex.Z);
      if (!InAnyRect(pt, session.Boundary.UsableRects)) continue;
      float edgeDist = GetExposedEdgeDistance(pt, session.Boundary.UsableRects);
      bool inCfg = edgeDist >= minBuf && edgeDist <= maxBuf;
      bool inOuter = edgeDist <= relaxedMax;
      bool distOk = mustBeBeyond <= 0f || hex.FlatDistTo(orientationTarget) >= mustBeBeyond;

      if (inCfg && distOk) tier1.Add(hex);
      else if (inOuter && distOk) tier2.Add(hex);
      else if (distOk) tier3.Add(hex);
      else if (inOuter) tier4.Add(hex);
    }

    List<Vec3> failed = new(24);
    int budget = 180;
    Vec3 anchor; List<Vec3> placed;

    if (tier1.Count > 0) {
      Shuffle(tier1, rng);
      PrioritiseCandidatesBySpacing(tier1, session, playerClearancePoints, isLanceAnchor: true);
      if (TrySelectAndPackFromAnchors(session, tier1, 8, offsets, primaryReach, secondaryReach, ref budget, failed, true, out anchor, out placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }
    if (tier2.Count > 0 && budget > 0) {
      Shuffle(tier2, rng);
      PrioritiseCandidatesBySpacing(tier2, session, playerClearancePoints, isLanceAnchor: true);
      if (TrySelectAndPackFromAnchors(session, tier2, 6, offsets, primaryReach, secondaryReach, ref budget, failed, true, out anchor, out placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }
    if (tier3.Count > 0 && budget > 0) {
      tier3.Sort((a, b) => GetExposedEdgeDistance(new Vec2(a.X, a.Z), session.Boundary.UsableRects)
        .CompareTo(GetExposedEdgeDistance(new Vec2(b.X, b.Z), session.Boundary.UsableRects)));
      int bandCount = Math.Min(tier3.Count, 16);
      ShuffleRange(tier3, 0, bandCount, rng);
      PrioritiseCandidatesBySpacing(tier3, session, playerClearancePoints, isLanceAnchor: true, count: bandCount);
      if (TrySelectAndPackFromAnchors(session, tier3, 6, offsets, primaryReach, secondaryReach, ref budget, failed, true, out anchor, out placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }
    if (tier4.Count > 0 && budget > 0) {
      float Pen(Vec3 h) => MathF.Max(0f, mustBeBeyond - h.FlatDistTo(orientationTarget));
      tier4.Sort((a, b) => Pen(a).CompareTo(Pen(b)));
      float bestPen = Pen(tier4[0]);
      int bandEnd = 1;
      while (bandEnd < tier4.Count && bandEnd < 16) {
        if (bandEnd >= 6 && Pen(tier4[bandEnd]) > bestPen + 48f) break;
        bandEnd++;
      }
      ShuffleRange(tier4, 0, bandEnd, rng);
      PrioritiseCandidatesBySpacing(tier4, session, playerClearancePoints, isLanceAnchor: true, count: bandEnd);
      if (TrySelectAndPackFromAnchors(session, tier4, 6, offsets, primaryReach, secondaryReach, ref budget, failed, true, out anchor, out placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }

    // Fallback to SpawnAnywhere
    LanceResult fb = RunNewAnywhereSpawner(session, unitCount, orientationTarget, primaryReach, secondaryReach, 0f, rng, playerClearancePoints);
    fb.UsedFallback = true;
    sw.Stop();
    fb.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    fb.LocalProbes = session.LocalGridChecks - beforeProbes;
    return fb;
  }

  public static LanceResult RunNewAroundTargetSpawner(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float minDist,
    float maxDist,
    Random rng,
    IReadOnlyList<Vec3> playerClearancePoints = null
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);

    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) {
      sw.Stop(); res.ElapsedMs = sw.Elapsed.TotalMilliseconds; return res;
    }

    List<Vec3> candidates = new(256);
    List<Vec3> failed = new(24);
    int budget = 180;
    float curMin = minDist, curMax = maxDist;

    for (int w = 0; w < 8 && budget > 0; w++) {
      candidates.Clear();
      float minSqr = curMin * curMin, maxSqr = curMax * curMax;
      for (int i = 0; i < reachable.Count; i++) {
        float d2 = reachable[i].FlatSqrDistTo(orientationTarget);
        if (d2 >= minSqr && d2 <= maxSqr) candidates.Add(reachable[i]);
      }
      if (candidates.Count > 0) {
        Shuffle(candidates, rng);
        PrioritiseCandidatesBySpacing(candidates, session, playerClearancePoints, isLanceAnchor: true);
        if (TrySelectAndPackFromAnchors(session, candidates, 8, offsets, primaryReach, secondaryReach, ref budget, failed, true, out Vec3 anchor, out List<Vec3> placed)) {
          return Commit(session, res, anchor, placed, sw, beforeProbes, false);
        }
      }
      curMin = MathF.Max(10f, curMin - 25f);
      curMax += 50f;
    }

    if (budget > 0 && reachable.Count > 0) {
      float Pen(Vec3 h) {
        float d = h.FlatDistTo(orientationTarget);
        if (d < minDist) return minDist - d;
        if (d > maxDist) return d - maxDist;
        return 0f;
      }
      List<Vec3> closest = new(reachable);
      closest.Sort((a, b) => Pen(a).CompareTo(Pen(b)));
      float bestPen = Pen(closest[0]);
      int bandEnd = 1;
      while (bandEnd < closest.Count && bandEnd < 24) {
        if (bandEnd >= 8 && Pen(closest[bandEnd]) > bestPen + 48f) break;
        bandEnd++;
      }
      ShuffleRange(closest, 0, bandEnd, rng);
      PrioritiseCandidatesBySpacing(closest, session, playerClearancePoints, isLanceAnchor: true, count: bandEnd);
      if (TrySelectAndPackFromAnchors(session, closest, 8, offsets, primaryReach, secondaryReach, ref budget, failed, true, out Vec3 anchor, out List<Vec3> placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }

    LanceResult fb = RunNewAnywhereSpawner(session, unitCount, orientationTarget, primaryReach, secondaryReach, 0f, rng, playerClearancePoints);
    fb.UsedFallback = true;
    sw.Stop();
    fb.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    fb.LocalProbes = session.LocalGridChecks - beforeProbes;
    return fb;
  }

  public static LanceResult RunNewAnywhereSpawner(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float mustBeBeyond,
    Random rng,
    IReadOnlyList<Vec3> playerClearancePoints = null
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);

    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) {
      sw.Stop(); res.ElapsedMs = sw.Elapsed.TotalMilliseconds; return res;
    }

    List<Vec3> candidates = new(256);
    List<Vec3> failed = new(24);
    int budget = 180;
    float curBeyond = mustBeBeyond;

    for (int w = 0; w < 8 && budget > 0; w++) {
      candidates.Clear();
      for (int i = 0; i < reachable.Count; i++) {
        if (curBeyond <= 0f || reachable[i].FlatDistTo(orientationTarget) >= curBeyond) {
          candidates.Add(reachable[i]);
        }
      }
      if (candidates.Count > 0) {
        Shuffle(candidates, rng);
        PrioritiseCandidatesBySpacing(candidates, session, playerClearancePoints, isLanceAnchor: true);
        if (TrySelectAndPackFromAnchors(session, candidates, 8, offsets, primaryReach, secondaryReach, ref budget, failed, true, out Vec3 anchor, out List<Vec3> placed)) {
          return Commit(session, res, anchor, placed, sw, beforeProbes, false);
        }
      }
      if (mustBeBeyond <= 0f) break;
      curBeyond = MathF.Max(10f, curBeyond - 50f);
    }

    // Ring fallback (PlaceGeneratedLanceAtSafeFallback)
    List<Vec3> ring = session.HexGrid.GetGridPointsAroundPointWithinRadius(primaryReach, 20);
    ring.Sort((a, b) => a.FlatSqrDistTo(primaryReach).CompareTo(b.FlatSqrDistTo(primaryReach)));
    List<Vec3> placedFb = new(unitCount);
    HashSet<Vec3> visited = new();
    int fbBudget = 80;
    for (int i = 0; i < ring.Count && placedFb.Count < unitCount && fbBudget > 0; i++) {
      Vec3 hex = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, ring[i]);
      if (!visited.Add(hex) || !session.Boundary.IsInEncounterBounds(hex)) continue;
      if (!session.NavMap.IsHexValidDrySpawn(hex)) continue;
      if (session.IsTooCloseToExistingSpawns(hex, placedFb)) continue;
      fbBudget--;
      if (!session.IsHexValidForSpawnSession(hex, primaryReach, secondaryReach, placedFb, true, secondaryReach.HasValue)) continue;
      placedFb.Add(hex);
    }
    if (placedFb.Count == unitCount) {
      return Commit(session, res, placedFb[0], placedFb, sw, beforeProbes, true);
    }

    sw.Stop();
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }

  public static LanceResult RunNewMembersAroundTarget(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float minDist,
    float maxDist,
    Random rng,
    IReadOnlyList<Vec3> playerClearancePoints = null
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();

    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) {
      sw.Stop(); res.ElapsedMs = sw.Elapsed.TotalMilliseconds; return res;
    }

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
      PrioritiseCandidatesBySpacing(ring, session, playerClearancePoints, isLanceAnchor: false);
      for (int i = 0; i < ring.Count && placed.Count < unitCount && budget > 0; i++) {
        Vec3 h = ring[i];
        if (!tried.Add(h)) continue;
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
        if (!tried.Contains(reachable[i])) ring.Add(reachable[i]);
      }
      if (ring.Count > 0) {
        float Pen(Vec3 h) {
          float d = h.FlatDistTo(orientationTarget);
          if (d < minDist) return minDist - d;
          if (d > maxDist) return d - maxDist;
          return 0f;
        }
        ring.Sort((a, b) => Pen(a).CompareTo(Pen(b)));
        float bestPen = Pen(ring[0]);
        int bandEnd = 1;
        while (bandEnd < ring.Count && bandEnd < 32) {
          if (bandEnd >= unitCount * 2 && Pen(ring[bandEnd]) > bestPen + 48f) break;
          bandEnd++;
        }
        ShuffleRange(ring, 0, bandEnd, rng);
        PrioritiseCandidatesBySpacing(ring, session, playerClearancePoints, isLanceAnchor: false, count: bandEnd);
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
      float cx = 0f, cy = 0f, cz = 0f;
      for (int i = 0; i < placed.Count; i++) { cx += placed[i].X; cy += placed[i].Y; cz += placed[i].Z; }
      Vec3 centroid = new(cx / placed.Count, cy / placed.Count, cz / placed.Count);
      return Commit(session, res, centroid, placed, sw, beforeProbes, false);
    }
    sw.Stop();
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }

  public static LanceResult RunNewObjectAnywhere(
    SpawnSession session,
    Vec3 orientationTarget,
    List<Vec3> targetLanceSpawns,
    Vec3 primaryReach,
    Vec3? secondaryReach,
    float mustBeBeyond,
    float footprintRadius,
    Random rng
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();

    float requiredSep = MathF.Max(30f, footprintRadius + 24f);
    bool IsSep(Vec3 h) {
      if (h.FlatDistTo(orientationTarget) <= requiredSep) return false;
      if (targetLanceSpawns != null) {
        for (int i = 0; i < targetLanceSpawns.Count; i++) {
          if (h.FlatDistTo(targetLanceSpawns[i]) <= requiredSep) return false;
        }
      }
      return true;
    }

    List<Vec3> reachable = new(1024);
    if (!session.NavMap.TryGetReachableHexes(primaryReach, true, reachable)) {
      sw.Stop(); res.ElapsedMs = sw.Elapsed.TotalMilliseconds; return res;
    }

    float curBeyond = mustBeBeyond;
    List<Vec3> cands = new(256);
    HashSet<Vec3> tried = new();
    for (int w = 0; w < 8; w++) {
      cands.Clear();
      for (int i = 0; i < reachable.Count; i++) {
        Vec3 h = reachable[i];
        if (tried.Contains(h)) continue;
        if (!IsSep(h)) continue;
        if (h.FlatDistTo(orientationTarget) >= curBeyond) cands.Add(h);
      }
      if (cands.Count > 0) {
        Shuffle(cands, rng);
        for (int i = 0; i < cands.Count && i < 20; i++) {
          Vec3 h = cands[i];
          if (!tried.Add(h)) continue;
          if (!session.IsHexValidForSpawnSession(h, primaryReach, secondaryReach, null, true, secondaryReach.HasValue)) continue;
          return Commit(session, res, h, new List<Vec3> { h }, sw, beforeProbes, false);
        }
      }
      curBeyond = MathF.Max(requiredSep, curBeyond - 50f);
    }

    sw.Stop();
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }

  /// <summary>
  /// Faithful simulation of the PRE-OPTIMISATION legacy Edge + rigid fitting (<= 2 invalid members, unclamped 100-200m buffer, raw vanilla A* per probe).
  /// </summary>
  public static LanceResult RunLegacyEdgeSpawner(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    float mustBeBeyond,
    Random rng
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);

    RectF usable = session.Boundary.UsableEnvelope;
    float halfW = usable.Width * 0.5f;
    float halfH = usable.Height * 0.5f;
    Vec2 center = usable.Center;

    const int maxAttempts = 25; // Legacy capped at ~15-30 before bailing out
    int badCount = 0;

    for (int attempt = 0; attempt < maxAttempts; attempt++) {
      // Legacy UNCLAMPED buffer (100..200)
      float buffer = 100f + (float)rng.NextDouble() * 100f;
      float minX = -halfW + buffer, maxX = halfW - buffer;
      float minZ = -halfH + buffer, maxZ = halfH - buffer;
      if (minX > maxX) (minX, maxX) = (maxX, minX); // Unity Random.Range swaps inverted args!
      if (minZ > maxZ) (minZ, maxZ) = (maxZ, minZ);

      int edge = rng.Next(4);
      float x = 0f, z = 0f;
      switch (edge) {
        case 0: x = minX; z = minZ + (float)rng.NextDouble() * (maxZ - minZ); break;
        case 1: x = maxX; z = minZ + (float)rng.NextDouble() * (maxZ - minZ); break;
        case 2: z = minZ; x = minX + (float)rng.NextDouble() * (maxX - minX); break;
        case 3: z = maxZ; x = minX + (float)rng.NextDouble() * (maxX - minX); break;
      }

      Vec3 rawAnchor = new(center.X + x, 0f, center.Y + z);
      Vec3 anchor = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, rawAnchor);

      if (mustBeBeyond > 0f && anchor.FlatDistTo(orientationTarget) < mustBeBeyond) continue;

      if (!session.IsSpawnValidLegacy(anchor, orientationTarget, out bool targetUnreach, out _)) {
        if (targetUnreach && ++badCount >= 4) break;
        continue;
      }

      // Legacy rigid member check: allows at most 2 invalid members, which it then tries to relocate within radius 2 -> 4 -> 8
      List<Vec3> placed = new(unitCount);
      List<int> invalidIdx = new();
      for (int i = 0; i < offsets.Length; i++) {
        Vec3 mPos = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, anchor + offsets[i]);
        if (!session.IsTooCloseToExistingSpawns(mPos, placed)
            && session.IsSpawnValidLegacy(mPos, orientationTarget, out _, out _)) {
          placed.Add(mPos);
        } else {
          invalidIdx.Add(i);
          if (invalidIdx.Count > 2) break; // Legacy rigid cutoff!
        }
      }

      if (invalidIdx.Count > 2) continue;

      // Try fitting up to 2 invalid members via radius 2 / 4 / 8
      bool allFit = true;
      for (int inv = 0; inv < invalidIdx.Count; inv++) {
        bool found = false;
        int[] radii = { 2, 4, 8 };
        foreach (int r in radii) {
          List<Vec3> ring = session.HexGrid.GetGridPointsAroundPointWithinRadius(anchor, r);
          ring.Sort((a, b) => a.FlatSqrDistTo(anchor).CompareTo(b.FlatSqrDistTo(anchor)));
          for (int k = 0; k < ring.Count && k < 25; k++) {
            Vec3 h = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, ring[k]);
            if (session.IsTooCloseToExistingSpawns(h, placed)) continue;
            if (session.IsSpawnValidLegacy(h, orientationTarget, out _, out _)) {
              placed.Add(h);
              found = true;
              break;
            }
          }
          if (found) break;
        }
        if (!found) { allFit = false; break; }
      }

      if (allFit && placed.Count == unitCount) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }

    sw.Stop();
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }

  /// <summary>
  /// Faithful legacy SpawnLanceAnywhere (used directly or as fallback when Edge/Around fails).
  /// </summary>
  public static LanceResult RunLegacyAnywhereSpawner(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    float mustBeBeyond,
    Random rng
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);

    RectF bounds = session.Boundary.UsableEnvelope;
    float curBeyond = mustBeBeyond;
    int badCount = 0;

    for (int attempt = 0; attempt < 40; attempt++) {
      if (attempt > 0 && attempt % 10 == 0 && curBeyond > 10f) {
        curBeyond = MathF.Max(10f, curBeyond - 100f);
      }
      float x = bounds.XMin + (float)rng.NextDouble() * bounds.Width;
      float z = bounds.YMin + (float)rng.NextDouble() * bounds.Height;
      Vec3 anchor = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, new Vec3(x, 0f, z));
      if (curBeyond > 0f && anchor.FlatDistTo(orientationTarget) < curBeyond) continue;

      if (!session.IsSpawnValidLegacy(anchor, orientationTarget, out bool targetUnreach, out _)) {
        if (targetUnreach && ++badCount >= 4) break;
        continue;
      }

      if (TryLegacyRigidFit(session, anchor, offsets, orientationTarget, out List<Vec3> placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, true);
      }
    }

    sw.Stop();
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }

  public static LanceResult RunLegacyEdgeWithFallback(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    float mustBeBeyond,
    Random rng
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    var edgeRes = RunLegacyEdgeSpawner(session, unitCount, orientationTarget, mustBeBeyond, rng);
    if (edgeRes.Success) return edgeRes;

    var fb = RunLegacyAnywhereSpawner(session, unitCount, orientationTarget, mustBeBeyond, rng);
    sw.Stop();
    fb.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    fb.LocalProbes = session.LocalGridChecks - beforeProbes;
    fb.UsedFallback = true;
    return fb;
  }

  public static LanceResult RunLegacyAroundWithFallback(
    SpawnSession session,
    int unitCount,
    Vec3 orientationTarget,
    float minDist,
    float maxDist,
    Random rng
  ) {
    Stopwatch sw = Stopwatch.StartNew();
    int beforeProbes = session.LocalGridChecks;
    LanceResult res = new();
    Vec3[] offsets = MakeFormationOffsets(unitCount);
    float curMin = minDist, curMax = maxDist;
    int badCount = 0;

    for (int attempt = 0; attempt < 30; attempt++) {
      if (attempt > 0 && attempt % 10 == 0) {
        curMin = MathF.Max(10f, curMin - 25f);
        curMax += 50f;
      }
      double angle = rng.NextDouble() * Math.PI * 2.0;
      float dist = curMin + (float)rng.NextDouble() * MathF.Max(1f, curMax - curMin);
      Vec3 raw = new(orientationTarget.X + MathF.Cos((float)angle) * dist, 0f, orientationTarget.Z + MathF.Sin((float)angle) * dist);
      Vec3 anchor = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, raw);
      if (!session.Boundary.IsInEncounterBounds(anchor)) continue;

      if (!session.IsSpawnValidLegacy(anchor, orientationTarget, out bool targetUnreach, out _)) {
        if (targetUnreach && ++badCount >= 4) break;
        continue;
      }

      if (TryLegacyRigidFit(session, anchor, offsets, orientationTarget, out List<Vec3> placed)) {
        return Commit(session, res, anchor, placed, sw, beforeProbes, false);
      }
    }

    var fb = RunLegacyAnywhereSpawner(session, unitCount, orientationTarget, 0f, rng);
    sw.Stop();
    fb.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    fb.LocalProbes = session.LocalGridChecks - beforeProbes;
    fb.UsedFallback = true;
    return fb;
  }

  private static bool TryLegacyRigidFit(SpawnSession session, Vec3 anchor, Vec3[] offsets, Vec3 orientationTarget, out List<Vec3> placed) {
    placed = new List<Vec3>(offsets.Length);
    List<int> invalidIdx = new();
    for (int i = 0; i < offsets.Length; i++) {
      Vec3 mPos = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, anchor + offsets[i]);
      if (!session.IsTooCloseToExistingSpawns(mPos, placed)
          && session.IsSpawnValidLegacy(mPos, orientationTarget, out _, out _)) {
        placed.Add(mPos);
      } else {
        invalidIdx.Add(i);
        if (invalidIdx.Count > 2) return false;
      }
    }

    for (int inv = 0; inv < invalidIdx.Count; inv++) {
      bool found = false;
      int[] radii = { 2, 4, 8 };
      foreach (int r in radii) {
        List<Vec3> ring = session.HexGrid.GetGridPointsAroundPointWithinRadius(anchor, r);
        ring.Sort((a, b) => a.FlatSqrDistTo(anchor).CompareTo(b.FlatSqrDistTo(anchor)));
        for (int k = 0; k < ring.Count && k < 25; k++) {
          Vec3 h = session.HexGrid.GetClosestHexLerpedPointOnGrid(session.Map, ring[k]);
          if (session.IsTooCloseToExistingSpawns(h, placed)) continue;
          if (session.IsSpawnValidLegacy(h, orientationTarget, out _, out _)) {
            placed.Add(h);
            found = true;
            break;
          }
        }
        if (found) break;
      }
      if (!found) return false;
    }
    return placed.Count == offsets.Length;
  }

  private static LanceResult Commit(SpawnSession session, LanceResult res, Vec3 anchor, List<Vec3> placed, Stopwatch sw, int beforeProbes, bool fallback) {
    session.AllPlacedSpawns.AddRange(placed);
    session.PlacedLanceAnchors.Add(anchor);
    sw.Stop();
    res.Success = true;
    res.UsedFallback = fallback;
    res.Anchor = anchor;
    res.Units = placed;
    res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
    res.LocalProbes = session.LocalGridChecks - beforeProbes;
    return res;
  }
}
