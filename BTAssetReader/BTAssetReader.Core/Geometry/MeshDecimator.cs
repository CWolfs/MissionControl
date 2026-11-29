using System;
using System.Collections.Generic;
using BTAssetReader.Core.Models;

namespace BTAssetReader.Core.Geometry {
  /// <summary>
  /// Pure-C# Garland-Heckbert Quadric Error Metric (QEM) edge-collapse mesh decimator.
  /// Preserves submesh/material boundaries, UV seams, and open silhouettes so generated
  /// LOD1 / LOD2 meshes drop cleanly into MissionControl, Designer, and Designer-Prop-Studio.
  /// </summary>
  public static class MeshDecimator {
    private readonly struct EdgeKey : IEquatable<EdgeKey> {
      public readonly int A;
      public readonly int B;

      public EdgeKey(int u, int v) {
        if (u < v) { A = u; B = v; }
        else { A = v; B = u; }
      }

      public bool Equals(EdgeKey other) => A == other.A && B == other.B;
      public override bool Equals(object obj) => obj is EdgeKey other && Equals(other);

      // Avoid .NET Int64.GetHashCode() (lo ^ hi), which suffers catastrophic collisions on adjacent vertex indices (u ^ (u+1) == 1).
      public override int GetHashCode() {
        unchecked {
          uint h = (uint)A * 0x9E3779B1u ^ (uint)B * 0x85EBCA77u;
          h ^= h >> 16;
          h *= 0x7FEB352Du;
          h ^= h >> 15;
          return (int)h;
        }
      }
    }

    private readonly struct PosKey : IEquatable<PosKey> {
      public readonly int X;
      public readonly int Y;
      public readonly int Z;

      public PosKey(int x, int y, int z) { X = x; Y = y; Z = z; }

      public bool Equals(PosKey other) => X == other.X && Y == other.Y && Z == other.Z;
      public override bool Equals(object obj) => obj is PosKey other && Equals(other);

      public override int GetHashCode() {
        unchecked {
          uint h = (uint)X * 0x9E3779B1u ^ (uint)Y * 0x85EBCA77u ^ (uint)Z * 0xC2B2AE3Du;
          h ^= h >> 16;
          h *= 0x7FEB352Du;
          h ^= h >> 15;
          return (int)h;
        }
      }
    }

    private struct SymMatrix {
      public double M00, M01, M02, M03;
      public double M11, M12, M13;
      public double M22, M23;
      public double M33;

      public static SymMatrix FromPlane(double a, double b, double c, double d, double weight = 1.0) => new SymMatrix {
        M00 = a * a * weight, M01 = a * b * weight, M02 = a * c * weight, M03 = a * d * weight,
        M11 = b * b * weight, M12 = b * c * weight, M13 = b * d * weight,
        M22 = c * c * weight, M23 = c * d * weight,
        M33 = d * d * weight
      };

      public void Add(in SymMatrix o) {
        M00 += o.M00; M01 += o.M01; M02 += o.M02; M03 += o.M03;
        M11 += o.M11; M12 += o.M12; M13 += o.M13;
        M22 += o.M22; M23 += o.M23;
        M33 += o.M33;
      }

      public static SymMatrix Sum(in SymMatrix a, in SymMatrix b) => new SymMatrix {
        M00 = a.M00 + b.M00, M01 = a.M01 + b.M01, M02 = a.M02 + b.M02, M03 = a.M03 + b.M03,
        M11 = a.M11 + b.M11, M12 = a.M12 + b.M12, M13 = a.M13 + b.M13,
        M22 = a.M22 + b.M22, M23 = a.M23 + b.M23,
        M33 = a.M33 + b.M33
      };

      public double Evaluate(double x, double y, double z) {
        double v = M00 * x * x + 2.0 * M01 * x * y + 2.0 * M02 * x * z + 2.0 * M03 * x
                 + M11 * y * y + 2.0 * M12 * y * z + 2.0 * M13 * y
                 + M22 * z * z + 2.0 * M23 * z
                 + M33;
        return v < 0.0 ? 0.0 : v;
      }

      public bool TrySolveOptimal(out double x, out double y, out double z) {
        double det = M00 * (M11 * M22 - M12 * M12)
                   - M01 * (M01 * M22 - M12 * M02)
                   + M02 * (M01 * M12 - M11 * M02);
        if (Math.Abs(det) < 1e-10) {
          x = y = z = 0.0;
          return false;
        }
        double invDet = 1.0 / det;
        // Cramer's rule for M_3x3 * p = -b
        double b0 = -M03, b1 = -M13, b2 = -M23;
        double dx = b0 * (M11 * M22 - M12 * M12) - M01 * (b1 * M22 - M12 * b2) + M02 * (b1 * M12 - M11 * b2);
        double dy = M00 * (b1 * M22 - M12 * b2) - b0 * (M01 * M22 - M12 * M02) + M02 * (M01 * b2 - b1 * M02);
        double dz = M00 * (M11 * b2 - b1 * M12) - M01 * (M01 * b2 - b1 * M02) + b0 * (M01 * M12 - M11 * M02);
        x = dx * invDet;
        y = dy * invDet;
        z = dz * invDet;
        return !double.IsNaN(x) && !double.IsNaN(y) && !double.IsNaN(z)
            && !double.IsInfinity(x) && !double.IsInfinity(y) && !double.IsInfinity(z);
      }
    }

