using System;
using System.Collections.Generic;
using UnityEngine;

namespace BTAssetReader.Unity {
  /// <summary>
  /// Oriented 2D XZ footprint used to exclude BattleTech RenderTrees instances underneath placed props.
  /// </summary>
  public struct TreeExclusionFootprint : IEquatable<TreeExclusionFootprint> {
    // Matches PropFoundationMesh.OctagonChamfer (0.24f -> edge endpoints at +-0.52 -> |u|/hu + |v|/hv <= 1.52)
    private const float OctagonSumLimit = 2f - 2f * PropFoundationMesh.OctagonChamfer;

    public float CenterX;
    public float CenterZ;
    public float AxisXx;
    public float AxisXz;
    public float AxisZx;
    public float AxisZz;
    public float HalfU;
    public float HalfV;
    public float AabbMinX;
    public float AabbMaxX;
    public float AabbMinZ;
    public float AabbMaxZ;
    public bool IsOctagon;

    private static bool IsFinite(float v) {
      return !float.IsNaN(v) && !float.IsInfinity(v);
    }

    public bool IsValid =>
      IsFinite(CenterX) && IsFinite(CenterZ) &&
      IsFinite(AxisXx) && IsFinite(AxisXz) &&
      IsFinite(AxisZx) && IsFinite(AxisZz) &&
      IsFinite(HalfU) && IsFinite(HalfV) &&
      IsFinite(AabbMinX) && IsFinite(AabbMaxX) &&
      IsFinite(AabbMinZ) && IsFinite(AabbMaxZ) &&
      (AxisXx * AxisXx + AxisXz * AxisXz) > 0.5f &&
      HalfU > 0.05f && HalfV > 0.05f;

    public bool Contains(float worldX, float worldZ) {
      if (worldX < AabbMinX || worldX > AabbMaxX || worldZ < AabbMinZ || worldZ > AabbMaxZ) {
        return false;
      }

      float dx = worldX - CenterX;
      float dz = worldZ - CenterZ;
      float u = dx * AxisXx + dz * AxisXz;
      float v = dx * AxisZx + dz * AxisZz;
      float au = u < 0f ? -u : u;
      float av = v < 0f ? -v : v;

      if (au > HalfU || av > HalfV) {
        return false;
      }

      if (IsOctagon && ((au / HalfU) + (av / HalfV)) > OctagonSumLimit) {
        return false;
      }

      return true;
    }

    public bool AlmostEquals(TreeExclusionFootprint other, float eps = 0.01f) {
      if (IsOctagon != other.IsOctagon) return false;
      if (Mathf.Abs(CenterX - other.CenterX) > eps ||
          Mathf.Abs(CenterZ - other.CenterZ) > eps ||
          Mathf.Abs(HalfU - other.HalfU) > eps ||
          Mathf.Abs(HalfV - other.HalfV) > eps) {
        return false;
      }

      // Scale orientation tolerance by outer extent so small rotations on large props (e.g. dropships) are detected
      float maxHalf = Mathf.Max(Mathf.Max(HalfU, HalfV), Mathf.Max(other.HalfU, other.HalfV));
      float axisDelta = Mathf.Max(Mathf.Abs(AxisXx - other.AxisXx), Mathf.Abs(AxisXz - other.AxisXz));
      return (axisDelta * maxHalf) <= eps;
    }

    public bool Equals(TreeExclusionFootprint other) {
      return AlmostEquals(other, 0.0001f);
    }
  }

  public static class PropTreeExclusion {
    public const bool DefaultClearTrees = true;
    public const float MinAdaptiveMargin = 0.75f;
    public const float MaxAdaptiveMargin = 3.0f;
    public const float AdaptiveMarginRatio = 0.15f;
    public const float FoundationClearanceExtra = 0.75f;

    private static bool IsFinite(float v) {
      return !float.IsNaN(v) && !float.IsInfinity(v);
    }

    private static bool IsFinite(Vector3 v) {
      return IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }

    /// <summary>
    /// Computes an adaptive world-metre margin around a prop footprint so tiny scatter props do not carve
    /// huge holes in forests, while large buildings and dropships keep overhanging canopy clear of walls and wings.
    /// </summary>
    public static float ComputeEffectiveMargin(float worldWidth, float worldDepth, PropFoundationSpec foundation) {
      float minDim = Mathf.Min(worldWidth, worldDepth);
      float margin = Mathf.Clamp(minDim * AdaptiveMarginRatio, MinAdaptiveMargin, MaxAdaptiveMargin);

      if (foundation != null && foundation.IsActive) {
        float foundationClearance = PropFoundationSpec.ClampMargin(foundation.Margin) + FoundationClearanceExtra;
        if (foundationClearance > margin) {
          margin = foundationClearance;
        }
      }

      return margin;
    }

