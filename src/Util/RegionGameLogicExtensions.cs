using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

using BattleTech;
using BattleTech.Rendering;

using Harmony;

using MissionControl.Utils;

using UnityEngine;

public static class RegionGameLogicExtensions {
  private const string REGION_POS_TAG_PREFIX = "mc_region_pos:";

  private static readonly FieldInfo AppliedTerrainMaskField = AccessTools.Field(typeof(RegionGameLogic), "appliedTerrainMask");
  private static readonly FieldInfo MapEncounterLayerDataCellListField = AccessTools.Field(typeof(RegionGameLogic), "mapEncounterLayerDataCellList");
  private static readonly FieldInfo OccupiedRegionIdListField = AccessTools.Field(typeof(AbstractActor), "occupiedRegionIdList");
  private static readonly FieldInfo GroundPositionField = AccessTools.Field(typeof(EncounterObjectGameLogic), "groundPosition");

  public static void Regenerate(this RegionGameLogic regionGameLogic) {
    Regenerate(regionGameLogic, updateCells: true);
  }

  public static void Regenerate(this RegionGameLogic regionGameLogic, bool updateCells) {
    GameObject regionGo = regionGameLogic.gameObject;
    CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
    List<Vector3> meshPoints = new List<Vector3>();

    if (updateCells) {
      // Remove old region location from layer data cells
      List<MapEncounterLayerDataCell> beforeCells = SceneUtils.GetMapEncounterLayerDataCellsWithinCollider(regionGo);
      for (int i = 0; i < beforeCells.Count; i++) {
        MapEncounterLayerDataCell cell = beforeCells[i];
        cell.RemoveRegion(regionGameLogic);
      }
    }

    // Get all region points and fix the y height
    foreach (Transform t in regionGo.transform) {
      if (t.gameObject.name.StartsWith("RegionPoint")) {
        Vector3 position = t.position;
        float height = combatState.MapMetaData.GetLerpedHeightAt(position);
        Vector3 fixedHeightPosition = new Vector3(position.x, height, position.z);
        t.position = fixedHeightPosition;
        meshPoints.Add(t.localPosition);
      }
    }

    // Create new mesh from points, adjust height to terrain, then assign once to collider and mesh filter
    MeshCollider collider = regionGo.GetComponent<MeshCollider>();
    MeshFilter mf = regionGo.GetComponent<MeshFilter>();
    Mesh mesh = meshPoints.Count == 6
      ? MeshTools.CreateHexigon(regionGameLogic.radius, meshPoints)
      : MeshTools.CreateHexigon(regionGameLogic.radius);

    // Reajust the height to factor in -30f fudge rotation. This works but I need to see if I can remove this and fix it properly
    Vector3[] vertices = mesh.vertices;

    for (int i = 0; i < vertices.Length; i++) {
      Vector3 worldVertexPos = regionGo.transform.TransformPoint(vertices[i]);       // Convert local vertex position to world position
      float height = combatState.MapMetaData.GetLerpedHeightAt(worldVertexPos);
      worldVertexPos.y = height;
      vertices[i] = regionGo.transform.InverseTransformPoint(worldVertexPos); // Convert the adjusted world position back to local position
    }

    // Apply the changes to the mesh before cooking the MeshCollider
    mesh.vertices = vertices;
    mesh.RecalculateBounds();
    if (collider != null) collider.sharedMesh = mesh;
    if (mf != null) mf.sharedMesh = mesh;

    if (updateCells) {
      List<MapEncounterLayerDataCell> afterCells = SceneUtils.GetMapEncounterLayerDataCellsWithinCollider(regionGo);
      for (int i = 0; i < afterCells.Count; i++) {
        MapEncounterLayerDataCell cell = afterCells[i];
        cell.AddRegion(regionGameLogic);
      }
    }
  }

