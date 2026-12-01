using UnityEngine;
using System.Collections;
using System.Collections.Generic;

using BattleTech.Designed;

using MissionControl;
using MissionControl.Utils;

public static class RectExtensions {
  public enum RectEdge { ANY = -1, MIN_X = 0, MAX_X = 1, MIN_Z = 2, MAX_Z = 3 }

  public static bool TryGetSafeBoundaryRects(this EncounterBoundaryChunkGameLogic chunk, out Rect envelope, out List<Rect> rects) {
    envelope = default(Rect);
    rects = new List<Rect>();
    if (chunk == null || chunk.encounterBoundaryRectList == null || chunk.encounterBoundaryRectList.Count == 0) {
      return false;
    }

    bool hasAny = false;
    float minX = 0f, maxX = 0f, minZ = 0f, maxZ = 0f;
    for (int i = 0; i < chunk.encounterBoundaryRectList.Count; i++) {
      BattleTech.RectHolder holder = chunk.encounterBoundaryRectList[i];
      if (holder == null) continue;
      Rect r = holder.rect;
      rects.Add(r);
      if (!hasAny) {
        minX = r.xMin;
        maxX = r.xMax;
        minZ = r.yMin;
        maxZ = r.yMax;
        hasAny = true;
      } else {
        minX = Mathf.Min(minX, r.xMin);
        maxX = Mathf.Max(maxX, r.xMax);
        // Vanilla EncounterBoundaryChunkGameLogic.GetEncounterBoundaryRectBounds has a bug passing minX instead of minZ here
        minZ = Mathf.Min(minZ, r.yMin);
        maxZ = Mathf.Max(maxZ, r.yMax);
      }
    }

    if (!hasAny) return false;
    envelope = new Rect(minX, minZ, maxX - minX, maxZ - minZ);
    return true;
  }

  public static void GetClampedBoundaryBuffers(this Rect rect, out float minBuffer, out float maxBuffer) {
    float configuredMin = Mathf.Max(0f, Main.Settings.Spawners.SpawnLanceAtBoundary.MinBuffer);
    float configuredMax = Mathf.Max(configuredMin, Main.Settings.Spawners.SpawnLanceAtBoundary.MaxBuffer);
    float minHalfExtent = Mathf.Min(rect.width, rect.height) * 0.5f;
    float maxAxisBuffer = Mathf.Max(0f, minHalfExtent - 24f);
    float scaledCap = Mathf.Min(maxAxisBuffer, minHalfExtent * 0.5f);

    if (configuredMax <= scaledCap) {
      // Preserve exact configured buffers whenever the boundary has room for them
      minBuffer = configuredMin;
      maxBuffer = configuredMax;
      return;
    }

    float scale = (configuredMax > 0.001f) ? (scaledCap / configuredMax) : 0f;
    maxBuffer = scaledCap;
    minBuffer = configuredMin * scale;
  }

  public static RectEdgePosition CalculateRandomXZEdge(this Rect rect, RectEdge edge) {
    float x = 0f;
    float y = 0f;
    float z = 0f;
    float width = rect.width;
    float height = rect.height;
    rect.GetClampedBoundaryBuffers(out float minBuffer, out float maxBuffer);
    float buffer = UnityEngine.Random.Range(minBuffer, maxBuffer);
    float halfBoundaryXWidth = width / 2f;
    float halfBoundaryZWidth = height / 2f;
    float minHalfBoundaryXWidth = (halfBoundaryXWidth * -1f) + buffer;
    float maxHalfBoundaryXWidth = halfBoundaryXWidth - buffer;
    float minHalfBoundaryZWidth = (halfBoundaryZWidth * -1f) + buffer;
    float maxHalfBoundaryZWidth = halfBoundaryZWidth - buffer;
    if (minHalfBoundaryXWidth > maxHalfBoundaryXWidth) {
      minHalfBoundaryXWidth = 0f;
      maxHalfBoundaryXWidth = 0f;
    }
    if (minHalfBoundaryZWidth > maxHalfBoundaryZWidth) {
      minHalfBoundaryZWidth = 0f;
      maxHalfBoundaryZWidth = 0f;
    }

    // Randomly select an edge
    RectEdge recEdge = (edge == RectEdge.ANY) ? (RectEdge)UnityEngine.Random.Range(0, 4) : edge;
    switch (recEdge) {
      case RectEdge.MAX_Z: { // Forward (Max-Z)
        Main.LogDebug("[CalculateRandomXZEdge] Selecting Forward (Max-Z edge)");
        x = UnityEngine.Random.Range(minHalfBoundaryXWidth, maxHalfBoundaryXWidth);
        z = maxHalfBoundaryZWidth;
        break;
      }
      case RectEdge.MAX_X: { // Right (Max-X)
        Main.LogDebug("[CalculateRandomXZEdge] Selecting Right (Max-X edge)");
        x = maxHalfBoundaryXWidth;
        z = UnityEngine.Random.Range(minHalfBoundaryZWidth, maxHalfBoundaryZWidth);
        break;
      }
      case RectEdge.MIN_Z: {  // Back (Min-Z)
        Main.LogDebug("[CalculateRandomXZEdge] Selecting Back (Min-Z edge)");
        x = UnityEngine.Random.Range(minHalfBoundaryXWidth, maxHalfBoundaryXWidth);
        z = minHalfBoundaryZWidth;
        break;
      }
      case RectEdge.MIN_X: { // Left (Min-X)
        Main.LogDebug("[CalculateRandomXZEdge] Selecting Left (Min-X edge)");
        x = minHalfBoundaryXWidth;
        z = UnityEngine.Random.Range(minHalfBoundaryZWidth, maxHalfBoundaryZWidth);
        break;
      }
    }

    // return new Vector3(x, y, z);
    return new RectEdgePosition(new Vector3(x, y, z), recEdge);
  }

