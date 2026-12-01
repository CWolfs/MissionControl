using System;
using System.Collections.Generic;
using System.Diagnostics;

using UnityEngine;

using BattleTech;
using BattleTech.Designed;

using HBS.Math;

namespace MissionControl {
  /// <summary>
  /// Session-scoped hex walkability and connected-component reachability cache for SCENE_MANIPULATION.
  /// Shortlists and rejects unreachable hexes in O(1) after a single BFS flood per target component,
  /// while delegating final local-grid verification of accepted candidates to vanilla PathNodeGrid.
  /// </summary>
  internal sealed class SpawnNavigationMap {
    private const byte TRAVERSABLE_UNKNOWN = 0;
    private const byte TRAVERSABLE_NO = 1;
    private const byte TRAVERSABLE_YES = 2;

    private const byte TRI_UNKNOWN = 0;
    private const byte TRI_NO = 1;
    private const byte TRI_YES = 2;

    private const float TARGET_ZONE_RADIUS = 25f;
    private const float ON_HEX_EPSILON_SQR = 0.5f * 0.5f;

    private struct HexNode {
      public HexPoint3 Hex;
      public Vector3 WorldPos;
      public Vector3 TraversalPos;
      public byte TraversableState;
      public byte DrySpawnState;
      public byte LocalWalkableState;
      public bool IsTraversableStructure;
      public byte EdgesCheckedMask;
      public byte WalkableNeighbourMask;
      public int ComponentId;
    }

    private readonly PathFinderManager pfm;
    private readonly CombatGameState combat;
    private readonly EncounterLayerData encounterLayerData;
    private readonly MapMetaData mapMetaData;
    private readonly HexGrid hexGrid;
    private readonly PathNodeGrid probeGrid;
    private readonly UnitType unitType;
    private readonly float maxSteepness;
    private readonly float maxGrade;
    private readonly float blockerMaxGrade;
    private readonly float minGrade;
    private readonly float gradeMultiplier;
    private readonly float moveCostNormal;
    private readonly int targetZoneHexRadius;
    private readonly EncounterBoundaryChunkGameLogic boundaryChunk;
    private readonly Rect[] boundaryRects;

    private const float VEHICLE_DEFAULT_MAX_STEEPNESS = 30f;
    private const float VEHICLE_DEFAULT_MAX_GRADE = 0.6f;
    private const float VEHICLE_DEFAULT_MIN_GRADE = 0.1f;
    private const float VEHICLE_DEFAULT_GRADE_MULTIPLIER = 0.7f;
    private const float VEHICLE_DEFAULT_MOVE_COST_NORMAL = 1.05f;
    private const float CELL_DELTA = 4f;
    private const float CELL_DELTA_DIAG = 4f * 1.414f;
    private static readonly Point IncrementX = new Point(1, 0);
    private static readonly Point DecrementX = new Point(-1, 0);
    private static readonly Point IncrementZ = new Point(0, 1);
    private static readonly Point DecrementZ = new Point(0, -1);

    private readonly Dictionary<HexPoint3, int> hexToIndex = new Dictionary<HexPoint3, int>(2048);
    private readonly List<HexNode> nodes = new List<HexNode>(2048);
    private readonly Dictionary<int, List<int>> componentNodes = new Dictionary<int, List<int>>();
    private readonly Dictionary<HexPoint3, int[]> exactTargetComponentCache = new Dictionary<HexPoint3, int[]>();
    private readonly Dictionary<HexPoint3, int[]> zoneTargetComponentCache = new Dictionary<HexPoint3, int[]>();
    private readonly Queue<int> bfsQueue = new Queue<int>(1024);

    private int nextComponentId = 0;

    public int HexNodesEvaluated { get; private set; }
    public int EdgesEvaluated { get; private set; }
    public int DrySpawnCacheEvaluations { get; private set; }
    public int ComponentsFlooded => nextComponentId;
    public double TotalFloodMs { get; private set; }

    private SpawnNavigationMap(
      PathFinderManager pfm,
      CombatGameState combat,
      EncounterLayerData encounterLayerData,
      PathNodeGrid probeGrid,
      UnitType unitType,
      float maxSteepness,
      float maxGrade,
      float blockerMaxGrade,
      float minGrade,
      float gradeMultiplier,
      float moveCostNormal,
      EncounterBoundaryChunkGameLogic boundaryChunk,
      Rect[] boundaryRects
    ) {
      this.pfm = pfm;
      this.combat = combat;
      this.encounterLayerData = encounterLayerData;
      this.mapMetaData = combat.MapMetaData;
      this.hexGrid = combat.HexGrid;
      this.probeGrid = probeGrid;
      this.unitType = unitType;
      this.maxSteepness = maxSteepness;
      this.maxGrade = maxGrade;
      this.blockerMaxGrade = blockerMaxGrade;
      this.minGrade = minGrade;
      this.gradeMultiplier = gradeMultiplier;
      this.moveCostNormal = moveCostNormal;
      this.targetZoneHexRadius = Math.Max(2, Mathf.CeilToInt(TARGET_ZONE_RADIUS / Mathf.Max(1f, hexGrid.HexWidth)) + 1);
      this.boundaryChunk = boundaryChunk;
      this.boundaryRects = boundaryRects;
    }