  public static void RepositionTo(this RegionGameLogic region, Vector3 targetWorldPos, bool updateActors = true, bool persistTag = true) {
    if (region == null) return;

    CombatGameState combat = UnityGameInstance.BattleTechGame?.Combat;
    if (combat == null || combat.MapMetaData == null) return;

    EncounterLayerData encounterLayerData = region.GetComponentInParent<EncounterLayerData>()
      ?? MissionControl.MissionControl.Instance?.EncounterLayerData;

    bool wasDangerous = AppliedTerrainMaskField != null && (bool)AppliedTerrainMaskField.GetValue(region);
    List<MapEncounterLayerDataCell> trackedCells = MapEncounterLayerDataCellListField?.GetValue(region) as List<MapEncounterLayerDataCell>;

    // 1. Clear old dangerous flags and old cell registrations BEFORE moving the transform
    if (wasDangerous) {
      region.MarkAssociatedCellsAsDangerous(false);
    }

    if (trackedCells != null) {
      for (int i = 0; i < trackedCells.Count; i++) {
        trackedCells[i]?.RemoveRegion(region);
      }
      trackedCells.Clear();
    }

    List<MapEncounterLayerDataCell> oldColliderCells = GetCellsInRegionBounds(region, encounterLayerData);
    for (int i = 0; i < oldColliderCells.Count; i++) {
      oldColliderCells[i]?.RemoveRegion(region);
    }

    // Preserve DangerousLocation on cells still covered by another active dangerous region
    if (wasDangerous && combat.RegionsList != null) {
      for (int i = 0; i < combat.RegionsList.Count; i++) {
        RegionGameLogic other = combat.RegionsList[i];
        if (other == null || other == region) continue;
        if (AppliedTerrainMaskField != null && (bool)AppliedTerrainMaskField.GetValue(other)) {
          other.MarkAssociatedCellsAsDangerous(true);
        }
      }
    }

    region.InitRegionForRayCasting();

    // 2. Clamp to valid map bounds, move the region transform to the snapped target world position, and rebuild hex mesh/collider
    Vector3 clampedTarget = ClampToMapBounds(combat.MapMetaData, targetWorldPos);
    float snappedY = combat.MapMetaData.GetLerpedHeightAt(clampedTarget);
    Vector3 snappedPos = new Vector3(clampedTarget.x, snappedY, clampedTarget.z);
    region.transform.position = snappedPos;
    GroundPositionField?.SetValue(region, null);

    region.Regenerate(updateCells: false);
    Physics.SyncTransforms();

    // 3. Map the new hex footprint into EncounterLayerData cells and region building tracking
    List<MapEncounterLayerDataCell> newCells = GetCellsInRegionHex(region, combat, encounterLayerData);
    for (int i = 0; i < newCells.Count; i++) {
      MapEncounterLayerDataCell cell = newCells[i];
      if (cell == null) continue;

      cell.AddRegion(region);
      region.AddMapEncounterLayerDataCell(cell);

      if (cell.buildingList != null) {
        for (int b = 0; b < cell.buildingList.Count; b++) {
          BuildingRaycastHit hit = cell.buildingList[b];
          if (hit != null && hit.enabled && !string.IsNullOrEmpty(hit.buildingGuid)) {
            region.AddBuildingGuidToRegion(hit.buildingGuid);
          }
        }
      }
    }

    // 4. Re-apply dangerous terrain mask on the new cells if it was active
    if (wasDangerous) {
      region.MarkAssociatedCellsAsDangerous(true);
    }

    // 5. Sync actors' occupiedRegionIdList for this region only (no unrelated region events)
    if (updateActors) {
      SyncActorOccupancyForRegion(combat, region, newCells);
    }

    // 6. Persist runtime position in encounterTags for campaign & skirmish combat save/reload
    if (persistTag) {
      SaveRepositionedTag(region, snappedPos);
    }

    // 7. Refresh renderer and notify listeners (including HUD flags)
    if (RegionRenderer.hasInstance && (region.IsStatusActive || region.IsShowingPreviewOfRegion)) {
      RegionRenderer.Instance.Remove(region);
      RegionRenderer.Instance.Add(region);
    }

    if (combat.MessageCenter != null) {
      combat.MessageCenter.PublishMessage(new RegionUpdated(region.encounterObjectGuid));
    }
  }

