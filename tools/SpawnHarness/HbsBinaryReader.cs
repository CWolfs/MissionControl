using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SpawnHarness;

[Flags]
public enum TerrainMaskFlags {
  None = 0x0,
  Water = 0x8,
  Forest = 0x10,
  Rough = 0x20,
  Custom = 0x40,
  Road = 0x80,
  DeepWater = 0x100,
  Impassable = 0x200,
  DestroyedBuilding = 0x400,
  MapBoundary = 0x800,
  DropshipLandingZone = 0x1000,
  DangerousLocation = 0x2000,
  UseTerrain = 0x4000,
  DropPodLandingZone = 0x8000
}

public static class SplatMapInfo {
  public static bool IsWater(TerrainMaskFlags v) => (v & TerrainMaskFlags.Water) != 0;
  public static bool IsDeepWater(TerrainMaskFlags v) => (v & TerrainMaskFlags.DeepWater) != 0;
  public static bool IsForest(TerrainMaskFlags v) => (v & TerrainMaskFlags.Forest) != 0;
  public static bool IsRough(TerrainMaskFlags v) => (v & TerrainMaskFlags.Rough) != 0;
  public static bool IsCustom(TerrainMaskFlags v) => (v & TerrainMaskFlags.Custom) != 0;
  public static bool IsRoad(TerrainMaskFlags v) => (v & TerrainMaskFlags.Road) != 0;
  public static bool IsImpassable(TerrainMaskFlags v) => (v & TerrainMaskFlags.Impassable) != 0;
  public static bool IsDestroyedBuilding(TerrainMaskFlags v) => (v & TerrainMaskFlags.DestroyedBuilding) != 0;
  public static bool IsMapBoundary(TerrainMaskFlags v) => (v & TerrainMaskFlags.MapBoundary) != 0;
  public static bool IsDropshipLandingZone(TerrainMaskFlags v) => (v & TerrainMaskFlags.DropshipLandingZone) != 0;
  public static bool IsDangerousLocation(TerrainMaskFlags v) => (v & TerrainMaskFlags.DangerousLocation) != 0;
  public static bool IsDropPodLandingZone(TerrainMaskFlags v) => (v & TerrainMaskFlags.DropPodLandingZone) != 0;
}

public sealed class DesignMaskInfo {
  public string Id = "";
  public float MoveCostMechLight = 1.0f;
  public float MoveCostTrackedAssault = 1.0f;
  public float MoveCostWheeledAssault = 1.0f;
}

public sealed class HbsStream {
  private readonly byte[] data;
  public int Offset;

  public HbsStream(byte[] bytes) {
    data = bytes;
    Offset = 0;
  }

  public int Remaining => data.Length - Offset;

  public int GetInt() {
    byte tag = data[Offset];
    if (tag != 1) throw new InvalidDataException($"Expected INT(1), got {tag} at offset {Offset}");
    int val = data[Offset + 1] | (data[Offset + 2] << 8) | (data[Offset + 3] << 16) | (data[Offset + 4] << 24);
    Offset += 5;
    return val;
  }

  public float GetFloat() {
    byte tag = data[Offset];
    if (tag != 7) throw new InvalidDataException($"Expected FLOAT(7), got {tag} at offset {Offset}");
    float val = BitConverter.ToSingle(data, Offset + 1);
    Offset += 5;
    return val;
  }

  public string GetString() {
    byte tag = data[Offset];
    if (tag != 13) throw new InvalidDataException($"Expected STRING(13), got {tag} at offset {Offset}");
    Offset++;
    int len = GetInt();
    if (len == 0) return string.Empty;
    char[] chars = new char[len];
    for (int i = 0; i < len; i++) {
      chars[i] = (char)(data[Offset] | (data[Offset + 1] << 8));
      Offset += 2;
    }
    return new string(chars);
  }
}

public sealed class MapTerrainCell {
  public float TerrainHeight;
  public float TerrainSteepness;
  public TerrainMaskFlags TerrainMask;