    /// <summary>
    /// Measures a prop's world-space oriented XZ exclusion footprint using <see cref="PropFoundationMesh.TryMeasureLocalFootprint"/>
    /// (falling back to non-trigger colliders when no usable intact meshes are available).
    /// </summary>
    public static bool TryBuildFootprint(
      GameObject ownerGO,
      bool isCenterPivot,
      PropFoundationSpec foundation,
      out TreeExclusionFootprint footprint,
      PropLocalFootprint? presetFootprint = null) {
      footprint = default;
      if (ownerGO == null) return false;

      PropLocalFootprint localFp;
      bool hasLocal = presetFootprint.HasValue
        ? (localFp = presetFootprint.Value).IsValid
        : PropFoundationMesh.TryMeasureLocalFootprint(ownerGO, isCenterPivot, out localFp);

      bool isOctagon = foundation != null && foundation.IsActive && foundation.Shape == PropFoundationShape.Octagon;

      if (hasLocal && TryBuildFromLocalFootprint(ownerGO.transform, localFp, foundation, isOctagon, out footprint)) {
        return true;
      }

      return TryBuildFromColliders(ownerGO, foundation, isOctagon, out footprint);
    }

    private static bool TryBuildFromLocalFootprint(
      Transform ownerTransform,
      PropLocalFootprint localFp,
      PropFoundationSpec foundation,
      bool isOctagon,
      out TreeExclusionFootprint footprint) {
      footprint = default;
      if (ownerTransform == null || !localFp.IsValid) return false;

      Matrix4x4 l2w = ownerTransform.localToWorldMatrix;

      // Pick a stable orthonormal 2D basis in world XZ aligned with the prop's local right (or forward fallback)
      Vector3 rightWorld = l2w.MultiplyVector(Vector3.right);
      float rx = rightWorld.x;
      float rz = rightWorld.z;
      float rLenSq = rx * rx + rz * rz;

      float axisXx, axisXz;
      if (IsFinite(rLenSq) && rLenSq > 1e-6f) {
        float invLen = 1f / Mathf.Sqrt(rLenSq);
        axisXx = rx * invLen;
        axisXz = rz * invLen;
      } else {
        Vector3 fwdWorld = l2w.MultiplyVector(Vector3.forward);
        float fx = fwdWorld.x;
        float fz = fwdWorld.z;
        float fLenSq = fx * fx + fz * fz;
        if (IsFinite(fLenSq) && fLenSq > 1e-6f) {
          float invLen = 1f / Mathf.Sqrt(fLenSq);
          axisXx = fz * invLen;
          axisXz = -fx * invLen;
        } else {
          axisXx = 1f;
          axisXz = 0f;
        }
      }

      float axisZx = -axisXz;
      float axisZz = axisXx;

      Vector3 c0 = l2w.MultiplyPoint3x4(new Vector3(localFp.MinX, localFp.BearingY, localFp.MinZ));
      Vector3 c1 = l2w.MultiplyPoint3x4(new Vector3(localFp.MinX, localFp.BearingY, localFp.MaxZ));
      Vector3 c2 = l2w.MultiplyPoint3x4(new Vector3(localFp.MaxX, localFp.BearingY, localFp.MaxZ));
      Vector3 c3 = l2w.MultiplyPoint3x4(new Vector3(localFp.MaxX, localFp.BearingY, localFp.MinZ));

      if (!IsFinite(c0) || !IsFinite(c1) || !IsFinite(c2) || !IsFinite(c3)) {
        return false;
      }

      // Reject collapsed/degenerate XZ projections (area too small)
      float cross2D = Mathf.Abs((c1.x - c0.x) * (c3.z - c0.z) - (c1.z - c0.z) * (c3.x - c0.x));
      if (!IsFinite(cross2D) || cross2D < 1e-3f) {
        return false;
      }

      float minU = float.MaxValue, maxU = float.MinValue;
      float minV = float.MaxValue, maxV = float.MinValue;

      void AccumulateXZ(float wx, float wz) {
        float u = wx * axisXx + wz * axisXz;
        float v = wx * axisZx + wz * axisZz;
        if (u < minU) minU = u;
        if (u > maxU) maxU = u;
        if (v < minV) minV = v;
        if (v > maxV) maxV = v;
      }

      AccumulateXZ(c0.x, c0.z);
      AccumulateXZ(c1.x, c1.z);
      AccumulateXZ(c2.x, c2.z);
      AccumulateXZ(c3.x, c3.z);

      float width = maxU - minU;
      float depth = maxV - minV;
      if (!IsFinite(width) || !IsFinite(depth) || width <= 0.05f || depth <= 0.05f) return false;

      float margin = ComputeEffectiveMargin(width, depth, foundation);
      float halfU = width * 0.5f + margin;
      float halfV = depth * 0.5f + margin;
      float centerU = (minU + maxU) * 0.5f;
      float centerV = (minV + maxV) * 0.5f;

      // If an active foundation is present, ensure any sheared/mitred foundation polygon corners plus clearance
      // are fully enclosed by the exclusion envelope.
      if (foundation != null && foundation.IsActive &&
          PropFoundationMesh.TryBuildExpandedWorldPolygonXZ(ownerTransform, localFp, foundation.Margin, foundation.Shape, out List<Vector2> foundPoly)) {
        float fMinU = centerU - halfU;
        float fMaxU = centerU + halfU;
        float fMinV = centerV - halfV;
        float fMaxV = centerV + halfV;

        for (int i = 0; i < foundPoly.Count; i++) {
          Vector2 pt = foundPoly[i];
          if (!IsFinite(pt.x) || !IsFinite(pt.y)) continue;
          float u = pt.x * axisXx + pt.y * axisXz;
          float v = pt.x * axisZx + pt.y * axisZz;
          if (u - FoundationClearanceExtra < fMinU) fMinU = u - FoundationClearanceExtra;
          if (u + FoundationClearanceExtra > fMaxU) fMaxU = u + FoundationClearanceExtra;
          if (v - FoundationClearanceExtra < fMinV) fMinV = v - FoundationClearanceExtra;
          if (v + FoundationClearanceExtra > fMaxV) fMaxV = v + FoundationClearanceExtra;
        }

        centerU = (fMinU + fMaxU) * 0.5f;
        centerV = (fMinV + fMaxV) * 0.5f;
        halfU = (fMaxU - fMinU) * 0.5f;
        halfV = (fMaxV - fMinV) * 0.5f;
      }

      float centerX = centerU * axisXx + centerV * axisZx;
      float centerZ = centerU * axisXz + centerV * axisZz;

      float extentX = Mathf.Abs(axisXx) * halfU + Mathf.Abs(axisZx) * halfV;
      float extentZ = Mathf.Abs(axisXz) * halfU + Mathf.Abs(axisZz) * halfV;

      footprint = new TreeExclusionFootprint {
        CenterX = centerX,
        CenterZ = centerZ,
        AxisXx = axisXx,
        AxisXz = axisXz,
        AxisZx = axisZx,
        AxisZz = axisZz,
        HalfU = halfU,
        HalfV = halfV,
        AabbMinX = centerX - extentX,
        AabbMaxX = centerX + extentX,
        AabbMinZ = centerZ - extentZ,
        AabbMaxZ = centerZ + extentZ,
        IsOctagon = isOctagon
      };

      return footprint.IsValid;
    }