  public static bool TryGetSavedReposition(this RegionGameLogic region, out Vector3 savedPos) {
    savedPos = Vector3.zero;
    if (region == null || region.encounterTags == null) return false;

    foreach (string tag in region.encounterTags) {
      if (tag == null || !tag.StartsWith(REGION_POS_TAG_PREFIX, StringComparison.Ordinal)) continue;

      string payload = tag.Substring(REGION_POS_TAG_PREFIX.Length);
      string[] parts = payload.Split(',');
      if (parts.Length != 3) continue;

      if (float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
          float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
          float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) {
        savedPos = new Vector3(x, y, z);
        return true;
      }
    }

    return false;
  }

  private static void SaveRepositionedTag(RegionGameLogic region, Vector3 pos) {
    if (region?.encounterTags == null) return;

    List<string> staleTags = null;
    foreach (string tag in region.encounterTags) {
      if (tag != null && tag.StartsWith(REGION_POS_TAG_PREFIX, StringComparison.Ordinal)) {
        if (staleTags == null) staleTags = new List<string>();
        staleTags.Add(tag);
      }
    }

    if (staleTags != null) {
      for (int i = 0; i < staleTags.Count; i++) {
        region.encounterTags.Remove(staleTags[i]);
      }
    }

    string encoded = string.Format(
      CultureInfo.InvariantCulture,
      "{0}{1:R},{2:R},{3:R}",
      REGION_POS_TAG_PREFIX,
      pos.x,
      pos.y,
      pos.z
    );
    region.encounterTags.Add(encoded);
  }

  private static void SyncActorOccupancyForRegion(CombatGameState combat, RegionGameLogic region, List<MapEncounterLayerDataCell> regionCells) {
    if (combat?.AllActors == null || OccupiedRegionIdListField == null) return;

    HashSet<MapEncounterLayerDataCell> cellSet = new HashSet<MapEncounterLayerDataCell>(regionCells);
    string regionGuid = region.encounterObjectGuid;

    for (int i = 0; i < combat.AllActors.Count; i++) {
      AbstractActor actor = combat.AllActors[i];
      if (actor == null) continue;

      List<string> occupiedRegionIds = OccupiedRegionIdListField.GetValue(actor) as List<string>;
      if (occupiedRegionIds == null) continue;

      bool isInside = false;
      if (!actor.IsDead) {
        if (actor.occupiedEncounterLayerCells != null && actor.occupiedEncounterLayerCells.Count > 0) {
          for (int c = 0; c < actor.occupiedEncounterLayerCells.Count; c++) {
            if (cellSet.Contains(actor.occupiedEncounterLayerCells[c])) {
              isInside = true;
              break;
            }
          }
        } else if (combat.MapMetaData != null) {
          MapTerrainDataCell terrainCell = combat.MapMetaData.GetCellAt(actor.CurrentPosition);
          if (terrainCell?.MapEncounterLayerDataCell != null && cellSet.Contains(terrainCell.MapEncounterLayerDataCell)) {
            isInside = true;
          }
        }
      }

      if (isInside) {
        if (!occupiedRegionIds.Contains(regionGuid)) {
          occupiedRegionIds.Add(regionGuid);
        }
      } else {
        occupiedRegionIds.Remove(regionGuid);
      }
    }
  }