  // EncounterLayerData RaycastInfo overlay
  public bool HasBuilding;
  public float BuildingHeight;
  public float BuildingSteepness;
  public string BuildingGuid;
  public TerrainMaskFlags BuildingMask = TerrainMaskFlags.None;
  public bool IsBridgeOrWalkableStructure;

  // Cached values matching MapTerrainDataCell.UpdateCachedValues()
  public float CachedHeight;
  public float CachedSteepness;

  public void UpdateCached() {
    if (HasBuilding) {
      CachedHeight = MathF.Max(BuildingHeight, TerrainHeight);
      CachedSteepness = BuildingSteepness;
    } else {
      CachedHeight = TerrainHeight;
      CachedSteepness = TerrainSteepness;
    }
  }
}

public sealed class MapData {
  public const int CellSize = 4;
  public const float HalfWidth = 1024f;

  public static readonly MapTerrainCell InvalidCell = new() {
    TerrainSteepness = 1000f,
    CachedSteepness = 1000f,
    TerrainHeight = 2000f,
    CachedHeight = 2000f,
    TerrainMask = TerrainMaskFlags.Impassable
  };

  public string MapName = "";
  public string SourcePath = "";
  public string RaycastSourcePath = "";
  public string BiomeDesignMaskName = "";
  public string WaterDesignMaskName = "";
  public string DeepWaterDesignMaskName = "";
  public string ForestDesignMaskName = "";
  public string RoughDesignMaskName = "";
  public string CustomDesignMaskName = "";
  public string RoadDesignMaskName = "";
  public string BiomeSkin = "";
  public int Width;
  public int Height;
  public MapTerrainCell[,] Cells = null!; // [z, x]
  public Dictionary<int, DesignMaskInfo> DesignMasks = new();
  public int BuildingCellCount;

  public bool IsWithinBounds(int x, int z) => x >= 1 && x < Width - 1 && z >= 1 && z < Height - 1;
  public bool IsWithinBounds(Point p) => IsWithinBounds(p.X, p.Z);
  public bool IsWithinBounds(Vec3 worldPos) => IsWithinBounds(GetIndex(worldPos));

  public int GetXIndex(float worldX) {
    float num = (worldX + HalfWidth + CellSize * 0.5f) / 2048f;
    return (int)(Height * num);
  }

  public int GetZIndex(float worldZ) {
    float num = (worldZ + HalfWidth + CellSize * 0.5f) / 2048f;
    return (int)(Width * num);
  }

  public Point GetIndex(Vec3 worldPos) => new(GetXIndex(worldPos.X), GetZIndex(worldPos.Z));

  public MapTerrainCell GetCellAt(Vec3 worldPos) {
    int x = GetXIndex(worldPos.X);
    int z = GetZIndex(worldPos.Z);
    if (x >= 0 && x < Height && z >= 0 && z < Height) {
      return Cells[z, x];
    }
    return InvalidCell;
  }

  public MapTerrainCell GetCellAt(Point p) => Cells[p.Z, p.X];
  public MapTerrainCell GetCellAt(int x, int z) => Cells[z, x];

  public Vec3 GetWorldPos(Point idx) {
    if (idx.X < 0 || idx.X >= Width || idx.Z < 0 || idx.Z >= Height) return Vec3.Zero;
    return new Vec3(idx.X * CellSize - HalfWidth, Cells[idx.Z, idx.X].CachedHeight, idx.Z * CellSize - HalfWidth);
  }