  public static RectEdgePosition CalculateRandomXZEdge(this Rect rect, Vector3 offset, RectEdge edge) {
    RectEdgePosition edgePosition = rect.CalculateRandomXZEdge(edge);
    edgePosition.Position = edgePosition.Position + offset;
    return edgePosition;
  }

  public static bool Intersects(this Rect r1, Rect r2, out Rect area) {
    area = new Rect();

    if (r2.Overlaps(r1)) {
      float x1 = Mathf.Min(r1.xMax, r2.xMax);
      float x2 = Mathf.Max(r1.xMin, r2.xMin);
      float y1 = Mathf.Min(r1.yMax, r2.yMax);
      float y2 = Mathf.Max(r1.yMin, r2.yMin);
      area.x = Mathf.Min(x1, x2);
      area.y = Mathf.Min(y1, y2);
      area.width = Mathf.Max(0.0f, x1 - x2);
      area.height = Mathf.Max(0.0f, y1 - y2);

      return true;
    }

    return false;
  }

  // TODO: Due to later knowledge gained, not sure this is required. Using the existing bounds might be fine without any offset. 
  // Even though this works fine, might be a candidate for simplification.
  public static Rect GenerateUsableBoundary(this Rect boundaryRec) {
    float mapBorderSize = 50f;
    float mapSize = 2048f;
    float halfMapWithoutBorder = (mapSize / 2f) - mapBorderSize;
    Rect edgeOfMapRec = new Rect(0, 0, mapSize - (mapBorderSize * 2f), mapSize - (mapBorderSize * 2f));
    Rect testBounadaryRec = new Rect(boundaryRec.x + halfMapWithoutBorder, boundaryRec.y + halfMapWithoutBorder, boundaryRec.width, boundaryRec.height);
    Rect boundaryIntersect;
    testBounadaryRec.Intersects(edgeOfMapRec, out boundaryIntersect);
    boundaryIntersect.x -= halfMapWithoutBorder;
    boundaryIntersect.y -= halfMapWithoutBorder;
    return boundaryIntersect;
  }

  public static Vector3 GetRandomPosition(this Rect rect, float extendDistance = 0f) {
    return new Vector3(Random.Range(rect.xMin - extendDistance, rect.xMax + extendDistance),
                        0,
                        Random.Range(rect.yMin - extendDistance, rect.yMax + extendDistance));
  }

  public static Vector3 GetRandomPositionFromTarget(this Rect rect, Vector3 target, float maxDistance) {
    float xMin = (target.x - maxDistance) < rect.xMin ? rect.xMin : target.x - maxDistance;
    float xMax = (target.x + maxDistance) > rect.xMax ? rect.xMax : target.x + maxDistance;
    float zMin = (target.z - maxDistance) < rect.yMin ? rect.yMin : target.z - maxDistance;
    float zMax = (target.z + maxDistance) > rect.yMax ? rect.yMax : target.z + maxDistance;

    return new Vector3(Random.Range(xMin, xMax),
                        0,
                        Random.Range(zMin, zMax));
  }
}