    private struct CollapseCandidate {
      public double Cost;
      public int U;
      public int V;
      public int VerU;
      public int VerV;
      public Float3 TargetPos;
      public float InterpT; // 0 = U, 1 = V
    }

    private struct Tri {
      public int A, B, C;
      public int Submesh;
      public bool Deleted;
      public Float3 Normal;
    }

    private sealed class MinHeap {
      private CollapseCandidate[] _items;
      public int Count { get; private set; }

      public MinHeap(int initialCapacity = 256) {
        _items = new CollapseCandidate[Math.Max(256, initialCapacity)];
      }

      public void Push(in CollapseCandidate item) {
        if (Count == _items.Length) {
          Array.Resize(ref _items, _items.Length * 2);
        }
        int i = Count++;
        while (i > 0) {
          int parent = (i - 1) >> 1;
          if (_items[parent].Cost <= item.Cost) break;
          _items[i] = _items[parent];
          i = parent;
        }
        _items[i] = item;
      }

      public CollapseCandidate Pop() {
        CollapseCandidate root = _items[0];
        Count--;
        if (Count > 0) {
          CollapseCandidate last = _items[Count];
          int i = 0;
          int half = Count >> 1;
          while (i < half) {
            int child = (i << 1) + 1;
            int right = child + 1;
            if (right < Count && _items[right].Cost < _items[child].Cost) child = right;
            if (last.Cost <= _items[child].Cost) break;
            _items[i] = _items[child];
            i = child;
          }
          _items[i] = last;
        }
        return root;
      }
    }

    /// <summary>
    /// Decimates <paramref name="source"/> to approximately <paramref name="targetRatio"/> of its
    /// triangle count (clamped to [0.02, 0.98]), preserving submesh indices, UV boundaries, and silhouettes.
    /// </summary>
    public static RawMeshData Decimate(RawMeshData source, float targetRatio, string outputName = null, int minTriangles = 12) {
      var res = DecimateMulti(source, new[] { targetRatio }, outputName != null ? new[] { outputName } : null, minTriangles);
      return res != null && res.Length > 0 ? res[0] : null;
    }

