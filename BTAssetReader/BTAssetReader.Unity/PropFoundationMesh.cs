using System;
using System.Collections.Generic;
using UnityEngine;

namespace BTAssetReader.Unity {
  public delegate bool TerrainHeightSampler(float worldX, float worldZ, out float worldY);

  public sealed class PropFoundationMeshOwner : MonoBehaviour {
    public Mesh OwnedMesh;

    private void OnDestroy() {
      if (OwnedMesh != null) {
        UnityEngine.Object.Destroy(OwnedMesh);
        OwnedMesh = null;
      }
    }
  }

  public static class PropFoundationMesh {
    public const string FoundationObjectName = "_MCFoundation";
    public const float OctagonChamfer = 0.24f;

    private const float MaxSegmentLength = 8f;
    private const float TileMetres = 8f;
    private const float SkirtBuryDepth = 2.5f;
    private const float MinPadThickness = 1.5f;
    private const float MaxPadDepth = 40f;
    private const float TopTuckOverlap = 0.08f;
    private const float SkirtThresholdY = -1.0f;

    public static bool IsFoundationTransform(Transform t) {
      while (t != null) {
        if (string.Equals(t.name, FoundationObjectName, StringComparison.Ordinal)) return true;
        t = t.parent;
      }
      return false;
    }

    /// <summary>
    /// Measures the intact prop footprint in <paramref name="ownerGO"/> local space, excluding any generated
    /// <see cref="FoundationObjectName"/> subtree, secondary LODs, colliders, glass, lights and decals.
    /// </summary>
    public static bool TryMeasureLocalFootprint(GameObject ownerGO, bool isCenterPivot, out PropLocalFootprint footprint) {
      footprint = default;
      if (ownerGO == null) return false;

      Transform ownerTransform = ownerGO.transform;
      Matrix4x4 worldToOwner = ownerTransform.worldToLocalMatrix;

      List<MeshFilter> candidates = CollectIntactMeshFilters(ownerGO);
      bool hasPoint = false;
      float minX = float.MaxValue, maxX = float.MinValue;
      float minY = float.MaxValue;
      float minZ = float.MaxValue, maxZ = float.MinValue;

      for (int i = 0; i < candidates.Count; i++) {
        MeshFilter mf = candidates[i];
        if (mf == null || mf.sharedMesh == null) continue;

        Mesh mesh = mf.sharedMesh;
        Matrix4x4 meshToOwner = worldToOwner * mf.transform.localToWorldMatrix;

        if (mesh.isReadable && mesh.vertexCount > 0 && mesh.vertexCount <= 16384) {
          Vector3[] verts = mesh.vertices;
          for (int v = 0; v < verts.Length; v++) {
            Vector3 p = meshToOwner.MultiplyPoint3x4(verts[v]);
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.y < minY) minY = p.y;
            if (p.z < minZ) minZ = p.z;
            if (p.z > maxZ) maxZ = p.z;
            hasPoint = true;
          }
        } else {
          Bounds b = mesh.bounds;
          Vector3 c = b.center;
          Vector3 e = b.extents;
          for (int sx = -1; sx <= 1; sx += 2) {
            for (int sy = -1; sy <= 1; sy += 2) {
              for (int sz = -1; sz <= 1; sz += 2) {
                Vector3 corner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                Vector3 p = meshToOwner.MultiplyPoint3x4(corner);
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
                hasPoint = true;
              }
            }
          }
        }
      }

      // Also include SkinnedMeshRenderers (e.g. dropship hulls that may also have small static sub-meshes)
      SkinnedMeshRenderer[] skinned = ownerGO.GetComponentsInChildren<SkinnedMeshRenderer>(true);
      for (int i = 0; i < skinned.Length; i++) {
        SkinnedMeshRenderer smr = skinned[i];
        if (smr == null || IsFoundationTransform(smr.transform) || IsExcludedMeshTransform(smr.transform, ownerTransform)) continue;
        Bounds b = smr.localBounds;
        if (b.size.sqrMagnitude < 1e-4f && smr.sharedMesh != null) b = smr.sharedMesh.bounds;
        if (b.size.sqrMagnitude < 1e-4f) continue;

        Matrix4x4 smrToOwner = worldToOwner * smr.transform.localToWorldMatrix;
        Vector3 c = b.center;
        Vector3 e = b.extents;
        for (int sx = -1; sx <= 1; sx += 2) {
          for (int sy = -1; sy <= 1; sy += 2) {
            for (int sz = -1; sz <= 1; sz += 2) {
              Vector3 corner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
              Vector3 p = smrToOwner.MultiplyPoint3x4(corner);
              if (p.x < minX) minX = p.x;
              if (p.x > maxX) maxX = p.x;
              if (p.y < minY) minY = p.y;
              if (p.z < minZ) minZ = p.z;
              if (p.z > maxZ) maxZ = p.z;
              hasPoint = true;
            }
          }
        }
      }