    public static SpawnNavigationMap TryCreate(
      PathFinderManager pfm,
      CombatGameState combat,
      EncounterLayerData encounterLayerData,
      Vector3 seedPosition,
      UnitType unitType = UnitType.Mech
    ) {
      if (pfm == null || combat == null || encounterLayerData == null || combat.MapMetaData == null || combat.HexGrid == null) {
        return null;
      }

      Vector3 safeSeed = SelectSafeSeedPosition(combat.MapMetaData, encounterLayerData, seedPosition);
      if (!pfm.TryPrepareProbeGrid(safeSeed, out _, out PathNodeGrid probeGrid)) {
        return null;
      }

      float blockerMult = (combat.Constants?.MoveConstants != null)
        ? combat.Constants.MoveConstants.PathBlockerGradeMultiplier
        : 1.05f;

      float maxSteepness;
      float maxGrade;
      float minGrade;
      float gradeMultiplier;
      float moveCostNormal;

      if (unitType == UnitType.Vehicle) {
        PathingCapabilitiesDef vehicleCaps = null;
        if (combat.DataManager?.PathingCapabilitiesDefs != null) {
          combat.DataManager.PathingCapabilitiesDefs.TryGet("pathingdef_assault_tracked", out vehicleCaps);
        }
        maxSteepness = (vehicleCaps != null)
          ? Mathf.Min(PathFinderManager.MaxSlopeForPathfinding, vehicleCaps.MaxSteepness)
          : VEHICLE_DEFAULT_MAX_STEEPNESS;
        maxGrade = (vehicleCaps != null) ? vehicleCaps.MaxGrade : VEHICLE_DEFAULT_MAX_GRADE;
        minGrade = (vehicleCaps != null) ? vehicleCaps.MinGrade : VEHICLE_DEFAULT_MIN_GRADE;
        gradeMultiplier = (vehicleCaps != null) ? vehicleCaps.GradeMultiplier : VEHICLE_DEFAULT_GRADE_MULTIPLIER;
        moveCostNormal = (vehicleCaps != null) ? vehicleCaps.MoveCostNormal : VEHICLE_DEFAULT_MOVE_COST_NORMAL;
      } else {
        maxSteepness = (probeGrid.Capabilities != null)
          ? Mathf.Min(PathFinderManager.MaxSlopeForPathfinding, probeGrid.Capabilities.MaxSteepness)
          : PathFinderManager.MaxSlopeForPathfinding;
        maxGrade = (probeGrid.Capabilities != null) ? probeGrid.Capabilities.MaxGrade : 0.8f;
        minGrade = (probeGrid.Capabilities != null) ? probeGrid.Capabilities.MinGrade : 0.1f;
        gradeMultiplier = (probeGrid.Capabilities != null) ? probeGrid.Capabilities.GradeMultiplier : 0.5f;
        moveCostNormal = (probeGrid.Capabilities != null) ? probeGrid.Capabilities.MoveCostNormal : 1.05f;
      }

      float blockerMaxGrade = maxGrade * blockerMult;

      EncounterBoundaryChunkGameLogic chunk = encounterLayerData.encounterBoundaryChunk;
      Rect[] rectSnapshots = CaptureBoundarySnapshot(chunk);

      return new SpawnNavigationMap(
        pfm,
        combat,
        encounterLayerData,
        probeGrid,
        unitType,
        maxSteepness,
        maxGrade,
        blockerMaxGrade,
        minGrade,
        gradeMultiplier,
        moveCostNormal,
        chunk,
        rectSnapshots
      );
    }