    /// <summary>
    /// Decimates <paramref name="source"/> in a single progressive pass, capturing snapshots at each
    /// target ratio in <paramref name="targetRatios"/> (e.g. 0.40f for LOD1 and 0.15f for LOD2).
    /// Returns meshes in the same order as <paramref name="targetRatios"/>.
    /// </summary>
    public static RawMeshData[] DecimateMulti(
      RawMeshData source,
      float[] targetRatios,
      string[] outputNames = null,
      int minTriangles = 12) {
      if (targetRatios == null || targetRatios.Length == 0) return Array.Empty<RawMeshData>();

      int stageCount = targetRatios.Length;
      var outputs = new RawMeshData[stageCount];

      if (source == null || source.Vertices == null || source.Vertices.Length == 0 || source.SubMeshIndices == null) {
        return outputs;
      }

      string NameFor(int idx) =>
        (outputNames != null && idx < outputNames.Length && !string.IsNullOrEmpty(outputNames[idx]))
          ? outputNames[idx]
          : $"{source.Name}_LOD";

      int totalInputTris = 0;
      for (int s = 0; s < source.SubMeshIndices.Length; s++) {
        if (source.SubMeshIndices[s] != null) totalInputTris += source.SubMeshIndices[s].Length / 3;
      }
      if (totalInputTris <= minTriangles) {
        for (int k = 0; k < stageCount; k++) {
          outputs[k] = CloneShallowMesh(source, outputNames != null && k < outputNames.Length && !string.IsNullOrEmpty(outputNames[k]) ? outputNames[k] : source.Name);
        }
        return outputs;
      }

      // Sort target stages by descending target triangle count so we collapse progressively in one pass
      var stageTargets = new int[stageCount];
      var order = new int[stageCount];
      for (int k = 0; k < stageCount; k++) {
        float r = targetRatios[k] < 0.02f ? 0.02f : (targetRatios[k] > 0.98f ? 0.98f : targetRatios[k]);
        stageTargets[k] = Math.Max(minTriangles, (int)Math.Round(totalInputTris * r));
        order[k] = k;
      }
      Array.Sort(order, (a, b) => stageTargets[b].CompareTo(stageTargets[a]));

      int vCount = source.Vertices.Length;
      bool hasNormals = source.Normals != null && source.Normals.Length == vCount;
      bool hasUvs = source.Uv0 != null && source.Uv0.Length == vCount;

      // Normalise vertex positions into a canonical unit-cube [-0.5, 0.5]^3 so QEM costs,
      // border wall weights, seam quantisation, and optimal-position bounds are 100% scale-invariant
      // (fixes tiny centimetre-scale models such as 0.04m exports as well as huge 200m buildings).
      double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
      double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
      for (int i = 0; i < vCount; i++) {
        Float3 sv = source.Vertices[i];
        if (sv.X < minX) minX = sv.X; if (sv.X > maxX) maxX = sv.X;
        if (sv.Y < minY) minY = sv.Y; if (sv.Y > maxY) maxY = sv.Y;
        if (sv.Z < minZ) minZ = sv.Z; if (sv.Z > maxZ) maxZ = sv.Z;
      }
      double centerX = (minX + maxX) * 0.5;
      double centerY = (minY + maxY) * 0.5;
      double centerZ = (minZ + maxZ) * 0.5;
      double normScale = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
      if (normScale <= 1e-12) normScale = 1.0;
      double invScale = 1.0 / normScale;

      var pos = new Float3[vCount];
      for (int i = 0; i < vCount; i++) {
        Float3 sv = source.Vertices[i];
        pos[i] = new Float3(
          (float)((sv.X - centerX) * invScale),
          (float)((sv.Y - centerY) * invScale),
          (float)((sv.Z - centerZ) * invScale));
      }
      var norm = hasNormals ? (Float3[])source.Normals.Clone() : null;
      var uv = hasUvs ? (Float2[])source.Uv0.Clone() : null;

      var quadrics = new SymMatrix[vCount];
      var vertSubmesh = new int[vCount]; // -1 = unset, >=0 = single submesh, -2 = shared across multiple submeshes
      for (int i = 0; i < vCount; i++) vertSubmesh[i] = -1;

      var vertTris = new List<int>[vCount];
      var tris = new Tri[totalInputTris];
      int triCount = 0;
      var edgeTriCounts = new Dictionary<EdgeKey, int>(Math.Max(16, totalInputTris * 2));

      for (int s = 0; s < source.SubMeshIndices.Length; s++) {
        int[] idx = source.SubMeshIndices[s];
        if (idx == null) continue;
        for (int i = 0; i + 2 < idx.Length; i += 3) {
          int a = idx[i], b = idx[i + 1], c = idx[i + 2];
          if ((uint)a >= (uint)vCount || (uint)b >= (uint)vCount || (uint)c >= (uint)vCount) continue;
          if (a == b || b == c || c == a) continue;

          Float3 n = ComputeTriNormal(pos[a], pos[b], pos[c], out double area);
          if (area <= 1e-12) continue;

          int tIdx = triCount++;
          tris[tIdx] = new Tri { A = a, B = b, C = c, Submesh = s, Deleted = false, Normal = n };

          (vertTris[a] ?? (vertTris[a] = new List<int>(6))).Add(tIdx);
          (vertTris[b] ?? (vertTris[b] = new List<int>(6))).Add(tIdx);
          (vertTris[c] ?? (vertTris[c] = new List<int>(6))).Add(tIdx);

          MarkSubmesh(vertSubmesh, a, s);
          MarkSubmesh(vertSubmesh, b, s);
          MarkSubmesh(vertSubmesh, c, s);

          double d = -(n.X * (double)pos[a].X + n.Y * (double)pos[a].Y + n.Z * (double)pos[a].Z);
          SymMatrix q = SymMatrix.FromPlane(n.X, n.Y, n.Z, d, weight: Math.Sqrt(area));
          quadrics[a].Add(q);
          quadrics[b].Add(q);
          quadrics[c].Add(q);

          IncrementEdge(edgeTriCounts, a, b);
          IncrementEdge(edgeTriCounts, b, c);
          IncrementEdge(edgeTriCounts, c, a);
        }
      }

      int liveTris = triCount;
      int lowestTarget = stageTargets[order[stageCount - 1]];
      if (liveTris <= lowestTarget) {
        for (int k = 0; k < stageCount; k++) {
          outputs[k] = CloneShallowMesh(source, outputNames != null && k < outputNames.Length && !string.IsNullOrEmpty(outputNames[k]) ? outputNames[k] : source.Name);
        }
        return outputs;
      }

      // Mark open-border vertices and add perpendicular boundary-plane quadrics
      var isBorder = new bool[vCount];
      var borderEdges = new HashSet<EdgeKey>();
      for (int t = 0; t < triCount; t++) {
        ref readonly Tri tr = ref tris[t];
        CheckBorderEdge(tr.A, tr.B, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
        CheckBorderEdge(tr.B, tr.C, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
        CheckBorderEdge(tr.C, tr.A, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
      }

      // Mark vertices whose 3D position is shared by another vertex with different UV, submesh, or hard normal crease
      var posBuckets = new Dictionary<PosKey, int>(vCount);
      var isSeam = new bool[vCount];
      for (int i = 0; i < vCount; i++) {
        if (vertSubmesh[i] == -2) isSeam[i] = true;
        if (vertTris[i] == null) continue;
        var key = new PosKey(
          (int)Math.Round(pos[i].X * 100000f),
          (int)Math.Round(pos[i].Y * 100000f),
          (int)Math.Round(pos[i].Z * 100000f));
        if (posBuckets.TryGetValue(key, out int prev)) {
          bool diffUv = hasUvs && (Math.Abs(uv[i].X - uv[prev].X) > 1e-4f || Math.Abs(uv[i].Y - uv[prev].Y) > 1e-4f);
          bool diffSub = vertSubmesh[i] != vertSubmesh[prev];
          bool diffNorm = hasNormals && (norm[i].X * norm[prev].X + norm[i].Y * norm[prev].Y + norm[i].Z * norm[prev].Z) < 0.7f;
          if (diffUv || diffSub || diffNorm) {
            isSeam[i] = true;
            isSeam[prev] = true;
          }
        } else {
          posBuckets[key] = i;
        }
      }

      var vertVer = new int[vCount];
      var vertDeleted = new bool[vCount];
      var heap = new MinHeap(edgeTriCounts.Count * 2);

      // Seed heap with all unique valid edges (Phase 1: strict seam preservation)
      bool allowSeamCollapse = false;
      foreach (var kv in edgeTriCounts) {
        EdgeKey ek = kv.Key;
        if (TryBuildCandidate(ek.A, ek.B, pos, norm, hasNormals, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, allowSeamCollapse, out CollapseCandidate cand)) {
          heap.Push(cand);
        }
      }

      // Release setup dictionaries before the collapse loop to keep peak memory and GC low
      edgeTriCounts.Clear();
      posBuckets.Clear();

      var neighborStamp = new int[vCount];
      var neighborVerts = new List<int>(32);
      int currentStamp = 0;
      int maxIterations = liveTris * 6 + 1024;
      int iterations = 0;
      bool anyCollapsed = false;

      void RunCollapseUntil(int targetTris) {
        while (liveTris > targetTris && heap.Count > 0 && iterations++ < maxIterations) {
          CollapseCandidate cand = heap.Pop();
          int u = cand.U;
          int v = cand.V;
          if (u == v || vertDeleted[u] || vertDeleted[v]) continue;
          if (vertVer[u] != cand.VerU || vertVer[v] != cand.VerV) continue;

          Float3 newNorm = default;
          if (hasNormals) {
            Float3 nu = norm[u], nv = norm[v];
            float tInterp = cand.InterpT;
            newNorm = MeshNormaliser.Normalize(new Float3(
              nu.X + (nv.X - nu.X) * tInterp,
              nu.Y + (nv.Y - nu.Y) * tInterp,
              nu.Z + (nv.Z - nu.Z) * tInterp));
          }

          // Check geometric face flips and shading-normal corruption on incident triangles before committing collapse (u -> v)
          if (WouldFlipNormals(u, v, cand.TargetPos, newNorm, hasNormals, pos, norm, tris, vertTris)) continue;

          // Commit collapse: move v to TargetPos, merge u into v
          anyCollapsed = true;
          float tInterpCommit = cand.InterpT;
          pos[v] = cand.TargetPos;
          if (hasNormals) {
            norm[v] = newNorm;
          }
          if (hasUvs) {
            Float2 uu = uv[u], uvV = uv[v];
            uv[v] = new Float2(
              uu.X + (uvV.X - uu.X) * tInterpCommit,
              uu.Y + (uvV.Y - uu.Y) * tInterpCommit);
          }

          bool uWasBorder = isBorder[u];
          quadrics[v].Add(quadrics[u]);
          isBorder[v] = isBorder[v] || uWasBorder;
          isSeam[v] = isSeam[v] || isSeam[u];
          vertDeleted[u] = true;
          vertVer[u]++;
          vertVer[v]++;

          // Rewire all triangles referencing u to v, deleting degenerate triangles, and maintain borderEdges incidence
          List<int> uTris = vertTris[u];
          List<int> vTris = vertTris[v];
          if (uTris != null) {
            for (int i = 0; i < uTris.Count; i++) {
              int ti = uTris[i];
              ref Tri tr = ref tris[ti];
              if (tr.Deleted) continue;

              // Only touch borderEdges if u actually belonged to a border edge
              if (uWasBorder) {
                int o1 = tr.A == u ? tr.B : tr.A;
                int o2 = tr.C == u ? tr.B : tr.C;
                if (tr.B == u) { o1 = tr.A; o2 = tr.C; }
                if (borderEdges.Remove(new EdgeKey(u, o1)) && o1 != v) borderEdges.Add(new EdgeKey(v, o1));
                if (borderEdges.Remove(new EdgeKey(u, o2)) && o2 != v) borderEdges.Add(new EdgeKey(v, o2));
              }

              if (tr.A == u) tr.A = v;
              if (tr.B == u) tr.B = v;
              if (tr.C == u) tr.C = v;

              if (tr.A == tr.B || tr.B == tr.C || tr.C == tr.A) {
                tr.Deleted = true;
                liveTris--;
              } else {
                vTris.Add(ti);
              }
            }
            if (uWasBorder) borderEdges.Remove(new EdgeKey(u, v));
            uTris.Clear();
          }

          // Update normals once on v's surviving triangles and collect unique neighbour vertices via stamp array
          currentStamp++;
          neighborVerts.Clear();
          int writeIdx = 0;
          for (int i = 0; i < vTris.Count; i++) {
            int ti = vTris[i];
            ref Tri tr = ref tris[ti];
            if (tr.Deleted) continue;
            if (tr.A == tr.B || tr.B == tr.C || tr.C == tr.A) {
              tr.Deleted = true;
              liveTris--;
              continue;
            }
            tr.Normal = ComputeTriNormal(pos[tr.A], pos[tr.B], pos[tr.C], out _);
            vTris[writeIdx++] = ti;

            int a = tr.A, b = tr.B, c = tr.C;
            if (a != v && neighborStamp[a] != currentStamp) { neighborStamp[a] = currentStamp; neighborVerts.Add(a); }
            if (b != v && neighborStamp[b] != currentStamp) { neighborStamp[b] = currentStamp; neighborVerts.Add(b); }
            if (c != v && neighborStamp[c] != currentStamp) { neighborStamp[c] = currentStamp; neighborVerts.Add(c); }
          }
          if (writeIdx < vTris.Count) vTris.RemoveRange(writeIdx, vTris.Count - writeIdx);

          for (int i = 0; i < neighborVerts.Count; i++) {
            int nb = neighborVerts[i];
            if (vertDeleted[nb]) continue;
            if (TryBuildCandidate(v, nb, pos, norm, hasNormals, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, allowSeamCollapse, out CollapseCandidate next)) {
              heap.Push(next);
            }
          }
        }
      }

      for (int sIdx = 0; sIdx < stageCount; sIdx++) {
        int outSlot = order[sIdx];
        int targetTris = stageTargets[outSlot];

        RunCollapseUntil(targetTris);

        // Phase 2 fallback: on UV-heavy / hard-edged models where pinned seams prevent reaching targetTris,
        // relax seam-to-seam pinning (still preserving material submesh boundaries and open-border openings).
        if (liveTris > targetTris && heap.Count == 0 && !allowSeamCollapse) {
          allowSeamCollapse = true;
          var seenEdges = new HashSet<EdgeKey>();
          for (int t = 0; t < triCount; t++) {
            ref readonly Tri tr = ref tris[t];
            if (tr.Deleted) continue;
            if (seenEdges.Add(new EdgeKey(tr.A, tr.B)) &&
                TryBuildCandidate(tr.A, tr.B, pos, norm, hasNormals, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, true, out CollapseCandidate c1)) {
              heap.Push(c1);
            }
            if (seenEdges.Add(new EdgeKey(tr.B, tr.C)) &&
                TryBuildCandidate(tr.B, tr.C, pos, norm, hasNormals, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, true, out CollapseCandidate c2)) {
              heap.Push(c2);
            }
            if (seenEdges.Add(new EdgeKey(tr.C, tr.A)) &&
                TryBuildCandidate(tr.C, tr.A, pos, norm, hasNormals, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, true, out CollapseCandidate c3)) {
              heap.Push(c3);
            }
          }
          seenEdges.Clear();
          RunCollapseUntil(targetTris);
        }

        outputs[outSlot] = anyCollapsed
          ? BuildCompactedMesh(source, tris, triCount, pos, norm, uv, hasNormals, hasUvs, centerX, centerY, centerZ, normScale, NameFor(outSlot))
          : CloneShallowMesh(source, outputNames != null && outSlot < outputNames.Length && !string.IsNullOrEmpty(outputNames[outSlot]) ? outputNames[outSlot] : source.Name);
      }

      return outputs;
    }

    private static RawMeshData BuildCompactedMesh(
      RawMeshData source,
      Tri[] tris,
      int triCount,
      Float3[] pos,
      Float3[] norm,
      Float2[] uv,
      bool hasNormals,
      bool hasUvs,
      double centerX,
      double centerY,
      double centerZ,
      double normScale,
      string name) {
      int vCount = pos.Length;
      int subCount = source.SubMeshIndices.Length;
      var subLists = new List<int>[subCount];
      for (int s = 0; s < subCount; s++) subLists[s] = new List<int>();

      var remap = new int[vCount];
      for (int i = 0; i < vCount; i++) remap[i] = -1;

      var outPos = new List<Float3>(Math.Min(vCount, triCount));
      var outNorm = hasNormals ? new List<Float3>(Math.Min(vCount, triCount)) : null;
      var outUv = hasUvs ? new List<Float2>(Math.Min(vCount, triCount)) : null;

      int MapVert(int oldIdx) {
        int m = remap[oldIdx];
        if (m >= 0) return m;
        m = outPos.Count;
        remap[oldIdx] = m;
        Float3 np = pos[oldIdx];
        outPos.Add(new Float3(
          (float)(np.X * normScale + centerX),
          (float)(np.Y * normScale + centerY),
          (float)(np.Z * normScale + centerZ)));
        if (hasNormals) outNorm.Add(norm[oldIdx]);
        if (hasUvs) outUv.Add(uv[oldIdx]);
        return m;
      }

      for (int t = 0; t < triCount; t++) {
        ref readonly Tri tr = ref tris[t];
        if (tr.Deleted) continue;
        if (tr.A == tr.B || tr.B == tr.C || tr.C == tr.A) continue;
        var list = subLists[tr.Submesh];
        list.Add(MapVert(tr.A));
        list.Add(MapVert(tr.B));
        list.Add(MapVert(tr.C));
      }

      var subMeshes = new RawSubMesh[subCount];
      var subIndices = new int[subCount][];
      for (int s = 0; s < subCount; s++) {
        subIndices[s] = subLists[s].ToArray();
        subMeshes[s] = new RawSubMesh {
          Topology = 0,
          IndexCount = (uint)subIndices[s].Length
        };
      }

      var result = new RawMeshData {
        Name = name,
        VertexCount = outPos.Count,
        IndexFormat = outPos.Count > 65535 ? 1 : 0,
        Vertices = outPos.ToArray(),
        Normals = hasNormals ? outNorm.ToArray() : null,
        Uv0 = hasUvs ? outUv.ToArray() : null,
        SubMeshes = subMeshes,
        SubMeshIndices = subIndices,
        OriginalIsReadable = true
      };

      MeshNormaliser.RecalculateBounds(result);
      MeshNormaliser.RecalculateNormalsIfMissing(result);
      MeshNormaliser.RecalculateTangentsIfMissing(result);
      return result;
    }

    private static bool TryBuildCandidate(
      int a,
      int b,
      Float3[] pos,
      Float3[] norm,
      bool hasNormals,
      SymMatrix[] quadrics,
      int[] vertSubmesh,
      bool[] isBorder,
      bool[] isSeam,
      HashSet<EdgeKey> borderEdges,
      int[] vertVer,
      bool allowSeamCollapse,
      out CollapseCandidate cand) {
      cand = default;
      if (a == b) return false;

      // Never collapse across different submesh material boundaries
      if (vertSubmesh[a] == -2 || vertSubmesh[b] == -2) return false;
      if (vertSubmesh[a] != vertSubmesh[b]) return false;

      // Phase 1 pins duplicated UV/material/normal seam vertices against moving along seams (prevents cracking UV islands apart);
      // Phase 2 relaxes this only if strict simplification could not reach the target triangle count.
      if (!allowSeamCollapse && isSeam[a] && isSeam[b]) return false;

      bool edgeIsBorder = (isBorder[a] && isBorder[b]) && borderEdges.Contains(new EdgeKey(a, b));

      // Never collapse an interior edge bridging two separate open-border vertices (even in Phase 2):
      // prevents hollow frames (such as windscreen bezels or window cutouts) from collapsing across openings.
      if (isBorder[a] && isBorder[b] && !edgeIsBorder) return false;

      bool lockA = isBorder[a] || isSeam[a];
      bool lockB = isBorder[b] || isSeam[b];

      // In Phase 1, also avoid collapsing a border vertex into a non-border seam vertex across an interior bridge.
      if (!allowSeamCollapse && lockA && lockB && !edgeIsBorder) return false;

      SymMatrix q = SymMatrix.Sum(quadrics[a], quadrics[b]);
      Float3 pa = pos[a], pb = pos[b];
      double edgeLenSq = DistSq(pa, pb);
      Float3 targetPos;
      float t;
      double cost;

      if (lockA && !lockB) {
        // Collapse interior b into locked boundary/seam a
        targetPos = pa;
        t = 0f;
        cost = q.Evaluate(pa.X, pa.Y, pa.Z);
      } else if (lockB && !lockA) {
        // Collapse interior a into locked boundary/seam b
        targetPos = pb;
        t = 1f;
        cost = q.Evaluate(pb.X, pb.Y, pb.Z);
      } else if (lockA && lockB) {
        // Endpoint-only collapse along borders/seams so curved rims and seams stay anchored on existing vertices
        double ca = q.Evaluate(pa.X, pa.Y, pa.Z);
        double cb = q.Evaluate(pb.X, pb.Y, pb.Z);
        if (ca <= cb) {
          targetPos = pa; t = 0f; cost = ca;
        } else {
          targetPos = pb; t = 1f; cost = cb;
        }
        // Small scale-invariant bias (mesh is unit-cube normalised) so interior simplification always precedes border/seam reduction
        cost = edgeIsBorder ? (cost * 2.5 + 1e-8) : (cost * 8.0 + 1e-7);
      } else {
        Float3 mid = new Float3((pa.X + pb.X) * 0.5f, (pa.Y + pb.Y) * 0.5f, (pa.Z + pb.Z) * 0.5f);
        double ca = q.Evaluate(pa.X, pa.Y, pa.Z);
        double cb = q.Evaluate(pb.X, pb.Y, pb.Z);
        double cm = q.Evaluate(mid.X, mid.Y, mid.Z);

        // Pick best of endpoints and midpoint first
        if (cm <= ca && cm <= cb) {
          targetPos = mid; t = 0.5f; cost = cm;
        } else if (ca <= cb) {
          targetPos = pa; t = 0f; cost = ca;
        } else {
          targetPos = pb; t = 1f; cost = cb;
        }

        // Only try unconstrained QEM solve for interior-to-interior collapses, strictly bounded to the local edge neighbourhood
        if (edgeLenSq > 1e-14 && q.TrySolveOptimal(out double ox, out double oy, out double oz)) {
          double optDistSq = DistSq(mid, new Float3((float)ox, (float)oy, (float)oz));
          if (optDistSq <= edgeLenSq * 2.25) {
            double co = q.Evaluate(ox, oy, oz);
            if (co < cost) {
              targetPos = new Float3((float)ox, (float)oy, (float)oz);
              cost = co;
              double proj = ((ox - pa.X) * (pb.X - pa.X) + (oy - pa.Y) * (pb.Y - pa.Y) + (oz - pa.Z) * (pb.Z - pa.Z)) / edgeLenSq;
              t = (float)(proj < 0.0 ? 0.0 : (proj > 1.0 ? 1.0 : proj));
            }
          }
        }
      }

      // Penalise collapsing across sharp normal creases (e.g. welded bevel edges on curved car panels)
      // so smooth regions simplify first and bevel normals aren't smeared across flat panels.
      if (hasNormals) {
        Float3 na = norm[a], nb = norm[b];
        double nDot = na.X * nb.X + na.Y * nb.Y + na.Z * nb.Z;
        if (nDot < 0.85) {
          double crease = Math.Max(0.0, 0.85 - nDot);
          cost += crease * crease * edgeLenSq * 0.25;
        }
      }

      cand = new CollapseCandidate {
        Cost = cost,
        U = a,
        V = b,
        VerU = vertVer[a],
        VerV = vertVer[b],
        TargetPos = targetPos,
        InterpT = t
      };
      return true;
    }

    private static bool WouldFlipNormals(
      int u,
      int v,
      Float3 newPos,
      Float3 newNorm,
      bool hasNormals,
      Float3[] pos,
      Float3[] norm,
      Tri[] tris,
      List<int>[] vertTris) {
      if (CheckVertTrisFlip(u, v, newPos, newNorm, hasNormals, pos, norm, tris, vertTris[u])) return true;
      if (CheckVertTrisFlip(v, u, newPos, newNorm, hasNormals, pos, norm, tris, vertTris[v])) return true;
      return false;
    }

    private static bool CheckVertTrisFlip(
      int moving,
      int other,
      Float3 newPos,
      Float3 newNorm,
      bool hasNormals,
      Float3[] pos,
      Float3[] norm,
      Tri[] tris,
      List<int> list) {
      if (list == null) return false;
      Float3 oldVertNorm = hasNormals ? norm[moving] : default;
      for (int i = 0; i < list.Count; i++) {
        ref readonly Tri tr = ref tris[list[i]];
        if (tr.Deleted) continue;
        // Skip triangles sharing both u and v (they will collapse away)
        if (tr.A == other || tr.B == other || tr.C == other) continue;

        Float3 pa = tr.A == moving ? newPos : pos[tr.A];
        Float3 pb = tr.B == moving ? newPos : pos[tr.B];
        Float3 pc = tr.C == moving ? newPos : pos[tr.C];

        double e1x = pb.X - pa.X, e1y = pb.Y - pa.Y, e1z = pb.Z - pa.Z;
        double e2x = pc.X - pa.X, e2y = pc.Y - pa.Y, e2z = pc.Z - pa.Z;
        double nx = e1y * e2z - e1z * e2y;
        double ny = e1z * e2x - e1x * e2z;
        double nz = e1x * e2y - e1y * e2x;
        double lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= 4e-24) return true; // area <= 1e-12

        // Normalised dot < 0.45 (~63 deg) without Math.Sqrt: dot <= 0 or dot^2 < 0.2025 * lenSq
        double dot = tr.Normal.X * nx + tr.Normal.Y * ny + tr.Normal.Z * nz;
        if (dot <= 0.0 || dot * dot < 0.2025 * lenSq) return true;

        // Guard against smearing a tilted bevel/crease normal onto a cleanly-shaded face (which produces dark Gouraud streaks),
        // and never allow a front-facing vertex normal on any corner of the triangle to flip back-facing.
        if (hasNormals) {
          double oldShade = tr.Normal.X * oldVertNorm.X + tr.Normal.Y * oldVertNorm.Y + tr.Normal.Z * oldVertNorm.Z;
          double newShade = nx * newNorm.X + ny * newNorm.Y + nz * newNorm.Z;
          if (oldShade > 0.0 && newShade <= 0.0) return true;
          if (oldShade > 0.5 && newShade * newShade < 0.25 * lenSq) return true; // stay within 60 deg of face normal

          int c1 = tr.A == moving ? tr.B : tr.A;
          int c2 = tr.C == moving ? tr.B : tr.C;
          if (tr.B == moving) { c1 = tr.A; c2 = tr.C; }
          Float3 n1 = norm[c1], n2 = norm[c2];
          if ((tr.Normal.X * n1.X + tr.Normal.Y * n1.Y + tr.Normal.Z * n1.Z) > 0.0 &&
              (nx * n1.X + ny * n1.Y + nz * n1.Z) <= 0.0) return true;
          if ((tr.Normal.X * n2.X + tr.Normal.Y * n2.Y + tr.Normal.Z * n2.Z) > 0.0 &&
              (nx * n2.X + ny * n2.Y + nz * n2.Z) <= 0.0) return true;
        }
      }
      return false;
    }

    private static void CheckBorderEdge(
      int a,
      int b,
      Float3 triNormal,
      Float3[] pos,
      Dictionary<EdgeKey, int> edgeCounts,
      bool[] isBorder,
      HashSet<EdgeKey> borderEdges,
      SymMatrix[] quadrics) {
      var key = new EdgeKey(a, b);
      if (!edgeCounts.TryGetValue(key, out int count) || count != 1) return;

      isBorder[a] = true;
      isBorder[b] = true;
      borderEdges.Add(key);

      Float3 e = MeshNormaliser.Sub(pos[b], pos[a]);
      Float3 wallN = MeshNormaliser.Normalize(MeshNormaliser.Cross(e, triNormal));
      double edgeLen = Math.Sqrt(DistSq(pos[a], pos[b]));
      if (edgeLen <= 1e-7) return;
      double d = -(wallN.X * (double)pos[a].X + wallN.Y * (double)pos[a].Y + wallN.Z * (double)pos[a].Z);
      SymMatrix qWall = SymMatrix.FromPlane(wallN.X, wallN.Y, wallN.Z, d, weight: 25.0 * edgeLen);
      quadrics[a].Add(qWall);
      quadrics[b].Add(qWall);
    }

    private static void MarkSubmesh(int[] vertSubmesh, int v, int submesh) {
      if (vertSubmesh[v] == -1) vertSubmesh[v] = submesh;
      else if (vertSubmesh[v] != submesh) vertSubmesh[v] = -2;
    }

    private static void IncrementEdge(Dictionary<EdgeKey, int> counts, int a, int b) {
      var k = new EdgeKey(a, b);
      counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
    }

    private static Float3 ComputeTriNormal(Float3 a, Float3 b, Float3 c, out double area) {
      double e1x = b.X - a.X, e1y = b.Y - a.Y, e1z = b.Z - a.Z;
      double e2x = c.X - a.X, e2y = c.Y - a.Y, e2z = c.Z - a.Z;
      double nx = e1y * e2z - e1z * e2y;
      double ny = e1z * e2x - e1x * e2z;
      double nz = e1x * e2y - e1y * e2x;
      double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
      area = len * 0.5;
      if (len <= 1e-12) return new Float3(0f, 1f, 0f);
      return new Float3((float)(nx / len), (float)(ny / len), (float)(nz / len));
    }

    private static double DistSq(Float3 a, Float3 b) {
      double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
      return dx * dx + dy * dy + dz * dz;
    }

    private static RawMeshData CloneShallowMesh(RawMeshData src, string name) {
      var subMeshes = new RawSubMesh[src.SubMeshes.Length];
      var subIndices = new int[src.SubMeshIndices.Length][];
      for (int s = 0; s < src.SubMeshIndices.Length; s++) {
        subIndices[s] = src.SubMeshIndices[s] != null ? (int[])src.SubMeshIndices[s].Clone() : Array.Empty<int>();
        subMeshes[s] = new RawSubMesh { Topology = 0, IndexCount = (uint)subIndices[s].Length };
      }
      var copy = new RawMeshData {
        Name = name,
        VertexCount = src.Vertices.Length,
        IndexFormat = src.IndexFormat,
        Vertices = (Float3[])src.Vertices.Clone(),
        Normals = src.Normals != null ? (Float3[])src.Normals.Clone() : null,
        Tangents = src.Tangents != null ? (Float4[])src.Tangents.Clone() : null,
        Uv0 = src.Uv0 != null ? (Float2[])src.Uv0.Clone() : null,
        SubMeshes = subMeshes,
        SubMeshIndices = subIndices,
        LocalAabb = src.LocalAabb,
        OriginalIsReadable = true
      };
      return copy;
    }
  }
}