      if (!hasPoint) return false;

      // Bearing plane policy:
      // - Center-pivot fitted custom models use their actual mesh bottom.
      // - Original/bottom-pivot vanilla walls & towers with deep underground skirts (minY < -1 m)
      //   keep their authored ground line at y = 0 so snapping and foundations align with soil level.
      float bearingY = isCenterPivot ? minY : (minY < SkirtThresholdY ? 0f : minY);

      footprint = new PropLocalFootprint {
        MinX = minX,
        MaxX = maxX,
        MinZ = minZ,
        MaxZ = maxZ,
        BearingY = bearingY
      };
      return footprint.IsValid;
    }

    private static List<MeshFilter> CollectIntactMeshFilters(GameObject ownerGO) {
      MeshFilter[] all = ownerGO.GetComponentsInChildren<MeshFilter>(true);
      List<MeshFilter> lod0 = new List<MeshFilter>();
      List<MeshFilter> fallback = new List<MeshFilter>();

      for (int i = 0; i < all.Length; i++) {
        MeshFilter mf = all[i];
        if (mf == null || mf.sharedMesh == null) continue;
        if (IsFoundationTransform(mf.transform)) continue;
        if (IsExcludedMeshTransform(mf.transform, ownerGO.transform)) continue;

        string nm = mf.gameObject.name ?? "";
        if (nm.EndsWith("_LOD1", StringComparison.OrdinalIgnoreCase) ||
            nm.EndsWith("_LOD2", StringComparison.OrdinalIgnoreCase) ||
            nm.EndsWith("_COL", StringComparison.OrdinalIgnoreCase)) {
          continue;
        }

        if (nm.EndsWith("_LOD0", StringComparison.OrdinalIgnoreCase)) {
          lod0.Add(mf);
        } else {
          fallback.Add(mf);
        }
      }

      return lod0.Count > 0 ? lod0 : fallback;
    }