  public float GetLerpedHeightAt(Vec3 worldPos, bool terrainOnly = false) {
    Vec3 half = new(CellSize * 0.5f, 0f, CellSize * 0.5f);
    Point rawIdx = GetIndex(worldPos - half);
    int ix = Math.Clamp(rawIdx.X, 0, Width - 2);
    int iz = Math.Clamp(rawIdx.Z, 0, Height - 2);
    Point idx = new(ix, iz);

    Vec3 wp = GetWorldPos(idx);
    float tx = Math.Clamp((worldPos.X - wp.X) / CellSize, 0f, 1f);
    float tz = Math.Clamp((worldPos.Z - wp.Z) / CellSize, 0f, 1f);
    MapTerrainCell c00 = Cells[idx.Z, idx.X];
    MapTerrainCell c10 = Cells[idx.Z, idx.X + 1];
    MapTerrainCell c01 = Cells[idx.Z + 1, idx.X];
    MapTerrainCell c11 = Cells[idx.Z + 1, idx.X + 1];
    float h00 = terrainOnly ? c00.TerrainHeight : c00.CachedHeight;
    float h10 = terrainOnly ? c10.TerrainHeight : c10.CachedHeight;
    float h01 = terrainOnly ? c01.TerrainHeight : c01.CachedHeight;
    float h11 = terrainOnly ? c11.TerrainHeight : c11.CachedHeight;
    float a = h00 + (h10 - h00) * tx;
    float b = h01 + (h11 - h01) * tx;
    return a + (b - a) * tz;
  }

  public static TerrainMaskFlags GetPriorityTerrainMaskFlags(MapTerrainCell cell) {
    if (cell == InvalidCell) return TerrainMaskFlags.None;
    if (SplatMapInfo.IsMapBoundary(cell.TerrainMask)) return TerrainMaskFlags.MapBoundary;
    if (SplatMapInfo.IsImpassable(cell.TerrainMask)) return TerrainMaskFlags.Impassable;
    if (SplatMapInfo.IsDestroyedBuilding(cell.TerrainMask)) return TerrainMaskFlags.DestroyedBuilding;
    if (SplatMapInfo.IsDeepWater(cell.TerrainMask)) return TerrainMaskFlags.DeepWater;
    if (SplatMapInfo.IsWater(cell.TerrainMask)) return TerrainMaskFlags.Water;
    if (cell.HasBuilding && cell.BuildingMask != TerrainMaskFlags.UseTerrain) {
      return cell.BuildingMask;
    }
    if (SplatMapInfo.IsRoad(cell.TerrainMask)) return TerrainMaskFlags.Road;
    if (SplatMapInfo.IsCustom(cell.TerrainMask)) return TerrainMaskFlags.Custom;
    if (SplatMapInfo.IsForest(cell.TerrainMask)) return TerrainMaskFlags.Forest;
    if (SplatMapInfo.IsRough(cell.TerrainMask)) return TerrainMaskFlags.Rough;
    return TerrainMaskFlags.None;
  }

  public DesignMaskInfo GetPriorityDesignMask(MapTerrainCell cell) {
    TerrainMaskFlags flags = GetPriorityTerrainMaskFlags(cell);
    if (flags != TerrainMaskFlags.None && DesignMasks.TryGetValue((int)flags, out DesignMaskInfo info)) {
      return info;
    }
    return null;
  }

  public static Dictionary<string, DesignMaskInfo> LoadAllDesignMasks(string designMasksDir) {
    Dictionary<string, DesignMaskInfo> result = new(StringComparer.OrdinalIgnoreCase);
    foreach (string file in Directory.GetFiles(designMasksDir, "*.json")) {
      try {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement root = doc.RootElement;
        string id = Path.GetFileNameWithoutExtension(file);
        if (root.TryGetProperty("Description", out JsonElement desc) && desc.TryGetProperty("Id", out JsonElement idEl)) {
          id = idEl.GetString() ?? id;
        }
        float cost = 1.0f, trackCost = 1.0f, wheelCost = 1.0f;
        if (root.TryGetProperty("moveCostMechLight", out JsonElement costEl) && costEl.TryGetSingle(out float parsed)) {
          cost = parsed;
        }
        if (root.TryGetProperty("moveCostTrackedAssault", out JsonElement tEl) && tEl.TryGetSingle(out float tp)) {
          trackCost = tp;
        }
        if (root.TryGetProperty("moveCostWheeledAssault", out JsonElement wEl) && wEl.TryGetSingle(out float wp)) {
          wheelCost = wp;
        }
        result[id] = new DesignMaskInfo { Id = id, MoveCostMechLight = cost, MoveCostTrackedAssault = trackCost, MoveCostWheeledAssault = wheelCost };
      } catch {
        // Ignore malformed optional masks
      }
    }
    return result;
  }

