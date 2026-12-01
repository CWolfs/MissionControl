using UnityEngine;

using BattleTech;

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MissionControl {
  public class EncounterDataManager {
    private static EncounterDataManager instance;
    public static EncounterDataManager Instance {
      get {
        if (instance == null) instance = new EncounterDataManager();
        return instance;
      }
    }

    private struct CellRect : IEquatable<CellRect> {
      public int MinX;
      public int MaxX;
      public int MinZ;
      public int MaxZ;

      public bool Equals(CellRect other) => MinX == other.MinX && MaxX == other.MaxX && MinZ == other.MinZ && MaxZ == other.MaxZ;
      public override bool Equals(object obj) => obj is CellRect other && Equals(other);
      public override int GetHashCode() {
        unchecked {
          int h = MinX;
          h = (h * 397) ^ MaxX;
          h = (h * 397) ^ MinZ;
          h = (h * 397) ^ MaxZ;
          return h;
        }
      }
    }

    private struct TrackedCollider {
      public int InstanceId;
      public int Layer;
      public bool IsTrigger;
      public int MeshId;
      public Matrix4x4 LocalToWorld;
      public Bounds Bounds;
      public CellRect Rect;

      public bool Matches(TrackedCollider other) {
        return InstanceId == other.InstanceId
          && Layer == other.Layer
          && IsTrigger == other.IsTrigger
          && MeshId == other.MeshId
          && LocalToWorld == other.LocalToWorld
          && Bounds.min == other.Bounds.min
          && Bounds.max == other.Bounds.max;
      }
    }

    private sealed class TrackedObstruction {
      public int InstanceId;
      public string Guid;
      public bool BuildingDestroyed;
      public TerrainMaskFlags EffectiveTerrainMask;
      public bool IsBuildingHitAddWorthy;
      public List<TrackedCollider> Colliders;

      public bool Matches(TrackedObstruction other) {
        if (other == null) return false;
        if (InstanceId != other.InstanceId
            || !string.Equals(Guid, other.Guid, StringComparison.Ordinal)
            || BuildingDestroyed != other.BuildingDestroyed
            || EffectiveTerrainMask != other.EffectiveTerrainMask
            || IsBuildingHitAddWorthy != other.IsBuildingHitAddWorthy
            || Colliders.Count != other.Colliders.Count) {
          return false;
        }
        for (int i = 0; i < Colliders.Count; i++) {
          if (!Colliders[i].Matches(other.Colliders[i])) return false;
        }
        return true;
      }
    }

    private sealed class TrackedRegion {
      public int InstanceId;
      public RegionGameLogic Region;
      public string Guid;
      public Matrix4x4 LocalToWorld;
      public List<TrackedCollider> Colliders;
      public Bounds Bounds;
      public CellRect Rect;
      public bool HasBounds;

      public bool Matches(TrackedRegion other) {
        if (other == null) return false;
        if (InstanceId != other.InstanceId
            || HasBounds != other.HasBounds
            || !string.Equals(Guid, other.Guid, StringComparison.Ordinal)
            || LocalToWorld != other.LocalToWorld
            || Bounds.min != other.Bounds.min
            || Bounds.max != other.Bounds.max
            || Colliders.Count != other.Colliders.Count) {
          return false;
        }
        for (int i = 0; i < Colliders.Count; i++) {
          if (!Colliders[i].Matches(other.Colliders[i])) return false;
        }
        return true;
      }
    }

    private struct SavedMaskOverride {
      public TerrainMaskFlags OriginalMask;
      public TerrainMaskFlags AppliedMask;
    }

    private sealed class SceneGeometrySnapshot {
      public EncounterLayerData EncounterLayerData;
      public MapEncounterLayerDataCell[,] EncounterCells;
      public MapTerrainDataCell[,] TerrainCells;
      public int GridZ;
      public int GridX;
      public Vector3 TerrainPosition;
      public Vector3 TerrainSize;
      public bool QueriesHitTriggers;
      public bool QueriesHitBackfaces;
      public Dictionary<int, TrackedObstruction> Obstructions;
      public Dictionary<int, TrackedRegion> Regions;
      public Dictionary<int, float> OccupiedCellTerrainHeights;
    }

    private struct HitComponentCacheEntry {
      public RegionGameLogic Region;
      public ObstructionGameLogic Obstruction;
    }

    private SceneGeometrySnapshot lastSnapshot;
    private readonly Dictionary<MapTerrainDataCell, SavedMaskOverride> savedCustomMaskOverrides = new Dictionary<MapTerrainDataCell, SavedMaskOverride>();
    private RaycastHit[] raycastHitBuffer = new RaycastHit[64];
    private bool[] dirtyBitset;
    private readonly List<int> dirtyCellIndices = new List<int>(4096);

    // Per-contract load timing metrics (logged once at the end of Pass 2)
    private double layerInitMs;
    private double jsonMergeMs;
    private double pass1Ms;
    private int pass1Cells;
    private double propsMs;
    private double foundationsMs;
    private double chunksMs;
    private double triggersMs;
    private double pass2Ms;
    private int pass2Cells;
    private bool pass2WasIncremental;

    public void Reset() {
      lastSnapshot = null;
      savedCustomMaskOverrides.Clear();
      dirtyCellIndices.Clear();
      layerInitMs = 0;
      jsonMergeMs = 0;
      pass1Ms = 0;
      pass1Cells = 0;
      propsMs = 0;
      foundationsMs = 0;
      chunksMs = 0;
      triggersMs = 0;
      pass2Ms = 0;
      pass2Cells = 0;
      pass2WasIncremental = false;
    }

    public void RecordLayerInitMs(double ms) => layerInitMs = ms;
    public void RecordJsonMergeMs(double ms) => jsonMergeMs = ms;
    public void RecordPropsMs(double ms) => propsMs = ms;
    public void RecordFoundationsMs(double ms) => foundationsMs = ms;
    public void RecordChunksMs(double ms) => chunksMs = ms;
    public void RecordTriggersMs(double ms) => triggersMs = ms;

    public void HandlePlotsAndMapMetadataUpdate() {
      // TODO: When new buildings can be added - handle usecase where contract builder added new buildings - don't wipe that data
      if (MissionControl.Instance.IsCustomContractType) {
        var sw = Stopwatch.StartNew();
        OverridePlots();
        ResetAllBuildingData();
        GenerateEncounterLayerBuildingData();
        sw.Stop();
        pass1Ms = sw.Elapsed.TotalMilliseconds;
      }
    }

    public void HandleDeferredContractTypeBuild() {
      if (MissionControl.Instance.IsCustomContractType) {
        var sw = Stopwatch.StartNew();
        ProcessQueuedBuildingMounts();
        ResetAllBuildingData();
        GenerateEncounterLayerBuildingData();
        RefreshMapMetadata();
        sw.Stop();
        pass2Ms = sw.Elapsed.TotalMilliseconds;

        double totalMs = layerInitMs + jsonMergeMs + pass1Ms + propsMs + foundationsMs + chunksMs + triggersMs + pass2Ms;
        string key = MissionControl.Instance.CurrentContractType ?? "unknown";
        string mode = pass2WasIncremental ? "incremental" : "full";
        Main.Logger.Log(
          $"[MissionControl.Perf] Custom contract '{key}' build: total={totalMs:F0}ms " +
          $"(layer={layerInitMs:F0}ms, jsonMerge={jsonMergeMs:F0}ms, pass1={pass1Ms:F0}ms [{pass1Cells} cells], " +
          $"props={propsMs:F0}ms, foundations={foundationsMs:F0}ms, chunks={chunksMs:F0}ms, triggers={triggersMs:F0}ms, " +
          $"pass2={pass2Ms:F0}ms [{pass2Cells} cells, {mode}])"
        );
      }
    }

    public void OverridePlots() {
      GameObject plotParentGo = GameObject.Find("PlotParent");
      if (plotParentGo == null) return;

      // Disable all plots as some are initially on
      List<GameObject> allPlotVariantsList = GameObjextExtensions.GetAllPlotVariantsList();
      for (int i = 0; i < allPlotVariantsList.Count; i++) {
        GameObject plotVariant = allPlotVariantsList[i];
        if (plotVariant.activeSelf) plotVariant.SetActive(false);
      }

      // Enable all plots specified by Mission Control.
      // This support is better than vanilla as vanilla only allowed for one variant per plot
      // This allows for all variants for all plots
      PlotOverride plotOverride = MissionControl.Instance.EncounterLayerData.GetComponent<PlotOverride>();
      List<PlotOverrideEntry> plotOverrideEntries = plotOverride.plotOverrideEntryList;

      for (int i = 0; i < plotOverrideEntries.Count; i++) {
        PlotOverrideEntry plotOverrideEntry = plotOverrideEntries[i];
        Transform plotTransform = plotParentGo.transform.Find(plotOverrideEntry.plotName);
        if (plotTransform == null) continue;
        GameObject plotGo = plotTransform.gameObject;
        Transform variantTransform = plotTransform.Find(plotOverrideEntry.plotVariant);
        if (variantTransform == null) continue;
        GameObject plotVariantGo = variantTransform.gameObject;

        // Enable
        Main.LogDebug($"[EncounterDataManager.OverridePlots] Enabling plot '{plotOverrideEntry.plotName}' and variant '{plotOverrideEntry.plotVariant}'");
        if (!plotGo.activeSelf) plotGo.SetActive(true);
        if (!plotVariantGo.activeSelf) plotVariantGo.SetActive(true);
      }
    }

    public void ResetAllBuildingData() {
      Main.LogDebug($"[EncounterDataManager.ResetAllBuildingData] Resetting all old building data");
      List<BuildingRepresentation> buildingsInMap = GameObjextExtensions.GetBuildingsInMap();
      for (int i = 0; i < buildingsInMap.Count; i++) {
        BuildingRepresentation buildingRep = buildingsInMap[i];
        BattleTech.Building building = buildingRep.ParentBuilding;

        if (building != null) {
          building.isObjectiveTarget = false;
          building.isObjectiveActive = false;
          building.objectiveGUIDS.Clear();
        }

        ObstructionGameLogic obstructionGameLogic = buildingRep.GetComponent<ObstructionGameLogic>();
        if (obstructionGameLogic != null) {
          obstructionGameLogic.isObjectiveTarget = false;
        }
      }
    }

    public void ProcessQueuedBuildingMounts() {
      List<object[]> queuedBuildingMounts = MissionControl.Instance.QueuedBuildingMounts;
      if (queuedBuildingMounts.Count == 0) return;

      Physics.SyncTransforms();
      for (int i = 0; i < queuedBuildingMounts.Count; i++) {
        object[] mountInfo = queuedBuildingMounts[i];
        SetMountOnPosition((GameObject)mountInfo[0], (string)mountInfo[1]);
      }
      MissionControl.Instance.QueuedBuildingMounts.Clear();
    }

    public void SetMountOnPosition(GameObject target, string mountTargetPath) {
      GameObject go = GameObject.Find(mountTargetPath);
      if (go == null) {
        Main.Logger.LogError($"[EncounterDataManager.SetMountOnPositions] Target '{mountTargetPath}' could not be found");
        return;
      } else {
        Main.LogDebug($"[EncounterDataManager.SetMountOnPositions] Target '{mountTargetPath}' found with '{go.name}'");
      }

      Vector3 pos = go.transform.position;
      Collider[] colliders = go.GetComponentsInChildren<Collider>(false);
      Vector3 downDir = go.transform.TransformDirection(Vector3.down);

      bool foundHit = false;
      float highestY = float.MinValue;

      // Cast against all enabled target-owned colliders and choose the highest roof/surface hit
      for (int i = 0; i < colliders.Length; i++) {
        Collider col = colliders[i];
        if (col == null || !col.enabled) continue;
        Ray ray = new Ray(new Vector3(pos.x, col.bounds.max.y + 500f, pos.z), downDir);
        if (col.Raycast(ray, out RaycastHit hit, 1000f) && hit.point.y > highestY) {
          highestY = hit.point.y;
          foundHit = true;
        }
      }

      // Fallback if go.transform.position is offset horizontally from its child collider(s)
      if (!foundHit) {
        for (int i = 0; i < colliders.Length; i++) {
          Collider col = colliders[i];
          if (col == null || !col.enabled) continue;
          Vector3 colPos = col.transform.position;
          Ray ray = new Ray(new Vector3(colPos.x, colPos.y + 500f, colPos.z), downDir);
          if (col.Raycast(ray, out RaycastHit hit, 1000f) && hit.point.y > highestY) {
            highestY = hit.point.y;
            foundHit = true;
          }
        }
      }

      if (foundHit) {
        pos.y = highestY;
      }

      target.transform.position = pos;
    }

    public void GenerateEncounterLayerBuildingData() {
      Main.LogDebug($"[EncounterDataManager.GenerateEncounterLayerBuildingData] Generating building data");
      Physics.SyncTransforms();

      MissionControl mc = MissionControl.Instance;
      mc.RefreshCustomBuildingGuidLookup();

      Terrain terrain = Terrain.activeTerrain;
      Vector3 terrainSize = terrain.terrainData.size;
      float terrainZSize = terrainSize.z;
      float terrainXSize = terrainSize.x;
      Vector3 terrainPosition = terrain.transform.position;
      int cellSize = MapMetaDataExporter.cellSize;
      float halfMapCellSize = (float)cellSize / 2f;
      int halfMapCellSizeInt = cellSize / 2;

      EncounterLayerData encounterLayerData = mc.EncounterLayerData;
      MapMetaData mapMetaData = UnityGameInstance.BattleTechGame.Combat.MapMetaData;
      MapTerrainDataCell[,] terrainCells = mapMetaData.mapTerrainDataCells;
      int gridZ = terrainCells.GetLength(0);
      int gridX = terrainCells.GetLength(1);
      int maxValidZ = Mathf.Min(gridZ, Mathf.CeilToInt((terrainZSize - halfMapCellSize) / cellSize));
      int maxValidX = Mathf.Min(gridX, Mathf.CeilToInt((terrainXSize - halfMapCellSize) / cellSize));

      bool needGridAlloc = encounterLayerData.mapEncounterLayerDataCells == null
        || encounterLayerData.mapEncounterLayerDataCells.GetLength(0) != gridZ
        || encounterLayerData.mapEncounterLayerDataCells.GetLength(1) != gridX;

      bool terrainArrayReplaced = lastSnapshot != null && !ReferenceEquals(lastSnapshot.TerrainCells, terrainCells);
      bool encounterArrayReplaced = lastSnapshot != null && !ReferenceEquals(lastSnapshot.EncounterCells, encounterLayerData.mapEncounterLayerDataCells);

      if (terrainArrayReplaced) {
        savedCustomMaskOverrides.Clear();
      }

      if (needGridAlloc || terrainArrayReplaced || encounterArrayReplaced) {
        if (needGridAlloc) {
          encounterLayerData.mapEncounterLayerDataCells = new MapEncounterLayerDataCell[gridZ, gridX];
        }

        MapEncounterLayerDataCell[,] targetCells = encounterLayerData.mapEncounterLayerDataCells;
        for (int z = 0; z < gridZ; z++) {
          for (int x = 0; x < gridX; x++) {
            MapTerrainDataCell terrainCell = terrainCells[z, x];
            MapEncounterLayerDataCell cell = targetCells[z, x];
            if (cell == null) {
              cell = new MapEncounterLayerDataCell();
              targetCells[z, x] = cell;
            } else if (encounterArrayReplaced) {
              cell.buildingList = null;
              cell.regionGuidList = null;
              cell.tempBuildingCellHits = null;
            }
            cell.relatedTerrainCell = terrainCell;
            terrainCell.MapEncounterLayerDataCell = cell;
            terrainCell.UpdateCachedValues();
          }
        }
      }

      MapEncounterLayerDataCell[,] encounterCells = encounterLayerData.mapEncounterLayerDataCells;
      bool queriesHitTriggers = Physics.queriesHitTriggers;
      bool queriesHitBackfaces = Physics.queriesHitBackfaces;

      bool canIncremental = !needGridAlloc
        && !terrainArrayReplaced
        && !encounterArrayReplaced
        && lastSnapshot != null
        && ReferenceEquals(lastSnapshot.EncounterLayerData, encounterLayerData)
        && lastSnapshot.GridZ == gridZ
        && lastSnapshot.GridX == gridX
        && lastSnapshot.TerrainPosition == terrainPosition
        && lastSnapshot.TerrainSize == terrainSize
        && lastSnapshot.QueriesHitTriggers == queriesHitTriggers
        && lastSnapshot.QueriesHitBackfaces == queriesHitBackfaces;

      int totalCells = gridZ * gridX;
      if (dirtyBitset == null || dirtyBitset.Length != totalCells) {
        dirtyBitset = new bool[totalCells];
      } else {
        Array.Clear(dirtyBitset, 0, totalCells);
      }
      dirtyCellIndices.Clear();

      // Snapshot current active scene obstructions & regions using tight per-collider bounds
      Dictionary<int, TrackedObstruction> currentObstructions = CollectActiveObstructions(terrainPosition.x, terrainPosition.z, cellSize, maxValidX, maxValidZ);
      Dictionary<int, TrackedRegion> currentRegions = CollectActiveRegions(terrainPosition.x, terrainPosition.z, cellSize, maxValidX, maxValidZ);

      RegionGameLogic[] layerRegions = encounterLayerData.GetComponentsInChildren<RegionGameLogic>();
      Dictionary<int, float> nextOccupiedCellTerrainHeights;

      if (!canIncremental) {
        nextOccupiedCellTerrainHeights = new Dictionary<int, float>();

        // Reset both layer-owned and scene-tracked active regions
        HashSet<int> resetRegionIds = new HashSet<int>();
        for (int i = 0; i < layerRegions.Length; i++) {
          RegionGameLogic r = layerRegions[i];
          if (r != null && resetRegionIds.Add(r.GetInstanceID())) {
            r.InitRegionForRayCasting();
          }
        }
        foreach (var kvp in currentRegions) {
          if (kvp.Value.Region != null && resetRegionIds.Add(kvp.Key)) {
            kvp.Value.Region.InitRegionForRayCasting();
          }
        }

        // Restore any previously overridden custom masks belonging to the current terrain grid
        if (savedCustomMaskOverrides.Count > 0) {
          foreach (var kvp in savedCustomMaskOverrides) {
            RestoreSavedTerrainMask(kvp.Key, kvp.Value);
          }
          savedCustomMaskOverrides.Clear();
        }

        // If doing a fallback full pass on the same encounter array, also mark previously-occupied rects dirty so stale hits get cleared
        if (lastSnapshot != null && ReferenceEquals(lastSnapshot.EncounterCells, encounterCells) && lastSnapshot.GridX == gridX && lastSnapshot.GridZ == gridZ) {
          foreach (TrackedObstruction oldObs in lastSnapshot.Obstructions.Values) {
            for (int c = 0; c < oldObs.Colliders.Count; c++) {
              MarkRectDirty(oldObs.Colliders[c].Rect, gridX);
            }
          }
          foreach (TrackedRegion oldReg in lastSnapshot.Regions.Values) {
            if (oldReg.HasBounds) MarkRectDirty(oldReg.Rect, gridX);
          }
        }

        foreach (TrackedObstruction obs in currentObstructions.Values) {
          for (int c = 0; c < obs.Colliders.Count; c++) {
            MarkRectDirty(obs.Colliders[c].Rect, gridX);
          }
        }
        foreach (TrackedRegion reg in currentRegions.Values) {
          if (reg.HasBounds) MarkRectDirty(reg.Rect, gridX);
        }
      } else {
        nextOccupiedCellTerrainHeights = new Dictionary<int, float>(lastSnapshot.OccupiedCellTerrainHeights);

        // If any previously building-occupied cell had its terrainHeight modified by a biome/map mod, mark it dirty
        foreach (var kvp in lastSnapshot.OccupiedCellTerrainHeights) {
          int flatIdx = kvp.Key;
          int z = flatIdx / gridX;
          int x = flatIdx - (z * gridX);
          if (terrainCells[z, x].terrainHeight != kvp.Value) {
            MarkCellDirty(flatIdx);
          }
        }

        // Diff active obstructions against Pass 1 snapshot
        foreach (var kvp in currentObstructions) {
          if (!lastSnapshot.Obstructions.TryGetValue(kvp.Key, out TrackedObstruction oldObs)) {
            for (int c = 0; c < kvp.Value.Colliders.Count; c++) {
              MarkRectDirty(kvp.Value.Colliders[c].Rect, gridX);
            }
          } else if (!kvp.Value.Matches(oldObs)) {
            for (int c = 0; c < oldObs.Colliders.Count; c++) {
              MarkRectDirty(oldObs.Colliders[c].Rect, gridX);
            }
            for (int c = 0; c < kvp.Value.Colliders.Count; c++) {
              MarkRectDirty(kvp.Value.Colliders[c].Rect, gridX);
            }
          }
        }

        foreach (var kvp in lastSnapshot.Obstructions) {
          if (!currentObstructions.ContainsKey(kvp.Key)) {
            for (int c = 0; c < kvp.Value.Colliders.Count; c++) {
              MarkRectDirty(kvp.Value.Colliders[c].Rect, gridX);
            }
          }
        }

        HashSet<int> regionsToReset = new HashSet<int>();

        foreach (var kvp in currentRegions) {
          if (!lastSnapshot.Regions.TryGetValue(kvp.Key, out TrackedRegion oldReg)) {
            if (kvp.Value.HasBounds) MarkRectDirty(kvp.Value.Rect, gridX);
            regionsToReset.Add(kvp.Key);
          } else if (!kvp.Value.Matches(oldReg)) {
            if (oldReg.HasBounds) MarkRectDirty(oldReg.Rect, gridX);
            if (kvp.Value.HasBounds) MarkRectDirty(kvp.Value.Rect, gridX);
            regionsToReset.Add(kvp.Key);
          }
        }

        foreach (var kvp in lastSnapshot.Regions) {
          if (!currentRegions.ContainsKey(kvp.Key)) {
            if (kvp.Value.HasBounds) MarkRectDirty(kvp.Value.Rect, gridX);
          }
        }

        // Any active region overlapping a dirty cell must be rebuilt completely so buildingGuidsInRegion stays exact
        bool expanded;
        do {
          expanded = false;
          foreach (var kvp in currentRegions) {
            if (regionsToReset.Contains(kvp.Key) || !kvp.Value.HasBounds) continue;
            if (RectHasAnyDirtyCell(kvp.Value.Rect, gridX)) {
              regionsToReset.Add(kvp.Key);
              MarkRectDirty(kvp.Value.Rect, gridX);
              expanded = true;
            }
          }
        } while (expanded);

        // Reset every affected tracked region directly (covers both layer-owned and mod-owned regions)
        foreach (int regionId in regionsToReset) {
          if (currentRegions.TryGetValue(regionId, out TrackedRegion tr) && tr.Region != null) {
            tr.Region.InitRegionForRayCasting();
          }
        }
      }

      if (lastSnapshot == null) {
        pass1Cells = dirtyCellIndices.Count;
      } else {
        pass2Cells = dirtyCellIndices.Count;
        pass2WasIncremental = canIncremental;
      }

      // Reusable scratch structures across all dirty cells in this pass
      Dictionary<string, int> regionRaycastHits = new Dictionary<string, int>(8);
      List<RegionGameLogic> regionGameObjectList = new List<RegionGameLogic>(8);
      List<ObstructionGameLogic> obstructionGameObjectList = new List<ObstructionGameLogic>(8);
      Dictionary<Transform, HitComponentCacheEntry> transformComponentCache = new Dictionary<Transform, HitComponentCacheEntry>(256);

      Vector3 raycastOrigin = new Vector3(0f, 1000f, 0f);

      for (int idx = 0; idx < dirtyCellIndices.Count; idx++) {
        int flatIdx = dirtyCellIndices[idx];
        int zCellIndex = flatIdx / gridX;
        int xCellIndex = flatIdx - (zCellIndex * gridX);

        MapTerrainDataCell terrainCell = terrainCells[zCellIndex, xCellIndex];
        if (savedCustomMaskOverrides.TryGetValue(terrainCell, out SavedMaskOverride savedMask)) {
          RestoreSavedTerrainMask(terrainCell, savedMask);
          savedCustomMaskOverrides.Remove(terrainCell);
        }

        MapEncounterLayerDataCell mapEncounterLayerDataCell = encounterCells[zCellIndex, xCellIndex];
        if (mapEncounterLayerDataCell == null) {
          mapEncounterLayerDataCell = new MapEncounterLayerDataCell();
          encounterCells[zCellIndex, xCellIndex] = mapEncounterLayerDataCell;
        } else {
          mapEncounterLayerDataCell.buildingList = null;
          mapEncounterLayerDataCell.regionGuidList = null;
          mapEncounterLayerDataCell.tempBuildingCellHits = null;
        }

        float i = halfMapCellSize + (zCellIndex * cellSize);
        float j = halfMapCellSize + (xCellIndex * cellSize);

        int hitIndex = 0;
        regionRaycastHits.Clear();
        regionGameObjectList.Clear();
        obstructionGameObjectList.Clear();

        for (int k = -halfMapCellSizeInt; k < halfMapCellSizeInt; k++) {
          raycastOrigin.z = i + (float)k + terrainPosition.z;

          for (int l = -halfMapCellSizeInt; l < halfMapCellSizeInt; l++) {
            raycastOrigin.x = j + (float)l + terrainPosition.x;

            int hitCount = RaycastDownNonAlloc(raycastOrigin, Vector3.down, Mathf.Infinity);

            for (int m = 0; m < hitCount; m++) {
              Transform hitTransform = raycastHitBuffer[m].transform;
              if (!transformComponentCache.TryGetValue(hitTransform, out HitComponentCacheEntry compEntry)) {
                compEntry = new HitComponentCacheEntry {
                  Region = hitTransform.GetComponent<RegionGameLogic>(),
                  Obstruction = hitTransform.GetComponentInParent<ObstructionGameLogic>()
                };
                transformComponentCache[hitTransform] = compEntry;
              }

              RegionGameLogic regionGameLogic = compEntry.Region;
              if (regionGameLogic != null && !string.IsNullOrEmpty(regionGameLogic.encounterObjectGuid)) {
                string regionGuid = regionGameLogic.encounterObjectGuid;
                if (!regionRaycastHits.TryGetValue(regionGuid, out int existingHits)) {
                  regionRaycastHits[regionGuid] = 1;
                } else {
                  regionRaycastHits[regionGuid] = existingHits + 1;
                }
                if (!regionGameObjectList.Contains(regionGameLogic)) {
                  regionGameObjectList.Add(regionGameLogic);
                }
              }

              ObstructionGameLogic obstructionGameLogicInParent = compEntry.Obstruction;
              if (obstructionGameLogicInParent != null && raycastHitBuffer[m].point.y > terrainCell.terrainHeight) {
                if (obstructionGameLogicInParent.IsBuildingHitAddWorthy) {
                  if (!obstructionGameObjectList.Contains(obstructionGameLogicInParent)) {
                    obstructionGameObjectList.Add(obstructionGameLogicInParent);
                  }
                }

                // Remove the terrain mask where a custom prop is so it doesn't cause weird effects like water effects on a bridge prop
                if (mc.IsCustomBuildingGuid(obstructionGameLogicInParent.GUID)) {
                  TerrainMaskFlags newMask = obstructionGameLogicInParent.buildingDestroyed
                    ? obstructionGameLogicInParent.terrainMaskLeftWhenDestroyed
                    : obstructionGameLogicInParent.TerrainMask;
                  if (!savedCustomMaskOverrides.TryGetValue(terrainCell, out SavedMaskOverride existingOverride)) {
                    savedCustomMaskOverrides[terrainCell] = new SavedMaskOverride {
                      OriginalMask = terrainCell.terrainMask,
                      AppliedMask = newMask
                    };
                  } else {
                    existingOverride.AppliedMask = newMask;
                    savedCustomMaskOverrides[terrainCell] = existingOverride;
                  }
                  terrainCell.terrainMask = newMask;
                }

                Vector3 normal = raycastHitBuffer[m].normal;
                BuildingRaycastHit buildingRaycastHit = new BuildingRaycastHit {
                  buildingSteepness = 90f - 57.29578f * Mathf.Atan2(normal.y, Mathf.Sqrt(normal.x * normal.x + normal.z * normal.z)),
                  buildingHeight = raycastHitBuffer[m].point.y,
                  buildingGuid = obstructionGameLogicInParent.encounterObjectGuid,
                  hitIndex = hitIndex
                };

                mapEncounterLayerDataCell.AddBuildingHit(buildingRaycastHit);
              }
            }
            hitIndex++;
          }
        }

        for (int r = 0; r < regionGameObjectList.Count; r++) {
          RegionGameLogic regionGameLogic = regionGameObjectList[r];
          bool isCustomBuilding = mc.IsCustomBuildingGuid(regionGameLogic.encounterObjectGuid);
          if (regionRaycastHits[regionGameLogic.encounterObjectGuid] >= 10 || isCustomBuilding) {
            mapEncounterLayerDataCell.AddRegion(regionGameLogic);
            for (int o = 0; o < obstructionGameObjectList.Count; o++) {
              regionGameLogic.AddBuildingGuidToRegion(obstructionGameObjectList[o].encounterObjectGuid);
            }
          }
        }

        mapEncounterLayerDataCell.AverageTheBuildingHits();
        mapEncounterLayerDataCell.SortBuildingListByHeight();

        if (mapEncounterLayerDataCell.HasBuilding) {
          nextOccupiedCellTerrainHeights[flatIdx] = terrainCell.terrainHeight;
        } else {
          nextOccupiedCellTerrainHeights.Remove(flatIdx);
        }

        mapEncounterLayerDataCell.relatedTerrainCell = terrainCell;
        terrainCell.MapEncounterLayerDataCell = mapEncounterLayerDataCell;
        terrainCell.UpdateCachedValues();
      }

      lastSnapshot = new SceneGeometrySnapshot {
        EncounterLayerData = encounterLayerData,
        EncounterCells = encounterCells,
        TerrainCells = terrainCells,
        GridZ = gridZ,
        GridX = gridX,
        TerrainPosition = terrainPosition,
        TerrainSize = terrainSize,
        QueriesHitTriggers = queriesHitTriggers,
        QueriesHitBackfaces = queriesHitBackfaces,
        Obstructions = currentObstructions,
        Regions = currentRegions,
        OccupiedCellTerrainHeights = nextOccupiedCellTerrainHeights
      };
    }

    private static void RestoreSavedTerrainMask(MapTerrainDataCell terrainCell, SavedMaskOverride saved) {
      if (terrainCell == null) return;
      if (terrainCell.terrainMask == saved.AppliedMask) {
        terrainCell.terrainMask = saved.OriginalMask;
      } else {
        // Preserve flags added by biome/mod effects after MC applied its override
        TerrainMaskFlags addedLater = terrainCell.terrainMask & ~saved.AppliedMask;
        terrainCell.terrainMask = saved.OriginalMask | addedLater;
      }
    }

    private int RaycastDownNonAlloc(Vector3 origin, Vector3 direction, float maxDistance) {
      while (true) {
        int count = Physics.RaycastNonAlloc(origin, direction, raycastHitBuffer, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal);
        if (count < raycastHitBuffer.Length) {
          return count;
        }
        raycastHitBuffer = new RaycastHit[raycastHitBuffer.Length * 2];
      }
    }

    private static TrackedCollider BuildTrackedCollider(Collider col, Bounds b, CellRect rect) {
      int meshId = 0;
      if (col is MeshCollider mc && mc.sharedMesh != null) {
        meshId = mc.sharedMesh.GetInstanceID();
      }
      return new TrackedCollider {
        InstanceId = col.GetInstanceID(),
        Layer = col.gameObject.layer,
        IsTrigger = col.isTrigger,
        MeshId = meshId,
        LocalToWorld = col.transform.localToWorldMatrix,
        Bounds = b,
        Rect = rect
      };
    }

    private Dictionary<int, TrackedObstruction> CollectActiveObstructions(float terrainOriginX, float terrainOriginZ, int cellSize, int maxValidX, int maxValidZ) {
      ObstructionGameLogic[] obstructions = UnityEngine.Object.FindObjectsOfType<ObstructionGameLogic>();
      var result = new Dictionary<int, TrackedObstruction>(obstructions.Length);

      for (int i = 0; i < obstructions.Length; i++) {
        ObstructionGameLogic obs = obstructions[i];
        if (obs == null) continue;

        Collider[] colliders = obs.GetComponentsInChildren<Collider>(false);
        var trackedCols = new List<TrackedCollider>(colliders.Length);

        for (int c = 0; c < colliders.Length; c++) {
          Collider col = colliders[c];
          if (col == null || !col.enabled) continue;
          Bounds b = col.bounds;
          if (b.size.sqrMagnitude <= 1e-8f) continue;

          if (TryBoundsToCellRect(b, terrainOriginX, terrainOriginZ, cellSize, maxValidX, maxValidZ, out CellRect rect)) {
            trackedCols.Add(BuildTrackedCollider(col, b, rect));
          }
        }

        int id = obs.GetInstanceID();
        result[id] = new TrackedObstruction {
          InstanceId = id,
          Guid = obs.encounterObjectGuid,
          BuildingDestroyed = obs.buildingDestroyed,
          EffectiveTerrainMask = obs.buildingDestroyed ? obs.terrainMaskLeftWhenDestroyed : obs.TerrainMask,
          IsBuildingHitAddWorthy = obs.IsBuildingHitAddWorthy,
          Colliders = trackedCols
        };
      }

      return result;
    }

    private Dictionary<int, TrackedRegion> CollectActiveRegions(float terrainOriginX, float terrainOriginZ, int cellSize, int maxValidX, int maxValidZ) {
      RegionGameLogic[] regions = UnityEngine.Object.FindObjectsOfType<RegionGameLogic>();
      var result = new Dictionary<int, TrackedRegion>(regions.Length);

      for (int i = 0; i < regions.Length; i++) {
        RegionGameLogic region = regions[i];
        if (region == null) continue;

        bool hasBounds = false;
        Bounds bounds = default(Bounds);

        Collider[] regionColliders = region.GetComponents<Collider>();
        var trackedCols = new List<TrackedCollider>(regionColliders.Length);
        for (int c = 0; c < regionColliders.Length; c++) {
          Collider col = regionColliders[c];
          if (col == null || !col.enabled) continue;
          Bounds cb = col.bounds;
          if (cb.size.sqrMagnitude <= 1e-8f) continue;

          if (!hasBounds) {
            bounds = cb;
            hasBounds = true;
          } else {
            bounds.Encapsulate(cb);
          }

          TryBoundsToCellRect(cb, terrainOriginX, terrainOriginZ, cellSize, maxValidX, maxValidZ, out CellRect cRect);
          trackedCols.Add(BuildTrackedCollider(col, cb, cRect));
        }

        RegionPointGameLogic[] pts = region.regionPointList;
        if (pts != null && pts.Length > 0) {
          for (int p = 0; p < pts.Length; p++) {
            if (pts[p] == null) continue;
            Vector3 pos = pts[p].transform.position;
            if (!hasBounds) {
              bounds = new Bounds(pos, Vector3.zero);
              hasBounds = true;
            } else {
              bounds.Encapsulate(pos);
            }
          }
        }

        CellRect rect = default(CellRect);
        bool validRect = hasBounds && TryBoundsToCellRect(bounds, terrainOriginX, terrainOriginZ, cellSize, maxValidX, maxValidZ, out rect);

        int id = region.GetInstanceID();
        result[id] = new TrackedRegion {
          InstanceId = id,
          Region = region,
          Guid = region.encounterObjectGuid,
          LocalToWorld = region.transform.localToWorldMatrix,
          Colliders = trackedCols,
          Bounds = bounds,
          Rect = rect,
          HasBounds = validRect
        };
      }

      return result;
    }

    private static bool TryBoundsToCellRect(Bounds bounds, float terrainOriginX, float terrainOriginZ, int cellSize, int maxValidX, int maxValidZ, out CellRect rect) {
      int minX = Mathf.FloorToInt((bounds.min.x - terrainOriginX) / cellSize);
      int maxX = Mathf.FloorToInt((bounds.max.x - terrainOriginX) / cellSize) + 1;
      int minZ = Mathf.FloorToInt((bounds.min.z - terrainOriginZ) / cellSize);
      int maxZ = Mathf.FloorToInt((bounds.max.z - terrainOriginZ) / cellSize) + 1;

      if (minX < 0) minX = 0;
      if (minZ < 0) minZ = 0;
      if (maxX >= maxValidX) maxX = maxValidX - 1;
      if (maxZ >= maxValidZ) maxZ = maxValidZ - 1;

      if (minX > maxX || minZ > maxZ) {
        rect = default(CellRect);
        return false;
      }

      rect = new CellRect {
        MinX = minX,
        MaxX = maxX,
        MinZ = minZ,
        MaxZ = maxZ
      };
      return true;
    }

    private void MarkCellDirty(int flatIdx) {
      if (!dirtyBitset[flatIdx]) {
        dirtyBitset[flatIdx] = true;
        dirtyCellIndices.Add(flatIdx);
      }
    }

    private void MarkRectDirty(CellRect rect, int gridX) {
      for (int z = rect.MinZ; z <= rect.MaxZ; z++) {
        int rowBase = z * gridX;
        for (int x = rect.MinX; x <= rect.MaxX; x++) {
          int flatIdx = rowBase + x;
          if (!dirtyBitset[flatIdx]) {
            dirtyBitset[flatIdx] = true;
            dirtyCellIndices.Add(flatIdx);
          }
        }
      }
    }

    private bool RectHasAnyDirtyCell(CellRect rect, int gridX) {
      for (int z = rect.MinZ; z <= rect.MaxZ; z++) {
        int rowBase = z * gridX;
        for (int x = rect.MinX; x <= rect.MaxX; x++) {
          if (dirtyBitset[rowBase + x]) return true;
        }
      }
      return false;
    }

    private void RefreshMapMetadata() {
      foreach (MapTerrainDataCell mapTerrainDataCell in UnityGameInstance.BattleTechGame.Combat.MapMetaData.mapTerrainDataCells) {
        mapTerrainDataCell.UpdateCachedValues();
      }
    }
  }
}