    private static bool IsExcludedMeshTransform(Transform t, Transform stopAt) {
      while (t != null && t != stopAt) {
        string nm = t.name ?? "";
        if (nm.IndexOf("_glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("_lights", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("_decals", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("_flimsy", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("destruct_split", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("destruct_shell", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("rubble", StringComparison.OrdinalIgnoreCase) >= 0) {
          return true;
        }
        t = t.parent;
      }
      return false;
    }

    /// <summary>
    /// Computes the world-space vertical translation delta required to align the prop's bearing plane
    /// with the terrain according to <paramref name="mode"/>.
    /// </summary>
    public static bool TryComputeSnapDeltaY(
      Transform ownerTransform,
      PropLocalFootprint fp,
      PropSnapToFloorMode mode,
      TerrainHeightSampler sampler,
      out float deltaY) {
      deltaY = 0f;
      if (ownerTransform == null || !fp.IsValid || sampler == null) return false;

      Matrix4x4 l2w = ownerTransform.localToWorldMatrix;

      if (mode == PropSnapToFloorMode.Centre) {
        Vector3 worldCenter = l2w.MultiplyPoint3x4(fp.CenterOnBearing);
        if (!sampler(worldCenter.x, worldCenter.z, out float h)) return false;
        deltaY = h - worldCenter.y;
        return !float.IsNaN(deltaY) && !float.IsInfinity(deltaY);
      }

      Vector3[] localCorners = new Vector3[4] {
        new Vector3(fp.MinX, fp.BearingY, fp.MinZ),
        new Vector3(fp.MinX, fp.BearingY, fp.MaxZ),
        new Vector3(fp.MaxX, fp.BearingY, fp.MaxZ),
        new Vector3(fp.MaxX, fp.BearingY, fp.MinZ)
      };

      float result = (mode == PropSnapToFloorMode.HighestCorner) ? float.MinValue : float.MaxValue;
      for (int i = 0; i < 4; i++) {
        Vector3 wc = l2w.MultiplyPoint3x4(localCorners[i]);
        if (!sampler(wc.x, wc.z, out float h)) return false;
        float d = h - wc.y;
        if (mode == PropSnapToFloorMode.HighestCorner) {
          if (d > result) result = d;
        } else {
          if (d < result) result = d;
        }
      }

      deltaY = result;
      return !float.IsNaN(deltaY) && !float.IsInfinity(deltaY);
    }

    public static void DestroyFoundation(GameObject ownerGO) {
      if (ownerGO == null) return;
      Transform existing = ownerGO.transform.Find(FoundationObjectName);
      if (existing == null) return;

      PropFoundationMeshOwner meshOwner = existing.GetComponent<PropFoundationMeshOwner>();
      if (meshOwner == null) return; // Do not touch unrelated authored child objects

      MeshFilter mf = existing.GetComponent<MeshFilter>();
      if (mf != null) mf.sharedMesh = null;

      if (meshOwner.OwnedMesh != null) {
        UnityEngine.Object.Destroy(meshOwner.OwnedMesh);
        meshOwner.OwnedMesh = null;
      }

      existing.SetParent(null, false);
      UnityEngine.Object.Destroy(existing.gameObject);
    }

    /// <summary>
    /// Creates, updates or removes the visual-only procedural foundation child (<see cref="FoundationObjectName"/>)
    /// under <paramref name="ownerGO"/>. Returns the foundation's MeshRenderer if active, otherwise null.
    /// </summary>
    public static MeshRenderer BuildOrUpdateFoundation(
      GameObject ownerGO,
      PropLocalFootprint fp,
      PropFoundationSpec spec,
      TerrainHeightSampler sampler,
      Func<string, Material> resolveMaterial,
      Material fallbackMaterial,
      Action<string> logWarning = null) {
      if (ownerGO == null) return null;

      if (spec == null || !spec.IsActive || !fp.IsValid || sampler == null) {
        DestroyFoundation(ownerGO);
        return null;
      }

      Transform ownerTransform = ownerGO.transform;
      Vector3 lossy = ownerTransform.lossyScale;
      if (Mathf.Abs(lossy.x) < 1e-4f || Mathf.Abs(lossy.y) < 1e-4f || Mathf.Abs(lossy.z) < 1e-4f) {
        DestroyFoundation(ownerGO);
        return null;
      }

      Matrix4x4 l2w = ownerTransform.localToWorldMatrix;
      Matrix4x4 w2l = ownerTransform.worldToLocalMatrix;

      // Project the 4 local bearing corners into world space.
      Vector3 w0 = l2w.MultiplyPoint3x4(new Vector3(fp.MinX, fp.BearingY, fp.MinZ));
      Vector3 w1 = l2w.MultiplyPoint3x4(new Vector3(fp.MinX, fp.BearingY, fp.MaxZ));
      Vector3 w2 = l2w.MultiplyPoint3x4(new Vector3(fp.MaxX, fp.BearingY, fp.MaxZ));
      Vector3 w3 = l2w.MultiplyPoint3x4(new Vector3(fp.MaxX, fp.BearingY, fp.MinZ));

      // Bearing plane equation in world space: n . (P - w0) = 0 -> y = f(x, z)
      Vector3 edgeA = w1 - w0;
      Vector3 edgeB = w3 - w0;
      Vector3 planeNormal = Vector3.Cross(edgeA, edgeB);
      if (planeNormal.y < 0f) planeNormal = -planeNormal;
      if (planeNormal.y < 0.15f * planeNormal.magnitude || planeNormal.sqrMagnitude < 1e-6f) {
        // Nearly vertical or degenerate projection; skip cleanly.
        DestroyFoundation(ownerGO);
        return null;
      }

      float PlaneYAt(float wx, float wz) {
        return w0.y - (planeNormal.x * (wx - w0.x) + planeNormal.z * (wz - w0.z)) / planeNormal.y;
      }

      // Build ordered counter-clockwise 2D polygon in XZ (when viewed from +Y, signed area > 0).
      List<Vector2> basePoly = new List<Vector2>(4) {
        new Vector2(w0.x, w0.z),
        new Vector2(w1.x, w1.z),
        new Vector2(w2.x, w2.z),
        new Vector2(w3.x, w3.z)
      };
      EnsureCounterClockwiseXZ(basePoly);

      float margin = PropFoundationSpec.ClampMargin(spec.Margin);
      List<Vector2> topPoly = OffsetConvexPolygonOutward(basePoly, margin);
      if (spec.Shape == PropFoundationShape.Octagon) {
        topPoly = ConvertQuadToCoveringOctagon(topPoly);
      }

      // Subdivide long edges so terrain ridges/hollows along 50 m walls follow the hill cleanly.
      List<Vector2> ringXZ = SubdividePolygon(topPoly, MaxSegmentLength);
      int n = ringXZ.Count;
      if (n < 3) {
        DestroyFoundation(ownerGO);
        return null;
      }

      // Compute outward unit normals for each vertex (average of adjacent outward edge normals)
      // and sample terrain height at every ring vertex.
      Vector3[] topWorld = new Vector3[n];
      Vector3[] botWorld = new Vector3[n];
      float[] perimDist = new float[n + 1];
      float maxDepth = 0f;
      int validSamples = 0;

      Vector2 centroidXZ = Vector2.zero;
      for (int i = 0; i < n; i++) centroidXZ += ringXZ[i];
      centroidXZ /= n;

      // First pass: find top Y and terrain Y at each perimeter vertex
      float[] terrainYAtVert = new float[n];
      bool[] hasTerrainAtVert = new bool[n];
      float minTerrainY = float.MaxValue;
      for (int i = 0; i < n; i++) {
        Vector2 p = ringXZ[i];
        float ty = PlaneYAt(p.x, p.y) + TopTuckOverlap;
        topWorld[i] = new Vector3(p.x, ty, p.y);

        if (sampler(p.x, p.y, out float h)) {
          terrainYAtVert[i] = h;
          hasTerrainAtVert[i] = true;
          validSamples++;
          if (h < minTerrainY) minTerrainY = h;
        }
      }

      if (validSamples == 0) {
        logWarning?.Invoke($"[PropFoundationMesh] No valid terrain samples under '{ownerGO.name}'; skipping foundation.");
        DestroyFoundation(ownerGO);
        return null;
      }

      // Also sample centre so a dip beneath the middle of a prop is accounted for
      if (sampler(centroidXZ.x, centroidXZ.y, out float centerH) && centerH < minTerrainY) {
        minTerrainY = centerH;
      }

      // Fill any missing edge vertex samples with minTerrainY
      for (int i = 0; i < n; i++) {
        if (!hasTerrainAtVert[i]) terrainYAtVert[i] = minTerrainY;
      }

      // Second pass: compute battered bottom vertices (push bottom outward slightly along vertex normal)
      perimDist[0] = 0f;
      for (int i = 0; i < n; i++) {
        Vector2 prev = ringXZ[(i - 1 + n) % n];
        Vector2 curr = ringXZ[i];
        Vector2 next = ringXZ[(i + 1) % n];

        Vector2 ePrev = (curr - prev).normalized;
        Vector2 eNext = (next - curr).normalized;
        // For CCW polygon in XZ (+X right, +Z up), outward normal of edge (dx, dz) is (dz, -dx)
        Vector2 nPrev = new Vector2(ePrev.y, -ePrev.x);
        Vector2 nNext = new Vector2(eNext.y, -eNext.x);
        Vector2 avgNormal = nPrev + nNext;
        if (avgNormal.sqrMagnitude < 1e-4f) {
          avgNormal = (curr - centroidXZ).normalized;
        } else {
          avgNormal.Normalize();
        }

        float topY = topWorld[i].y;
        float desiredBotY = Mathf.Min(terrainYAtVert[i] - SkirtBuryDepth, topY - MinPadThickness);
        desiredBotY = Mathf.Max(desiredBotY, topY - MaxPadDepth);
        float depth = Mathf.Max(MinPadThickness, topY - desiredBotY);
        if (depth > maxDepth) maxDepth = depth;

        float batter = Mathf.Clamp(depth * 0.08f, 0.2f, 2.5f);
        Vector2 botXZ = curr + avgNormal * batter;

        // Re-check terrain at battered outer foot so steep downhill slopes stay buried
        if (sampler(botXZ.x, botXZ.y, out float outerH)) {
          float outerBotY = Mathf.Max(topY - MaxPadDepth, outerH - SkirtBuryDepth);
          if (outerBotY < desiredBotY) desiredBotY = outerBotY;
        }

        botWorld[i] = new Vector3(botXZ.x, desiredBotY, botXZ.y);

        if (i > 0) {
          perimDist[i] = perimDist[i - 1] + Vector2.Distance(ringXZ[i - 1], curr);
        }
      }
      perimDist[n] = perimDist[n - 1] + Vector2.Distance(ringXZ[n - 1], ringXZ[0]);

      // Build Mesh in owner local space:
      // Submesh 0: top deck (triangle fan from centroid)
      // Submesh 1: battered side faces (independent vertices per quad for crisp normals & world-metre UVs)
      List<Vector3> vertices = new List<Vector3>(1 + n + n * 4);
      List<Vector2> uvs = new List<Vector2>(1 + n + n * 4);
      List<int> topTris = new List<int>(n * 3);
      List<int> sideTris = new List<int>(n * 6);

      // Basis vectors on top deck for consistent planar world-metre UVs aligned with prop forward/right
      Vector2 uAxis = (basePoly[1] - basePoly[0]);
      if (uAxis.sqrMagnitude < 1e-4f) uAxis = Vector2.right;
      else uAxis.Normalize();
      Vector2 vAxis = new Vector2(-uAxis.y, uAxis.x);

      Vector3 topCenterWorld = new Vector3(centroidXZ.x, PlaneYAt(centroidXZ.x, centroidXZ.y) + TopTuckOverlap, centroidXZ.y);
      vertices.Add(w2l.MultiplyPoint3x4(topCenterWorld));
      uvs.Add(Vector2.zero);

      for (int i = 0; i < n; i++) {
        vertices.Add(w2l.MultiplyPoint3x4(topWorld[i]));
        Vector2 rel = ringXZ[i] - centroidXZ;
        uvs.Add(new Vector2(Vector2.Dot(rel, uAxis) / TileMetres, Vector2.Dot(rel, vAxis) / TileMetres));
      }

      bool mirrored = l2w.determinant < 0f;

      // Top face winding (+Y up in Unity LHS; flip when mirrored by negative ancestor scale)
      for (int i = 0; i < n; i++) {
        int currIdx = 1 + i;
        int nextIdx = 1 + ((i + 1) % n);
        topTris.Add(0);
        if (mirrored) {
          topTris.Add(currIdx);
          topTris.Add(nextIdx);
        } else {
          topTris.Add(nextIdx);
          topTris.Add(currIdx);
        }
      }

      // Side quads: outward-facing in Unity LHS (flip winding when mirrored by negative ancestor scale)
      for (int i = 0; i < n; i++) {
        int nextI = (i + 1) % n;
        int baseV = vertices.Count;

        Vector3 tlW = topWorld[i];
        Vector3 trW = topWorld[nextI];
        Vector3 brW = botWorld[nextI];
        Vector3 blW = botWorld[i];

        vertices.Add(w2l.MultiplyPoint3x4(tlW));
        vertices.Add(w2l.MultiplyPoint3x4(trW));
        vertices.Add(w2l.MultiplyPoint3x4(brW));
        vertices.Add(w2l.MultiplyPoint3x4(blW));

        float u0 = perimDist[i] / TileMetres;
        float u1 = perimDist[i + 1] / TileMetres;
        float vLeft = Vector3.Distance(tlW, blW) / TileMetres;
        float vRight = Vector3.Distance(trW, brW) / TileMetres;

        uvs.Add(new Vector2(u0, 0f));
        uvs.Add(new Vector2(u1, 0f));
        uvs.Add(new Vector2(u1, -vRight));
        uvs.Add(new Vector2(u0, -vLeft));

        if (mirrored) {
          sideTris.Add(baseV);
          sideTris.Add(baseV + 2);
          sideTris.Add(baseV + 1);

          sideTris.Add(baseV);
          sideTris.Add(baseV + 3);
          sideTris.Add(baseV + 2);
        } else {
          sideTris.Add(baseV);
          sideTris.Add(baseV + 1);
          sideTris.Add(baseV + 2);

          sideTris.Add(baseV);
          sideTris.Add(baseV + 2);
          sideTris.Add(baseV + 3);
        }
      }

      // Ensure or create child GameObject with explicit mesh lifetime owner
      Transform existing = ownerTransform.Find(FoundationObjectName);
      PropFoundationMeshOwner meshOwner = existing != null ? existing.GetComponent<PropFoundationMeshOwner>() : null;
      GameObject foundationGO;
      MeshFilter meshFilter;
      MeshRenderer meshRenderer;

      if (existing != null && meshOwner != null) {
        foundationGO = existing.gameObject;
        meshFilter = foundationGO.GetComponent<MeshFilter>() ?? foundationGO.AddComponent<MeshFilter>();
        meshRenderer = foundationGO.GetComponent<MeshRenderer>() ?? foundationGO.AddComponent<MeshRenderer>();
      } else {
        foundationGO = new GameObject(FoundationObjectName);
        foundationGO.transform.SetParent(ownerTransform, false);
        foundationGO.transform.localPosition = Vector3.zero;
        foundationGO.transform.localRotation = Quaternion.identity;
        foundationGO.transform.localScale = Vector3.one;
        foundationGO.layer = ownerGO.layer;
        meshOwner = foundationGO.AddComponent<PropFoundationMeshOwner>();
        meshFilter = foundationGO.AddComponent<MeshFilter>();
        meshRenderer = foundationGO.AddComponent<MeshRenderer>();
      }

      Mesh mesh = meshOwner.OwnedMesh;
      if (mesh == null) {
        mesh = new Mesh { name = $"MCFoundation_{ownerGO.name}" };
        meshOwner.OwnedMesh = mesh;
      } else {
        mesh.Clear();
      }

      mesh.SetVertices(vertices);
      mesh.SetUVs(0, uvs);
      mesh.subMeshCount = 2;
      mesh.SetTriangles(topTris, 0);
      mesh.SetTriangles(sideTris, 1);
      mesh.RecalculateNormals();
      mesh.RecalculateTangents();
      mesh.RecalculateBounds();
      meshFilter.sharedMesh = mesh;

      // Resolve shared vanilla materials (never mutate shared material tiling!)
      PropFoundationSpec.GetStyleMaterialNames(spec.Style, out string topMatName, out string sideMatName);
      Material topMat = resolveMaterial?.Invoke(topMatName);
      Material sideMat = resolveMaterial?.Invoke(sideMatName);

      if (sideMat == null) sideMat = topMat ?? fallbackMaterial;
      if (topMat == null) topMat = sideMat ?? fallbackMaterial;

      if (topMat == null || sideMat == null) {
        logWarning?.Invoke($"[PropFoundationMesh] Could not resolve foundation materials for style '{spec.Style}' on '{ownerGO.name}'.");
        DestroyFoundation(ownerGO);
        return null;
      }

      meshRenderer.sharedMaterials = new Material[] { topMat, sideMat };
      meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
      meshRenderer.receiveShadows = true;
      foundationGO.SetActive(true);

      return meshRenderer;
    }

    private static void EnsureCounterClockwiseXZ(List<Vector2> poly) {
      float signedArea2 = 0f;
      int n = poly.Count;
      for (int i = 0; i < n; i++) {
        Vector2 a = poly[i];
        Vector2 b = poly[(i + 1) % n];
        signedArea2 += (a.x * b.y - b.x * a.y);
      }
      if (signedArea2 < 0f) poly.Reverse();
    }

    private static List<Vector2> OffsetConvexPolygonOutward(List<Vector2> ccwPoly, float margin) {
      if (margin <= 1e-4f) return new List<Vector2>(ccwPoly);

      int n = ccwPoly.Count;
      List<Vector2> result = new List<Vector2>(n);
      for (int i = 0; i < n; i++) {
        Vector2 pPrev = ccwPoly[(i - 1 + n) % n];
        Vector2 pCurr = ccwPoly[i];
        Vector2 pNext = ccwPoly[(i + 1) % n];

        Vector2 d1 = (pCurr - pPrev).normalized;
        Vector2 d2 = (pNext - pCurr).normalized;
        // Outward normals for CCW polygon
        Vector2 n1 = new Vector2(d1.y, -d1.x);
        Vector2 n2 = new Vector2(d2.y, -d2.x);

        Vector2 o1 = pCurr + n1 * margin;
        Vector2 o2 = pCurr + n2 * margin;

        // Intersect offset lines: o1 + t*d1 = o2 + s*d2
        float cross = d1.x * d2.y - d1.y * d2.x;
        if (Mathf.Abs(cross) < 1e-4f) {
          result.Add((o1 + o2) * 0.5f);
        } else {
          Vector2 diff = o2 - o1;
          float t = (diff.x * d2.y - diff.y * d2.x) / cross;
          result.Add(o1 + d1 * t);
        }
      }
      return result;
    }

    /// <summary>
    /// Converts a CCW quad into a flush chamfered octagon (ideal for domes and round towers;
    /// straight edges stay flush with the expanded quad so Margin == 0 sits cleanly on the footprint).
    /// </summary>
    private static List<Vector2> ConvertQuadToCoveringOctagon(List<Vector2> quad) {
      if (quad.Count != 4) return quad;

      List<Vector2> oct = new List<Vector2>(8);
      for (int i = 0; i < 4; i++) {
        Vector2 a = quad[i];
        Vector2 b = quad[(i + 1) % 4];
        oct.Add(Vector2.Lerp(a, b, OctagonChamfer));
        oct.Add(Vector2.Lerp(a, b, 1f - OctagonChamfer));
      }
      return oct;
    }

    /// <summary>
    /// Computes the world-space XZ convex polygon used by foundation generation (projecting the bearing-plane
    /// quad, offsetting edges outward by <paramref name="margin"/>, and optionally chamfering to an octagon).
    /// </summary>
    public static bool TryBuildExpandedWorldPolygonXZ(
      Transform ownerTransform,
      PropLocalFootprint fp,
      float margin,
      PropFoundationShape shape,
      out List<Vector2> worldPoly) {
      worldPoly = null;
      if (ownerTransform == null || !fp.IsValid) return false;

      Matrix4x4 l2w = ownerTransform.localToWorldMatrix;
      Vector3 c0 = l2w.MultiplyPoint3x4(new Vector3(fp.MinX, fp.BearingY, fp.MinZ));
      Vector3 c1 = l2w.MultiplyPoint3x4(new Vector3(fp.MinX, fp.BearingY, fp.MaxZ));
      Vector3 c2 = l2w.MultiplyPoint3x4(new Vector3(fp.MaxX, fp.BearingY, fp.MaxZ));
      Vector3 c3 = l2w.MultiplyPoint3x4(new Vector3(fp.MaxX, fp.BearingY, fp.MinZ));

      Vector3 planeNormal = Vector3.Cross(c1 - c0, c3 - c0);
      if (planeNormal.sqrMagnitude < 1e-6f) return false;
      if (Mathf.Abs(planeNormal.y) < 0.15f * planeNormal.magnitude) return false;

      List<Vector2> baseQuad = new List<Vector2>(4) {
        new Vector2(c0.x, c0.z),
        new Vector2(c1.x, c1.z),
        new Vector2(c2.x, c2.z),
        new Vector2(c3.x, c3.z)
      };

      EnsureCounterClockwiseXZ(baseQuad);

      float safeMargin = float.IsNaN(margin) || float.IsInfinity(margin) ? 0f : Mathf.Max(0f, margin);
      List<Vector2> expanded = OffsetConvexPolygonOutward(baseQuad, safeMargin);
      if (shape == PropFoundationShape.Octagon) {
        expanded = ConvertQuadToCoveringOctagon(expanded);
      }

      if (expanded == null || expanded.Count < 3) return false;
      worldPoly = expanded;
      return true;
    }

    private static List<Vector2> SubdividePolygon(List<Vector2> poly, float maxLen) {
      List<Vector2> result = new List<Vector2>(poly.Count * 2);
      int n = poly.Count;
      for (int i = 0; i < n; i++) {
        Vector2 a = poly[i];
        Vector2 b = poly[(i + 1) % n];
        float len = Vector2.Distance(a, b);
        int steps = Mathf.Max(1, Mathf.CeilToInt(len / maxLen));
        for (int s = 0; s < steps; s++) {
          result.Add(Vector2.Lerp(a, b, (float)s / steps));
        }
      }
      return result;
    }
  }
}