  private static List<MapEncounterLayerDataCell> GetCellsInRegionBounds(RegionGameLogic region, EncounterLayerData encounterLayerData) {
    List<MapEncounterLayerDataCell> cells = new List<MapEncounterLayerDataCell>();
    if (region == null || encounterLayerData == null || encounterLayerData.mapEncounterLayerDataCells == null) return cells;

    MeshCollider collider = region.GetComponent<MeshCollider>();
    if (collider == null) return cells;

    Bounds bounds = collider.bounds;
    int gridZ = encounterLayerData.mapEncounterLayerDataCells.GetLength(0);
    int gridX = encounterLayerData.mapEncounterLayerDataCells.GetLength(1);
    if (gridZ == 0 || gridX == 0) return cells;

    int minX = encounterLayerData.GetXIndex(bounds.min.x);
    int maxX = encounterLayerData.GetXIndex(bounds.max.x);
    int minZ = encounterLayerData.GetZIndex(bounds.min.z);
    int maxZ = encounterLayerData.GetZIndex(bounds.max.z);

    if (minX > maxX) { int tmp = minX; minX = maxX; maxX = tmp; }
    if (minZ > maxZ) { int tmp = minZ; minZ = maxZ; maxZ = tmp; }

    if (maxX < 0 || minX >= gridX || maxZ < 0 || minZ >= gridZ) return cells;

    minX = Mathf.Clamp(minX, 0, gridX - 1);
    maxX = Mathf.Clamp(maxX, 0, gridX - 1);
    minZ = Mathf.Clamp(minZ, 0, gridZ - 1);
    maxZ = Mathf.Clamp(maxZ, 0, gridZ - 1);

    for (int z = minZ; z <= maxZ; z++) {
      for (int x = minX; x <= maxX; x++) {
        MapEncounterLayerDataCell cell = encounterLayerData.GetSafeCellAt(x, z);
        if (cell != null) cells.Add(cell);
      }
    }

    return cells;
  }

  private static List<MapEncounterLayerDataCell> GetCellsInRegionHex(RegionGameLogic region, CombatGameState combat, EncounterLayerData encounterLayerData) {
    List<MapEncounterLayerDataCell> cells = new List<MapEncounterLayerDataCell>();
    if (region == null || combat?.MapMetaData == null || encounterLayerData == null || encounterLayerData.mapEncounterLayerDataCells == null) {
      return cells;
    }

    int gridZ = encounterLayerData.mapEncounterLayerDataCells.GetLength(0);
    int gridX = encounterLayerData.mapEncounterLayerDataCells.GetLength(1);
    if (gridZ == 0 || gridX == 0) return cells;

    Vector3 center = region.Position;
    float radius = Mathf.Max(region.radius, 1f);

    RegionPointGameLogic[] regionPoints = region.regionPointList;
    Vector2[] polygon = null;
    float minWorldX = center.x - radius;
    float maxWorldX = center.x + radius;
    float minWorldZ = center.z - radius;
    float maxWorldZ = center.z + radius;
    if (regionPoints != null && regionPoints.Length >= 3) {
      polygon = new Vector2[regionPoints.Length];
      minWorldX = float.MaxValue;
      maxWorldX = float.MinValue;
      minWorldZ = float.MaxValue;
      maxWorldZ = float.MinValue;
      for (int i = 0; i < regionPoints.Length; i++) {
        Vector3 pt = regionPoints[i].Position;
        polygon[i] = new Vector2(pt.x, pt.z);
        if (pt.x < minWorldX) minWorldX = pt.x;
        if (pt.x > maxWorldX) maxWorldX = pt.x;
        if (pt.z < minWorldZ) minWorldZ = pt.z;
        if (pt.z > maxWorldZ) maxWorldZ = pt.z;
      }
    }

    int minX = encounterLayerData.GetXIndex(minWorldX);
    int maxX = encounterLayerData.GetXIndex(maxWorldX);
    int minZ = encounterLayerData.GetZIndex(minWorldZ);
    int maxZ = encounterLayerData.GetZIndex(maxWorldZ);

    if (minX > maxX) { int tmp = minX; minX = maxX; maxX = tmp; }
    if (minZ > maxZ) { int tmp = minZ; minZ = maxZ; maxZ = tmp; }

    if (maxX < 0 || minX >= gridX || maxZ < 0 || minZ >= gridZ) return cells;

    minX = Mathf.Clamp(minX, 0, gridX - 1);
    maxX = Mathf.Clamp(maxX, 0, gridX - 1);
    minZ = Mathf.Clamp(minZ, 0, gridZ - 1);
    maxZ = Mathf.Clamp(maxZ, 0, gridZ - 1);

    float radiusSq = radius * radius;

    for (int z = minZ; z <= maxZ; z++) {
      for (int x = minX; x <= maxX; x++) {
        Vector3 cellWorld = combat.MapMetaData.getWorldPos(new Point(x, z));
        bool inside = polygon != null
          ? IsPointInPolygonXZ(cellWorld.x, cellWorld.z, polygon)
          : ((cellWorld.x - center.x) * (cellWorld.x - center.x) + (cellWorld.z - center.z) * (cellWorld.z - center.z)) <= radiusSq;

        if (!inside) continue;

        MapEncounterLayerDataCell cell = GetOrCreateEncounterCell(encounterLayerData, combat.MapMetaData, x, z);
        if (cell != null) {
          cells.Add(cell);
        }
      }
    }

    // Guarantee at least the centre cell is included even for tiny radii
    if (cells.Count == 0) {
      int cx = Mathf.Clamp(encounterLayerData.GetXIndex(center.x), 0, gridX - 1);
      int cz = Mathf.Clamp(encounterLayerData.GetZIndex(center.z), 0, gridZ - 1);
      MapEncounterLayerDataCell centerCell = GetOrCreateEncounterCell(encounterLayerData, combat.MapMetaData, cx, cz);
      if (centerCell != null) cells.Add(centerCell);
    }

    return cells;
  }