    private static Vector3 SelectSafeSeedPosition(MapMetaData mapMetaData, EncounterLayerData encounterLayerData, Vector3 requestedSeed) {
      if (mapMetaData.IsWithinBounds(requestedSeed) && mapMetaData.GetCellAt(requestedSeed) != null) {
        return requestedSeed;
      }

      EncounterBoundaryChunkGameLogic chunk = encounterLayerData.encounterBoundaryChunk;
      if (chunk != null && chunk.encounterBoundaryRectList != null && chunk.encounterBoundaryRectList.Count > 0) {
        RectHolder firstRect = chunk.encounterBoundaryRectList[0];
        if (firstRect != null) {
          Vector2 center = firstRect.rect.center;
          Vector3 rectPos = new Vector3(center.x, 0f, center.y);
          if (mapMetaData.IsWithinBounds(rectPos) && mapMetaData.GetCellAt(rectPos) != null) {
            return rectPos;
          }
        }
      }

      return Vector3.zero;
    }

    private static Rect[] CaptureBoundarySnapshot(EncounterBoundaryChunkGameLogic chunk) {
      if (chunk == null || chunk.encounterBoundaryRectList == null || chunk.encounterBoundaryRectList.Count == 0) {
        return Array.Empty<Rect>();
      }

      int count = chunk.encounterBoundaryRectList.Count;
      Rect[] snapshots = new Rect[count];
      for (int i = 0; i < count; i++) {
        RectHolder holder = chunk.encounterBoundaryRectList[i];
        snapshots[i] = (holder != null) ? holder.rect : default(Rect);
      }
      return snapshots;
    }

    public bool MatchesContext(CombatGameState currentCombat, EncounterLayerData currentLayer) {
      if (!ReferenceEquals(combat, currentCombat) || !ReferenceEquals(encounterLayerData, currentLayer)) {
        return false;
      }

      EncounterBoundaryChunkGameLogic currentChunk = currentLayer.encounterBoundaryChunk;
      if (!ReferenceEquals(boundaryChunk, currentChunk)) {
        return false;
      }

      if (currentChunk == null || currentChunk.encounterBoundaryRectList == null) {
        return boundaryRects.Length == 0;
      }

      int count = currentChunk.encounterBoundaryRectList.Count;
      if (count != boundaryRects.Length) {
        return false;
      }

      for (int i = 0; i < count; i++) {
        RectHolder holder = currentChunk.encounterBoundaryRectList[i];
        Rect currentRect = (holder != null) ? holder.rect : default(Rect);
        if (currentRect != boundaryRects[i]) {
          return false;
        }
      }

      return true;
    }

    public float MaxSteepness => maxSteepness;
    public UnitType UnitType => unitType;

    public bool IsHexValidDrySpawn(Vector3 position) {
      HexPoint3 hex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(position));
      int idx = GetOrCreateHexIndex(hex);
      HexNode node = nodes[idx];

      // Off-grid world positions cannot safely reuse the hex-centre physics check
      if (FlatSqrDistance(position, node.WorldPos) > ON_HEX_EPSILON_SQR) {
        return pfm.EvaluateDrySpawnLive(combat, position, maxSteepness);
      }

      return IsNodeValidDrySpawn(idx);
    }

    /// <summary>
    /// Verifies that a vehicle standing at this hex can drive to at least one adjacent 24m hex
    /// within the slowest vehicle walk budget (95m) under vehicle slope, grade, and terrain-cost rules.
    /// </summary>
    public bool HasAffordableVehicleExit(Vector3 position, float maxWalkBudget) {
      if (unitType != UnitType.Vehicle) return true;

      HexPoint3 hex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(position));
      int idx = GetOrCreateHexIndex(hex);
      if (nodes[idx].TraversableState != TRAVERSABLE_YES) return false;

      EnsureEdgesEvaluated(idx);
      byte walkableMask = nodes[idx].WalkableNeighbourMask;
      if (walkableMask == 0) return false;

      Vector3 uPos = nodes[idx].TraversalPos;
      for (int dir = 0; dir < 6; dir++) {
        if ((walkableMask & (1 << dir)) == 0) continue;
        HexPoint3 vHex = NormalizeHex(hex.Step(dir));
        if (!hexToIndex.TryGetValue(vHex, out int vIdx)) continue;

        Vector3 vPos = nodes[vIdx].TraversalPos;
        float stepCost = ComputeVehicleStepCost(uPos, vPos, nodes[vIdx].IsTraversableStructure);
        if (stepCost < maxWalkBudget) {
          return true;
        }
      }