  public static MapData LoadFromFiles(
    string terrainBinPath,
    Dictionary<string, DesignMaskInfo> allMasks,
    string optionalRaycastBinPath = null
  ) {
    byte[] bytes = File.ReadAllBytes(terrainBinPath);
    HbsStream s = new(bytes);
    MapData map = new() { SourcePath = terrainBinPath };

    map.MapName = s.GetString();
    map.BiomeDesignMaskName = s.GetString();
    map.WaterDesignMaskName = s.GetString();
    map.DeepWaterDesignMaskName = s.GetString();
    map.ForestDesignMaskName = s.GetString();
    map.RoughDesignMaskName = s.GetString();
    map.CustomDesignMaskName = s.GetString();
    map.RoadDesignMaskName = s.GetString();

    int cellSize = s.GetInt();
    int dim0 = s.GetInt(); // Z
    int dim1 = s.GetInt(); // X
    if (cellSize != CellSize) {
      throw new InvalidDataException($"Unexpected cellSize {cellSize} in {terrainBinPath}");
    }

    map.Height = dim1;
    map.Width = dim0;
    map.Cells = new MapTerrainCell[dim1, dim0];
    for (int z = 0; z < dim1; z++) {
      for (int x = 0; x < dim0; x++) {
        float h = s.GetFloat();
        float steep = s.GetFloat();
        TerrainMaskFlags mask = (TerrainMaskFlags)s.GetInt();
        map.Cells[z, x] = new MapTerrainCell {
          TerrainHeight = h,
          TerrainSteepness = steep,
          TerrainMask = mask,
          CachedHeight = h,
          CachedSteepness = steep
        };
      }
    }

    // Bind design masks matching MapMetaData.Load(SerializationStream, DataManager)
    void Bind(string name, TerrainMaskFlags flag) {
      if (!string.IsNullOrEmpty(name) && allMasks.TryGetValue(name, out DesignMaskInfo info)) {
        map.DesignMasks[(int)flag] = info;
      }
    }

    Bind("DesignMaskImpassable", TerrainMaskFlags.Impassable);
    Bind("DesignMaskDestroyedBuilding", TerrainMaskFlags.DestroyedBuilding);
    Bind(map.WaterDesignMaskName, TerrainMaskFlags.Water);
    Bind(map.DeepWaterDesignMaskName, TerrainMaskFlags.DeepWater);
    Bind(map.RoughDesignMaskName, TerrainMaskFlags.Rough);
    Bind(map.RoadDesignMaskName, TerrainMaskFlags.Road);
    Bind(map.ForestDesignMaskName, TerrainMaskFlags.Forest);
    Bind(map.CustomDesignMaskName, TerrainMaskFlags.Custom);
    Bind("DesignMaskMapBoundary", TerrainMaskFlags.MapBoundary);
    Bind("DesignMaskDropshipLandingZone", TerrainMaskFlags.DropshipLandingZone);
    Bind("DesignMaskDropPodLandingZone", TerrainMaskFlags.DropPodLandingZone);
    Bind("DesignMaskDangerousLocation", TerrainMaskFlags.DangerousLocation);

    // Optionally overlay *_LayerData_RaycastInfo.bin (real building hits!)
    if (!string.IsNullOrEmpty(optionalRaycastBinPath) && File.Exists(optionalRaycastBinPath)) {
      map.ApplyRaycastInfo(optionalRaycastBinPath);
    }

    return map;
  }