  private static MapEncounterLayerDataCell GetOrCreateEncounterCell(EncounterLayerData encounterLayerData, MapMetaData mapMetaData, int x, int z) {
    if (!encounterLayerData.IsWithinBounds(x, z)) return null;

    MapEncounterLayerDataCell cell = encounterLayerData.GetSafeCellAt(x, z);
    if (cell == null) {
      cell = new MapEncounterLayerDataCell();
      encounterLayerData.mapEncounterLayerDataCells[z, x] = cell;
    }

    if (cell.relatedTerrainCell == null) {
      cell.relatedTerrainCell = mapMetaData.SafeGetCellAt(x, z);
    }

    if (cell.relatedTerrainCell != null && cell.relatedTerrainCell.MapEncounterLayerDataCell == null) {
      cell.relatedTerrainCell.MapEncounterLayerDataCell = cell;
    }

    return cell;
  }

  private static Vector3 ClampToMapBounds(MapMetaData mapMetaData, Vector3 worldPos) {
    if (mapMetaData == null) return worldPos;

    int maxXIndex = mapMetaData.GetXLimit() - 2;
    int maxZIndex = mapMetaData.GetZLimit() - 2;
    if (maxXIndex <= 1 || maxZIndex <= 1) return worldPos;

    Vector3 minWorld = mapMetaData.getWorldPos(new Point(1, 1));
    Vector3 maxWorld = mapMetaData.getWorldPos(new Point(maxXIndex, maxZIndex));

    float minX = Mathf.Min(minWorld.x, maxWorld.x);
    float maxX = Mathf.Max(minWorld.x, maxWorld.x);
    float minZ = Mathf.Min(minWorld.z, maxWorld.z);
    float maxZ = Mathf.Max(minWorld.z, maxWorld.z);

    return new Vector3(
      Mathf.Clamp(worldPos.x, minX, maxX),
      worldPos.y,
      Mathf.Clamp(worldPos.z, minZ, maxZ)
    );
  }

  private static bool IsPointInPolygonXZ(float px, float pz, Vector2[] polygon) {
    bool inside = false;
    int count = polygon.Length;
    for (int i = 0, j = count - 1; i < count; j = i++) {
      float xi = polygon[i].x;
      float zi = polygon[i].y;
      float xj = polygon[j].x;
      float zj = polygon[j].y;

      bool intersects = ((zi > pz) != (zj > pz))
        && (px < ((xj - xi) * (pz - zi) / (zj - zi)) + xi);
      if (intersects) {
        inside = !inside;
      }
    }
    return inside;
  }
}