      return false;
    }

    public bool TryGetCachedLocalWalkable(Vector3 position, out bool valid) {
      valid = false;
      HexPoint3 hex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(position));
      int idx = GetOrCreateHexIndex(hex);
      HexNode node = nodes[idx];
      if (FlatSqrDistance(position, node.WorldPos) > ON_HEX_EPSILON_SQR) {
        return false;
      }
      if (node.LocalWalkableState == TRI_UNKNOWN) {
        return false;
      }
      valid = node.LocalWalkableState == TRI_YES;
      return true;
    }

    public void SetCachedLocalWalkable(Vector3 position, bool valid) {
      HexPoint3 hex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(position));
      int idx = GetOrCreateHexIndex(hex);
      HexNode node = nodes[idx];
      if (FlatSqrDistance(position, node.WorldPos) > ON_HEX_EPSILON_SQR) {
        return;
      }
      node.LocalWalkableState = valid ? TRI_YES : TRI_NO;
      nodes[idx] = node;
    }

    public bool CanReachTarget(
      Vector3 candidatePosition,
      Vector3 targetPosition,
      bool allowTargetZoneFallback,
      bool requireNonTrivialPath,
      out bool targetHasNoReachableComponents
    ) {
      targetHasNoReachableComponents = false;

      HexPoint3 candidateHex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(candidatePosition));
      int candidateIdx = GetOrCreateHexIndex(candidateHex);
      if (nodes[candidateIdx].TraversableState != TRAVERSABLE_YES) {
        return false;
      }

      int[] targetComponents = ResolveTargetComponents(
        targetPosition,
        allowTargetZoneFallback,
        out bool usedExactGoal,
        out HexPoint3 targetHex,
        out Vector3 targetSnappedPos
      );
      if (targetComponents == null || targetComponents.Length == 0) {
        targetHasNoReachableComponents = true;
        return false;
      }

      if (requireNonTrivialPath) {
        if (usedExactGoal) {
          if (candidateHex.Equals(targetHex)) return false;
        } else {
          // Vanilla DynamicLongRangePathfinder terminates immediately with a 1-waypoint path when start is already < 25m from snapped goal
          if (FlatSqrDistance(nodes[candidateIdx].WorldPos, targetSnappedPos) < (TARGET_ZONE_RADIUS * TARGET_ZONE_RADIUS)) {
            return false;
          }
        }
      }

      // If the candidate is in the target's connected component, flooding the target already labelled it
      int candidateComp = nodes[candidateIdx].ComponentId;
      if (candidateComp == 0) {
        return false;
      }

      for (int i = 0; i < targetComponents.Length; i++) {
        if (targetComponents[i] == candidateComp) {
          return true;
        }
      }

      return false;
    }

    /// <summary>
    /// Returns candidate traversable hex centres in the target's reachable component(s) that have at least one
    /// walkable neighbour edge. Callers still perform lazy dry-spawn, occupancy, and local-grid verification
    /// on selected candidates.
    /// </summary>
    public bool TryGetReachableHexes(Vector3 targetPosition, bool allowTargetZoneFallback, List<Vector3> results) {
      if (results == null) return false;
      results.Clear();

      int[] targetComponents = ResolveTargetComponents(targetPosition, allowTargetZoneFallback, out _, out _, out _);
      if (targetComponents == null || targetComponents.Length == 0) {
        return false;
      }

      for (int c = 0; c < targetComponents.Length; c++) {
        if (!componentNodes.TryGetValue(targetComponents[c], out List<int> indices)) continue;
        for (int i = 0; i < indices.Count; i++) {
          int idx = indices[i];
          if (nodes[idx].WalkableNeighbourMask != 0) {
            results.Add(nodes[idx].WorldPos);
          }
        }
      }

      return results.Count > 0;
    }

    private int[] ResolveTargetComponents(
      Vector3 targetPosition,
      bool allowTargetZoneFallback,
      out bool usedExactGoal,
      out HexPoint3 targetHex,
      out Vector3 targetSnappedPos
    ) {
      targetHex = NormalizeHex(hexGrid.GetClosestHexPoint3OnGrid(targetPosition));
      int targetIdx = GetOrCreateHexIndex(targetHex);
      targetSnappedPos = nodes[targetIdx].WorldPos;
      bool isOnHexCenter = FlatSqrDistance(targetPosition, targetSnappedPos) <= ON_HEX_EPSILON_SQR;

      bool targetIsDry = isOnHexCenter
        ? IsNodeValidDrySpawn(targetIdx)
        : pfm.EvaluateDrySpawnLive(combat, targetPosition, maxSteepness);

      usedExactGoal = targetIsDry || !allowTargetZoneFallback;

      if (usedExactGoal) {
        if (exactTargetComponentCache.TryGetValue(targetHex, out int[] cachedExact)) {
          return cachedExact;
        }

        int[] resolvedExact;
        if (nodes[targetIdx].TraversableState == TRAVERSABLE_YES) {
          int compId = GetOrFloodComponent(targetIdx);
          resolvedExact = (compId != 0) ? new int[] { compId } : Array.Empty<int>();
        } else if (targetIsDry && !encounterLayerData.IsInEncounterBounds(targetSnappedPos) && mapMetaData.IsWithinBounds(targetSnappedPos)) {
          // Vanilla permits the final waypoint outside encounter bounds when the target itself is outside bounds
          resolvedExact = ResolveOutsideTargetTerminalComponents(targetHex, targetSnappedPos);
        } else {
          resolvedExact = Array.Empty<int>();
        }

        exactTargetComponentCache[targetHex] = resolvedExact;
        return resolvedExact;
      }

      if (isOnHexCenter && zoneTargetComponentCache.TryGetValue(targetHex, out int[] cachedZone)) {
        return cachedZone;
      }

      // Non-dry target with zone fallback (e.g. PlotBase centre inside impassable buildings)
      List<int> found = new List<int>(2);
      const float maxDistSqr = TARGET_ZONE_RADIUS * TARGET_ZONE_RADIUS;
      for (int dq = -targetZoneHexRadius; dq <= targetZoneHexRadius; dq++) {
        for (int dr = -targetZoneHexRadius; dr <= targetZoneHexRadius; dr++) {
          int ds = -dq - dr;
          if (Math.Abs(ds) > targetZoneHexRadius) continue;

          HexPoint3 nearHex = new HexPoint3(targetHex.q + dq, targetHex.r + dr);
          int nearIdx = GetOrCreateHexIndex(nearHex);
          if (nodes[nearIdx].TraversableState != TRAVERSABLE_YES) continue;

          // Match both vanilla DynamicLongRangePathfinder (< 25m from snapped goal) and MC's <= 25m check from original targetPosition
          Vector3 nearPos = nodes[nearIdx].WorldPos;
          if (FlatSqrDistance(nearPos, targetPosition) > maxDistSqr) continue;
          if (FlatSqrDistance(nearPos, targetSnappedPos) >= maxDistSqr) continue;

          int compId = GetOrFloodComponent(nearIdx);
          if (compId != 0 && !found.Contains(compId)) {
            found.Add(compId);
          }
        }
      }

      int[] resolvedZone = (found.Count > 0) ? found.ToArray() : Array.Empty<int>();
      if (isOnHexCenter) {
        zoneTargetComponentCache[targetHex] = resolvedZone;
      }
      return resolvedZone;
    }

    private int[] ResolveOutsideTargetTerminalComponents(HexPoint3 targetHex, Vector3 targetWorldPos) {
      MapTerrainDataCell targetCell = mapMetaData.GetCellAt(targetWorldPos);
      if (targetCell == null || pfm.IsCellImpassableOrDeepWater(combat, targetCell, allowTraversableStructureOverWater: true)) {
        return Array.Empty<int>();
      }

      bool targetIsStructure = pfm.IsTraversableStructureCell(combat, targetCell);
      if (!targetIsStructure && targetCell.cachedSteepness > maxSteepness) {
        return Array.Empty<int>();
      }

      Vector3 targetTraversalPos = new Vector3(targetWorldPos.x, targetCell.cachedHeight, targetWorldPos.z);
      List<int> found = new List<int>(2);

      for (int dir = 0; dir < 6; dir++) {
        HexPoint3 insideHex = NormalizeHex(targetHex.Step(dir));
        int insideIdx = GetOrCreateHexIndex(insideHex);
        if (nodes[insideIdx].TraversableState != TRAVERSABLE_YES) continue;

        if (!EvaluateUndirectedEdge(
          nodes[insideIdx].TraversalPos,
          nodes[insideIdx].IsTraversableStructure,
          targetTraversalPos,
          targetIsStructure
        )) {
          continue;
        }

        int compId = GetOrFloodComponent(insideIdx);
        if (compId != 0 && !found.Contains(compId)) {
          found.Add(compId);
        }
      }

      return (found.Count > 0) ? found.ToArray() : Array.Empty<int>();
    }

    private int GetOrFloodComponent(int seedIdx) {
      if (nodes[seedIdx].TraversableState != TRAVERSABLE_YES) {
        return 0;
      }

      int existingComp = nodes[seedIdx].ComponentId;
      if (existingComp != 0) {
        return existingComp;
      }

      Stopwatch sw = Stopwatch.StartNew();
      int compId = ++nextComponentId;
      List<int> memberList = new List<int>(512);
      componentNodes[compId] = memberList;

      bfsQueue.Clear();
      HexNode seedNode = nodes[seedIdx];
      seedNode.ComponentId = compId;
      nodes[seedIdx] = seedNode;
      bfsQueue.Enqueue(seedIdx);

      while (bfsQueue.Count > 0) {
        int u = bfsQueue.Dequeue();
        memberList.Add(u);

        EnsureEdgesEvaluated(u);
        byte walkableMask = nodes[u].WalkableNeighbourMask;
        HexPoint3 uHex = nodes[u].Hex;

        for (int dir = 0; dir < 6; dir++) {
          if ((walkableMask & (1 << dir)) == 0) continue;
          HexPoint3 vHex = NormalizeHex(uHex.Step(dir));
          if (!hexToIndex.TryGetValue(vHex, out int v)) continue;
          if (nodes[v].ComponentId != 0) continue;

          HexNode vNode = nodes[v];
          vNode.ComponentId = compId;
          nodes[v] = vNode;
          bfsQueue.Enqueue(v);
        }
      }

      sw.Stop();
      TotalFloodMs += sw.Elapsed.TotalMilliseconds;
      return compId;
    }

    private bool IsNodeValidDrySpawn(int idx) {
      HexNode node = nodes[idx];
      if (node.DrySpawnState != TRI_UNKNOWN) {
        return node.DrySpawnState == TRI_YES;
      }

      // Evaluate dry spawn predicate independently of TraversableState so dry-vs-zone target classification
      // matches live IsCellValidDrySpawn even if a cell sits outside bounds or between steepness caps
      DrySpawnCacheEvaluations++;
      bool valid = mapMetaData.IsWithinBounds(node.WorldPos) && pfm.EvaluateDrySpawnLive(combat, node.WorldPos, maxSteepness);
      node.DrySpawnState = valid ? TRI_YES : TRI_NO;
      nodes[idx] = node;
      return valid;
    }

    private int GetOrCreateHexIndex(HexPoint3 hex) {
      hex = NormalizeHex(hex);
      if (hexToIndex.TryGetValue(hex, out int existingIdx)) {
        return existingIdx;
      }

      int idx = nodes.Count;
      hexToIndex[hex] = idx;
      HexNodesEvaluated++;

      Vector3 worldPos = hexGrid.HexPoint3ToCartesianWorld(hex);
      bool inMap = mapMetaData.IsWithinBounds(worldPos);
      Vector3 lerpedWorldPos = inMap
        ? new Vector3(worldPos.x, mapMetaData.GetLerpedHeightAt(worldPos), worldPos.z)
        : worldPos;

      HexNode node = new HexNode {
        Hex = hex,
        WorldPos = lerpedWorldPos,
        TraversalPos = lerpedWorldPos,
        TraversableState = TRAVERSABLE_NO,
        DrySpawnState = TRI_UNKNOWN,
        LocalWalkableState = TRI_UNKNOWN,
        IsTraversableStructure = false,
        EdgesCheckedMask = 0,
        WalkableNeighbourMask = 0,
        ComponentId = 0
      };

      if (inMap && encounterLayerData.IsInEncounterBounds(worldPos)) {
        MapTerrainDataCell cellData = mapMetaData.GetCellAt(worldPos);
        if (cellData != null && !pfm.IsCellImpassableOrDeepWater(combat, cellData, allowTraversableStructureOverWater: true)) {
          bool isTraversableStructure = pfm.IsTraversableStructureCell(combat, cellData);
          if (isTraversableStructure || cellData.cachedSteepness <= maxSteepness) {
            node.TraversableState = TRAVERSABLE_YES;
            node.IsTraversableStructure = isTraversableStructure;
            node.TraversalPos = new Vector3(worldPos.x, cellData.cachedHeight, worldPos.z);
          }
        }
      }

      nodes.Add(node);
      return idx;
    }

    private void EnsureEdgesEvaluated(int u) {
      HexNode uNode = nodes[u];
      if (uNode.EdgesCheckedMask == 0x3F || uNode.TraversableState != TRAVERSABLE_YES) {
        return;
      }

      HexPoint3 uHex = uNode.Hex;
      Vector3 uPos = uNode.TraversalPos;
      bool uIsStructure = uNode.IsTraversableStructure;

      for (int dir = 0; dir < 6; dir++) {
        byte uBit = (byte)(1 << dir);
        if ((nodes[u].EdgesCheckedMask & uBit) != 0) continue;

        HexPoint3 vHex = NormalizeHex(uHex.Step(dir));
        int v = GetOrCreateHexIndex(vHex);
        int oppDir = HexPoint3.Opposite(dir);
        byte vBit = (byte)(1 << oppDir);

        bool passable = false;
        if (nodes[v].TraversableState == TRAVERSABLE_YES) {
          EdgesEvaluated++;
          passable = EvaluateUndirectedEdge(
            uPos,
            uIsStructure,
            nodes[v].TraversalPos,
            nodes[v].IsTraversableStructure
          );
        }

        HexNode updatedU = nodes[u];
        updatedU.EdgesCheckedMask |= uBit;
        if (passable) updatedU.WalkableNeighbourMask |= uBit;
        nodes[u] = updatedU;

        HexNode updatedV = nodes[v];
        updatedV.EdgesCheckedMask |= vBit;
        if (passable) updatedV.WalkableNeighbourMask |= vBit;
        nodes[v] = updatedV;
      }
    }

    private bool EvaluateUndirectedEdge(
      Vector3 posA,
      bool isStructureA,
      Vector3 posB,
      bool isStructureB
    ) {
      float flatDist = posA.DistanceFlat(posB);
      if (flatDist <= 0.01f) return false;

      float realGrade = Mathf.Abs(posB.y - posA.y) / flatDist;
      if (realGrade > maxGrade) return false;

      // Check Bresenham intervening cells in both directions because vanilla BresenhamLine is asymmetric on diagonals
      if (pfm.HasImpassableInterveningCells(combat, posA, posB, maxSteepness)) return false;
      if (pfm.HasImpassableInterveningCells(combat, posB, posA, maxSteepness)) return false;

      try {
        if (unitType == UnitType.Vehicle) {
          if (FindVehicleBlockerReciprocal(posA, posB)) return false;
          if (!isStructureB && ComputeVehicleStepCost(posA, posB, isStructureB) >= PathFinderManager.UnwalkableStepCostThreshold) return false;
          if (!isStructureA && ComputeVehicleStepCost(posB, posA, isStructureA) >= PathFinderManager.UnwalkableStepCostThreshold) return false;
          return true;
        }

        bool checkedReciprocalBlocker = false;
        if (!isStructureB) {
          if (probeGrid.GetTerrainModifiedCost(posA, posB) >= PathFinderManager.UnwalkableStepCostThreshold) return false;
          checkedReciprocalBlocker = true;
        }

        if (!isStructureA) {
          if (probeGrid.GetTerrainModifiedCost(posB, posA) >= PathFinderManager.UnwalkableStepCostThreshold) return false;
          checkedReciprocalBlocker = true;
        }

        if (!checkedReciprocalBlocker && probeGrid.FindBlockerReciprocal(posA, posB)) {
          return false;
        }

        return true;
      } catch (Exception e) {
        Main.LogDebug($"[SpawnNavigationMap] Edge evaluation failed between '{posA}' and '{posB}': {e.Message}");
        return false;
      }
    }

    private float ComputeVehicleStepCost(Vector3 fromPos, Vector3 toPos, bool toIsStructure) {
      float flatDist = fromPos.DistanceFlat(toPos);
      if (flatDist <= 0.01f) return PathFinderManager.UnwalkableStepCostThreshold;

      float totalGrade = (toPos.y - fromPos.y) / flatDist;
      if (totalGrade > maxGrade || totalGrade < -maxGrade) return PathFinderManager.UnwalkableStepCostThreshold;

      // Mirror vanilla PathNodeGrid's 12m half-hex step accumulation (u -> mid -> v) so high-cost intermediate strips
      // cannot be hidden by a cheap destination tile
      Vector3 midWorld = new Vector3((fromPos.x + toPos.x) * 0.5f, 0f, (fromPos.z + toPos.z) * 0.5f);
      if (!mapMetaData.IsWithinBounds(midWorld)) return PathFinderManager.UnwalkableStepCostThreshold;
      MapTerrainDataCell midCell = mapMetaData.GetCellAt(midWorld);
      if (midCell == null || pfm.IsCellImpassableOrDeepWater(combat, midCell, allowTraversableStructureOverWater: true)) {
        return PathFinderManager.UnwalkableStepCostThreshold;
      }
      bool midIsStructure = pfm.IsTraversableStructureCell(combat, midCell);
      Vector3 midPos = new Vector3(midWorld.x, midCell.cachedHeight, midWorld.z);

      float firstHalf = ComputeVehicleSubStepCost(fromPos, midPos, midCell, midIsStructure);
      if (firstHalf >= PathFinderManager.UnwalkableStepCostThreshold) return PathFinderManager.UnwalkableStepCostThreshold;

      MapTerrainDataCell toCell = mapMetaData.GetCellAt(toPos);
      if (toCell == null) return PathFinderManager.UnwalkableStepCostThreshold;
      float secondHalf = ComputeVehicleSubStepCost(midPos, toPos, toCell, toIsStructure);
      if (secondHalf >= PathFinderManager.UnwalkableStepCostThreshold) return PathFinderManager.UnwalkableStepCostThreshold;

      return firstHalf + secondHalf;
    }

    private float ComputeVehicleSubStepCost(Vector3 fromPos, Vector3 toPos, MapTerrainDataCell toCell, bool toIsStructure) {
      float flatDist = fromPos.DistanceFlat(toPos);
      if (flatDist <= 0.01f) return 0f;

      float grade = (toPos.y - fromPos.y) / flatDist;
      if (grade > maxGrade || grade < -maxGrade) return PathFinderManager.UnwalkableStepCostThreshold;
      if (!toIsStructure && toCell.cachedSteepness > maxSteepness) return PathFinderManager.UnwalkableStepCostThreshold;
      if (SplatMapInfo.IsImpassable(toCell.terrainMask)) return PathFinderManager.UnwalkableStepCostThreshold;

      float gradeMod = (grade > minGrade) ? (1f + grade * gradeMultiplier) : 1f;
      float terrainCost = moveCostNormal;
      DesignMaskDef mask = mapMetaData.GetPriorityDesignMask(toCell);
      if (mask != null) {
        // Use the stricter of tracked/wheeled assault costs so both tracked and wheeled vehicles can safely traverse
        terrainCost = Mathf.Max(mask.moveCostTrackedAssault, mask.moveCostWheeledAssault);
      }

      return flatDist * gradeMod * terrainCost;
    }

    private bool FindVehicleBlockerReciprocal(Vector3 fromPos, Vector3 toPos) {
      return FindVehicleBlockerBetween(fromPos, toPos) || FindVehicleBlockerBetween(toPos, fromPos);
    }

    private bool FindVehicleBlockerBetween(Vector3 fromPos, Vector3 toPos) {
      Point startIdx = mapMetaData.GetIndex(fromPos);
      Point endIdx = mapMetaData.GetIndex(toPos);
      if (!mapMetaData.IsWithinBounds(startIdx) || !mapMetaData.IsWithinBounds(endIdx)) return true;

      List<Point> line = BresenhamLineUtil.BresenhamLine(startIdx, endIdx);
      if (line.Count < 3) return false;

      Point lastPt = line[line.Count - 1];
      float endHeight = mapMetaData.GetCellAt(lastPt).cachedHeight;
      for (int i = -1; i <= 1; i++) {
        for (int j = -1; j <= 1; j++) {
          if (i == 0 && j == 0) continue;
          int nx = lastPt.X + i;
          int nz = lastPt.Z + j;
          if (mapMetaData.IsWithinBounds(nx, nz)) {
            float nh = mapMetaData.GetCellAt(nx, nz).cachedHeight;
            if (PathNodeGrid.CheckForBlocker(endHeight, nh, blockerMaxGrade, (i != 0 && j != 0) ? CELL_DELTA_DIAG : CELL_DELTA)) {
              return true;
            }
          }
        }
      }

      float fromHeight = mapMetaData.GetCellAt(line[0]).cachedHeight;
      for (int k = 1; k < line.Count; k++) {
        Point prev = line[k - 1];
        Point cur = line[k];
        float curHeight = mapMetaData.GetCellAt(cur).cachedHeight;
        if (cur.Z == prev.Z) {
          if (PathNodeGrid.CheckForBlocker(fromHeight, curHeight, blockerMaxGrade, CELL_DELTA)) return true;
          if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + IncrementZ).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
          if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + DecrementZ).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
        } else if (cur.X == prev.X) {
          if (PathNodeGrid.CheckForBlocker(fromHeight, curHeight, blockerMaxGrade, CELL_DELTA)) return true;
          if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + DecrementX).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
          if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + IncrementX).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
        } else {
          if (PathNodeGrid.CheckForBlocker(fromHeight, curHeight, blockerMaxGrade, CELL_DELTA_DIAG)) return true;
          Point xStep = (cur.X > prev.X) ? IncrementX : DecrementX;
          if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + xStep).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
          if (cur.Z > prev.Z) {
            if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + IncrementZ).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
          } else if (cur.Z < prev.Z) {
            if (PathNodeGrid.CheckForBlocker(fromHeight, mapMetaData.GetCellAt(prev + DecrementZ).cachedHeight, blockerMaxGrade, CELL_DELTA)) return true;
          }
        }
        fromHeight = curHeight;
      }

      return false;
    }

    private static HexPoint3 NormalizeHex(HexPoint3 hex) {
      return (hex.y == 0) ? hex : new HexPoint3(hex.q, hex.r);
    }

    private static float FlatSqrDistance(Vector3 a, Vector3 b) {
      float dx = a.x - b.x;
      float dz = a.z - b.z;
      return (dx * dx) + (dz * dz);
    }
  }
}