  public void ApplyRaycastInfo(string raycastBinPath) {
    RaycastSourcePath = raycastBinPath;
    byte[] bytes = File.ReadAllBytes(raycastBinPath);
    HbsStream s = new(bytes);
    int cellSize = s.GetInt();
    int dim0 = s.GetInt();
    int dim1 = s.GetInt();
    if (cellSize != CellSize || dim0 != Width || dim1 != Height) {
      throw new InvalidDataException($"RaycastInfo dimension mismatch in {raycastBinPath}");
    }

    int buildingCells = 0;
    var bridgeWaterFlatCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var populatedCells = new List<MapTerrainCell>();

    for (int z = 0; z < dim1; z++) {
      for (int x = 0; x < dim0; x++) {
        int fog = s.GetInt();
        int regionCount = s.GetInt();
        for (int r = 0; r < regionCount; r++) {
          _ = s.GetString();
        }
        int buildingCount = s.GetInt();
        if (buildingCount > 0) {
          float topHeight = float.MinValue;
          float topSteepness = 0f;
          string topGuid = "";
          for (int b = 0; b < buildingCount; b++) {
            float bh = s.GetFloat();
            float bfloor = s.GetFloat();
            float bsteep = s.GetFloat();
            string bguid = s.GetString();
            // MapEncounterLayerDataCell sorts buildings ascending by height, topmost is last
            topHeight = bh;
            topSteepness = bsteep;
            topGuid = bguid;
          }
          MapTerrainCell cell = Cells[z, x];
          cell.HasBuilding = true;
          cell.BuildingHeight = topHeight;
          cell.BuildingSteepness = topSteepness;
          cell.BuildingGuid = topGuid;
          populatedCells.Add(cell);

          bool overWater = SplatMapInfo.IsDeepWater(cell.TerrainMask) || SplatMapInfo.IsWater(cell.TerrainMask);
          float deltaAboveTerrain = topHeight - cell.TerrainHeight;
          if (overWater && deltaAboveTerrain >= 0.5f && deltaAboveTerrain <= 45f && topSteepness <= 25f && !string.IsNullOrEmpty(topGuid)) {
            bridgeWaterFlatCounts[topGuid] = bridgeWaterFlatCounts.TryGetValue(topGuid, out int cnt) ? cnt + 1 : 1;
          }
          buildingCells++;
        }
      }
    }

    // Pass 2: Classify building cells. Multi-cell bridge prefabs (e.g. Grande River's gorge bridge) span both water
    // and dry-bank approaches up to ~35-45m above the riverbed; mark their flat roadway deck cells walkable Road
    // while keeping steep parapet/wall cells (>25 deg) impassable.
    foreach (MapTerrainCell cell in populatedCells) {
      bool overWater = SplatMapInfo.IsDeepWater(cell.TerrainMask) || SplatMapInfo.IsWater(cell.TerrainMask);
      float deltaAboveTerrain = cell.BuildingHeight - cell.TerrainHeight;
      bool isBridgePrefab = !string.IsNullOrEmpty(cell.BuildingGuid)
        && bridgeWaterFlatCounts.TryGetValue(cell.BuildingGuid, out int waterFlat)
        && waterFlat >= 10;

      if (isBridgePrefab && deltaAboveTerrain >= 0.1f && deltaAboveTerrain <= 45f && cell.BuildingSteepness <= 22f) {
        cell.BuildingMask = TerrainMaskFlags.Road;
        cell.IsBridgeOrWalkableStructure = true;
      } else if (overWater && deltaAboveTerrain >= 0.5f && deltaAboveTerrain <= 15f && cell.BuildingSteepness <= 25f) {
        cell.BuildingMask = TerrainMaskFlags.Road;
        cell.IsBridgeOrWalkableStructure = true;
      } else if (deltaAboveTerrain > 2.5f) {
        cell.BuildingMask = TerrainMaskFlags.Impassable;
      } else {
        cell.BuildingMask = TerrainMaskFlags.UseTerrain;
      }
      cell.UpdateCached();
    }
    BuildingCellCount = buildingCells;
  }
}