    private static bool TryBuildFromColliders(
      GameObject ownerGO,
      PropFoundationSpec foundation,
      bool isOctagon,
      out TreeExclusionFootprint footprint) {
      footprint = default;
      Collider[] colliders = ownerGO.GetComponentsInChildren<Collider>(true);
      if (colliders == null || colliders.Length == 0) return false;

      // Prefer oriented owner-local bounds built from primitive/mesh collider geometry to avoid rotated AABB inflation
      Transform ownerTransform = ownerGO.transform;
      Matrix4x4 worldToOwner = ownerTransform.worldToLocalMatrix;
      bool hasLocalPoint = false;
      float minX = float.MaxValue, maxX = float.MinValue;
      float minY = float.MaxValue;
      float minZ = float.MaxValue, maxZ = float.MinValue;

      void AccumulateLocalBox(Matrix4x4 colToOwner, Vector3 center, Vector3 extents) {
        for (int sx = -1; sx <= 1; sx += 2) {
          for (int sy = -1; sy <= 1; sy += 2) {
            for (int sz = -1; sz <= 1; sz += 2) {
              Vector3 p = colToOwner.MultiplyPoint3x4(new Vector3(center.x + sx * extents.x, center.y + sy * extents.y, center.z + sz * extents.z));
              if (!IsFinite(p)) continue;
              if (p.x < minX) minX = p.x;
              if (p.x > maxX) maxX = p.x;
              if (p.y < minY) minY = p.y;
              if (p.z < minZ) minZ = p.z;
              if (p.z > maxZ) maxZ = p.z;
              hasLocalPoint = true;
            }
          }
        }
      }

      for (int i = 0; i < colliders.Length; i++) {
        Collider col = colliders[i];
        if (col == null || col.isTrigger || PropFoundationMesh.IsFoundationTransform(col.transform)) continue;

        Matrix4x4 colToOwner = worldToOwner * col.transform.localToWorldMatrix;
        if (col is BoxCollider box) {
          AccumulateLocalBox(colToOwner, box.center, box.size * 0.5f);
        } else if (col is MeshCollider mc && mc.sharedMesh != null) {
          Bounds mb = mc.sharedMesh.bounds;
          if (mb.size.sqrMagnitude >= 1e-4f) {
            AccumulateLocalBox(colToOwner, mb.center, mb.extents);
          }
        } else if (col is SphereCollider sc && sc.radius > 0.01f) {
          Vector3 ext = new Vector3(sc.radius, sc.radius, sc.radius);
          AccumulateLocalBox(colToOwner, sc.center, ext);
        } else if (col is CapsuleCollider cc && cc.radius > 0.01f) {
          float halfH = Mathf.Max(cc.radius, cc.height * 0.5f);
          Vector3 ext = cc.direction == 0
            ? new Vector3(halfH, cc.radius, cc.radius)
            : (cc.direction == 2 ? new Vector3(cc.radius, cc.radius, halfH) : new Vector3(cc.radius, halfH, cc.radius));
          AccumulateLocalBox(colToOwner, cc.center, ext);
        }
      }

      if (hasLocalPoint) {
        PropLocalFootprint colliderLocalFp = new PropLocalFootprint {
          MinX = minX,
          MaxX = maxX,
          MinZ = minZ,
          MaxZ = maxZ,
          BearingY = minY
        };
        if (colliderLocalFp.IsValid && TryBuildFromLocalFootprint(ownerTransform, colliderLocalFp, foundation, isOctagon, out footprint)) {
          return true;
        }
      }

      // Final fallback: active world collider AABB
      bool hasBounds = false;
      Bounds combined = default;

      for (int i = 0; i < colliders.Length; i++) {
        Collider col = colliders[i];
        if (col == null || !col.enabled || col.isTrigger || PropFoundationMesh.IsFoundationTransform(col.transform)) continue;
        Bounds b = col.bounds;
        if (b.size.sqrMagnitude < 1e-4f) continue;
        if (!hasBounds) {
          combined = b;
          hasBounds = true;
        } else {
          combined.Encapsulate(b);
        }
      }

      if (!hasBounds) return false;

      float width = combined.size.x;
      float depth = combined.size.z;
      if (!IsFinite(width) || !IsFinite(depth) || width <= 0.05f || depth <= 0.05f) return false;

      float margin = ComputeEffectiveMargin(width, depth, foundation);
      float halfU = width * 0.5f + margin;
      float halfV = depth * 0.5f + margin;
      float centerX = combined.center.x;
      float centerZ = combined.center.z;

      footprint = new TreeExclusionFootprint {
        CenterX = centerX,
        CenterZ = centerZ,
        AxisXx = 1f,
        AxisXz = 0f,
        AxisZx = 0f,
        AxisZz = 1f,
        HalfU = halfU,
        HalfV = halfV,
        AabbMinX = centerX - halfU,
        AabbMaxX = centerX + halfU,
        AabbMinZ = centerZ - halfV,
        AabbMaxZ = centerZ + halfV,
        IsOctagon = isOctagon
      };

      return footprint.IsValid;
    }

    public static bool ContainsAny(IList<TreeExclusionFootprint> footprints, float worldX, float worldZ) {
      if (footprints == null || footprints.Count == 0) return false;

      for (int i = 0; i < footprints.Count; i++) {
        if (footprints[i].Contains(worldX, worldZ)) {
          return true;
        }
      }

      return false;
    }

    public static bool FootprintsMatch(IList<TreeExclusionFootprint> a, IList<TreeExclusionFootprint> b, float eps = 0.01f) {
      int countA = a != null ? a.Count : 0;
      int countB = b != null ? b.Count : 0;
      if (countA != countB) return false;

      for (int i = 0; i < countA; i++) {
        if (!a[i].AlmostEquals(b[i], eps)) return false;
      }

      return true;
    }
  }
}
