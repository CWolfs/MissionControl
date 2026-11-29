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
      private CollapseCandidate[] _items = new CollapseCandidate[256];
      public int Count { get; private set; }

      public void Push(in CollapseCandidate item) {
        if (Count == _items.Length) {
          Array.Resize(ref _items, _items.Length * 2);
        }
        int i = Count++;
        _items[i] = item;
        while (i > 0) {
          int parent = (i - 1) >> 1;
          if (_items[parent].Cost <= _items[i].Cost) break;
          var tmp = _items[parent];
          _items[parent] = _items[i];
          _items[i] = tmp;
          i = parent;
        }
      }

      public CollapseCandidate Pop() {
        CollapseCandidate root = _items[0];
        Count--;
        if (Count > 0) {
          _items[0] = _items[Count];
          int i = 0;
          while (true) {
            int l = (i << 1) + 1;
            int r = l + 1;
            int smallest = i;
            if (l < Count && _items[l].Cost < _items[smallest].Cost) smallest = l;
            if (r < Count && _items[r].Cost < _items[smallest].Cost) smallest = r;
            if (smallest == i) break;
            var tmp = _items[i];
            _items[i] = _items[smallest];
            _items[smallest] = tmp;
            i = smallest;
          }
        }
        return root;
      }
    }

    /// <summary>
    /// Decimates <paramref name="source"/> to approximately <paramref name="targetRatio"/> of its
    /// triangle count (clamped to [0.02, 0.98]), preserving submesh indices, UV boundaries, and silhouettes.
    /// </summary>
    public static RawMeshData Decimate(RawMeshData source, float targetRatio, string outputName = null, int minTriangles = 12) {
      if (source == null || source.Vertices == null || source.Vertices.Length == 0 || source.SubMeshIndices == null) {
        return null;
      }

      int totalInputTris = 0;
      for (int s = 0; s < source.SubMeshIndices.Length; s++) {
        if (source.SubMeshIndices[s] != null) totalInputTris += source.SubMeshIndices[s].Length / 3;
      }
      if (totalInputTris <= minTriangles) {
        return CloneShallowMesh(source, outputName ?? source.Name);
      }

      float clampedRatio = targetRatio < 0.02f ? 0.02f : (targetRatio > 0.98f ? 0.98f : targetRatio);
      int targetTris = Math.Max(minTriangles, (int)Math.Round(totalInputTris * clampedRatio));

      int vCount = source.Vertices.Length;
      bool hasNormals = source.Normals != null && source.Normals.Length == vCount;
      bool hasUvs = source.Uv0 != null && source.Uv0.Length == vCount;

      var pos = new Float3[vCount];
      Array.Copy(source.Vertices, pos, vCount);
      var norm = hasNormals ? (Float3[])source.Normals.Clone() : null;
      var uv = hasUvs ? (Float2[])source.Uv0.Clone() : null;

      var quadrics = new SymMatrix[vCount];
      var vertSubmesh = new int[vCount]; // -1 = unset, >=0 = single submesh, -2 = shared across multiple submeshes
      for (int i = 0; i < vCount; i++) vertSubmesh[i] = -1;

      var vertTris = new List<int>[vCount];
      for (int i = 0; i < vCount; i++) vertTris[i] = new List<int>(6);

      var tris = new List<Tri>(totalInputTris);
      var edgeTriCounts = new Dictionary<long, int>(totalInputTris * 2);

      for (int s = 0; s < source.SubMeshIndices.Length; s++) {
        int[] idx = source.SubMeshIndices[s];
        if (idx == null) continue;
        for (int i = 0; i + 2 < idx.Length; i += 3) {
          int a = idx[i], b = idx[i + 1], c = idx[i + 2];
          if (a < 0 || a >= vCount || b < 0 || b >= vCount || c < 0 || c >= vCount) continue;
          if (a == b || b == c || c == a) continue;

          Float3 n = ComputeTriNormal(pos[a], pos[b], pos[c], out double area);
          if (area <= 1e-12) continue;

          int tIdx = tris.Count;
          tris.Add(new Tri { A = a, B = b, C = c, Submesh = s, Deleted = false, Normal = n });
          vertTris[a].Add(tIdx);
          vertTris[b].Add(tIdx);
          vertTris[c].Add(tIdx);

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

      int liveTris = tris.Count;
      if (liveTris <= targetTris) {
        return CloneShallowMesh(source, outputName ?? source.Name);
      }

      // Mark open-border / UV-seam vertices and add perpendicular boundary-plane quadrics
      var isBorder = new bool[vCount];
      var borderEdges = new HashSet<long>();
      for (int t = 0; t < tris.Count; t++) {
        Tri tr = tris[t];
        CheckBorderEdge(tr.A, tr.B, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
        CheckBorderEdge(tr.B, tr.C, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
        CheckBorderEdge(tr.C, tr.A, tr.Normal, pos, edgeTriCounts, isBorder, borderEdges, quadrics);
      }

      // Mark vertices whose 3D position is shared by another vertex with different UV or submesh as UV/material seams
      var posBuckets = new Dictionary<(int, int, int), int>(vCount);
      var isSeam = new bool[vCount];
      for (int i = 0; i < vCount; i++) {
        if (vertSubmesh[i] == -2) isSeam[i] = true;
        if (vertTris[i].Count == 0) continue;
        var key = ((int)Math.Round(pos[i].X * 10000f), (int)Math.Round(pos[i].Y * 10000f), (int)Math.Round(pos[i].Z * 10000f));
        if (posBuckets.TryGetValue(key, out int prev)) {
          bool diffUv = hasUvs && (Math.Abs(uv[i].X - uv[prev].X) > 1e-4f || Math.Abs(uv[i].Y - uv[prev].Y) > 1e-4f);
          bool diffSub = vertSubmesh[i] != vertSubmesh[prev];
          if (diffUv || diffSub) {
            isSeam[i] = true;
            isSeam[prev] = true;
          }
        } else {
          posBuckets[key] = i;
        }
      }

      var vertVer = new int[vCount];
      var vertDeleted = new bool[vCount];
      var heap = new MinHeap();

      // Seed heap with all unique valid edges
      foreach (var kv in edgeTriCounts) {
        int u = (int)(kv.Key >> 32);
        int v = (int)(kv.Key & 0xFFFFFFFFL);
        if (TryBuildCandidate(u, v, pos, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, out CollapseCandidate cand)) {
          heap.Push(cand);
        }
      }

      var neighborVerts = new HashSet<int>();
      int maxIterations = liveTris * 6 + 1024;
      int iterations = 0;

      while (liveTris > targetTris && heap.Count > 0 && iterations++ < maxIterations) {
        CollapseCandidate cand = heap.Pop();
        int u = cand.U;
        int v = cand.V;
        if (u == v || vertDeleted[u] || vertDeleted[v]) continue;
        if (vertVer[u] != cand.VerU || vertVer[v] != cand.VerV) continue;

        // Check normal flips on incident triangles before committing collapse (u -> v)
        if (WouldFlipNormals(u, v, cand.TargetPos, pos, tris, vertTris)) continue;

        // Commit collapse: move v to TargetPos, merge u into v
        float tInterp = cand.InterpT;
        pos[v] = cand.TargetPos;
        if (hasNormals) {
          Float3 nu = norm[u], nv = norm[v];
          norm[v] = MeshNormaliser.Normalize(new Float3(
            nu.X + (nv.X - nu.X) * tInterp,
            nu.Y + (nv.Y - nu.Y) * tInterp,
            nu.Z + (nv.Z - nu.Z) * tInterp));
        }
        if (hasUvs) {
          Float2 uu = uv[u], uvV = uv[v];
          uv[v] = new Float2(
            uu.X + (uvV.X - uu.X) * tInterp,
            uu.Y + (uvV.Y - uu.Y) * tInterp);
        }

        quadrics[v].Add(quadrics[u]);
        isBorder[v] = isBorder[v] || isBorder[u];
        isSeam[v] = isSeam[v] || isSeam[u];
        vertDeleted[u] = true;
        vertVer[u]++;
        vertVer[v]++;

        // Rewire all triangles referencing u to v, deleting degenerate triangles, and maintain borderEdges incidence
        List<int> uTris = vertTris[u];
        for (int i = 0; i < uTris.Count; i++) {
          int ti = uTris[i];
          Tri tr = tris[ti];
          if (tr.Deleted) continue;

          // Transfer any open border edge incident to u onto v before modifying triangle indices
          int o1 = tr.A == u ? tr.B : tr.A;
          int o2 = tr.C == u ? tr.B : tr.C;
          if (tr.B == u) { o1 = tr.A; o2 = tr.C; }
          if (borderEdges.Remove(EdgeKey(u, o1)) && o1 != v) borderEdges.Add(EdgeKey(v, o1));
          if (borderEdges.Remove(EdgeKey(u, o2)) && o2 != v) borderEdges.Add(EdgeKey(v, o2));

          if (tr.A == u) tr.A = v;
          if (tr.B == u) tr.B = v;
          if (tr.C == u) tr.C = v;

          if (tr.A == tr.B || tr.B == tr.C || tr.C == tr.A) {
            tr.Deleted = true;
            tris[ti] = tr;
            liveTris--;
          } else {
            tr.Normal = ComputeTriNormal(pos[tr.A], pos[tr.B], pos[tr.C], out _);
            tris[ti] = tr;
            vertTris[v].Add(ti);
          }
        }
        borderEdges.Remove(EdgeKey(u, v));
        uTris.Clear();

        // Update normals on v's remaining triangles and collect unique neighbor vertices
        neighborVerts.Clear();
        List<int> vTris = vertTris[v];
        int writeIdx = 0;
        for (int i = 0; i < vTris.Count; i++) {
          int ti = vTris[i];
          Tri tr = tris[ti];
          if (tr.Deleted) continue;
          if (tr.A == tr.B || tr.B == tr.C || tr.C == tr.A) {
            tr.Deleted = true;
            tris[ti] = tr;
            liveTris--;
            continue;
          }
          tr.Normal = ComputeTriNormal(pos[tr.A], pos[tr.B], pos[tr.C], out _);
          tris[ti] = tr;
          vTris[writeIdx++] = ti;
          if (tr.A != v) neighborVerts.Add(tr.A);
          if (tr.B != v) neighborVerts.Add(tr.B);
          if (tr.C != v) neighborVerts.Add(tr.C);
        }
        if (writeIdx < vTris.Count) vTris.RemoveRange(writeIdx, vTris.Count - writeIdx);

        foreach (int nb in neighborVerts) {
          if (vertDeleted[nb]) continue;
          if (TryBuildCandidate(v, nb, pos, quadrics, vertSubmesh, isBorder, isSeam, borderEdges, vertVer, out CollapseCandidate next)) {
            heap.Push(next);
          }
        }
      }

      // Compact surviving vertices & build submesh index buffers matching source.SubMeshIndices.Length
      int subCount = source.SubMeshIndices.Length;
      var subLists = new List<int>[subCount];
      for (int s = 0; s < subCount; s++) subLists[s] = new List<int>();

      var remap = new int[vCount];
      for (int i = 0; i < vCount; i++) remap[i] = -1;

      var outPos = new List<Float3>(vCount);
      var outNorm = hasNormals ? new List<Float3>(vCount) : null;
      var outUv = hasUvs ? new List<Float2>(vCount) : null;

      int MapVert(int oldIdx) {
        int m = remap[oldIdx];
        if (m >= 0) return m;
        m = outPos.Count;
        remap[oldIdx] = m;
        outPos.Add(pos[oldIdx]);
        if (hasNormals) outNorm.Add(norm[oldIdx]);
        if (hasUvs) outUv.Add(uv[oldIdx]);
        return m;
      }

      for (int t = 0; t < tris.Count; t++) {
        Tri tr = tris[t];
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
        Name = outputName ?? $"{source.Name}_LOD",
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
      SymMatrix[] quadrics,
      int[] vertSubmesh,
      bool[] isBorder,
      bool[] isSeam,
      HashSet<long> borderEdges,
      int[] vertVer,
      out CollapseCandidate cand) {
      cand = default;
      if (a == b) return false;

      // Never collapse across different submesh material boundaries
      if (vertSubmesh[a] == -2 || vertSubmesh[b] == -2) return false;
      if (vertSubmesh[a] != vertSubmesh[b]) return false;

      // Pin duplicated UV/material seam vertices against moving along seams (prevents cracking UV islands apart);
      // interior vertices may still collapse onto a seam vertex, and non-seam open borders may collapse along borderEdges
      if (isSeam[a] && isSeam[b]) return false;

      bool lockA = isBorder[a] || isSeam[a];
      bool lockB = isBorder[b] || isSeam[b];
      bool edgeIsBorder = borderEdges.Contains(EdgeKey(a, b));

      // Prevent collapsing two distinct boundary vertices unless they share an actual open border edge
      if (lockA && lockB && !edgeIsBorder) return false;

      SymMatrix q = SymMatrix.Sum(quadrics[a], quadrics[b]);
      Float3 pa = pos[a], pb = pos[b];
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

        // Only try unconstrained QEM solve for interior-to-interior collapses
        if (!lockA && !lockB && q.TrySolveOptimal(out double ox, out double oy, out double oz)) {
          double edgeLenSq = DistSq(pa, pb);
          double optDistSq = DistSq(mid, new Float3((float)ox, (float)oy, (float)oz));
          if (optDistSq <= Math.Max(edgeLenSq * 2.25, 1e-6)) {
            double co = q.Evaluate(ox, oy, oz);
            if (co < cost) {
              targetPos = new Float3((float)ox, (float)oy, (float)oz);
              cost = co;
              double edgeLen = Math.Sqrt(edgeLenSq);
              if (edgeLen > 1e-6) {
                double proj = ((ox - pa.X) * (pb.X - pa.X) + (oy - pa.Y) * (pb.Y - pa.Y) + (oz - pa.Z) * (pb.Z - pa.Z)) / edgeLenSq;
                t = (float)(proj < 0.0 ? 0.0 : (proj > 1.0 ? 1.0 : proj));
              } else {
                t = 0.5f;
              }
            }
          }
        }

        // Mild extra penalty for collapsing along a seam/border edge so interior triangles simplify first
        if (lockA && lockB) cost = cost * 2.5 + 1e-5;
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

    private static bool WouldFlipNormals(int u, int v, Float3 newPos, Float3[] pos, List<Tri> tris, List<int>[] vertTris) {
      if (CheckVertTrisFlip(u, v, newPos, pos, tris, vertTris[u])) return true;
      if (CheckVertTrisFlip(v, u, newPos, pos, tris, vertTris[v])) return true;
      return false;
    }

    private static bool CheckVertTrisFlip(int moving, int other, Float3 newPos, Float3[] pos, List<Tri> tris, List<int> list) {
      for (int i = 0; i < list.Count; i++) {
        Tri tr = tris[list[i]];
        if (tr.Deleted) continue;
        // Skip triangles sharing both u and v (they will collapse away)
        bool hasOther = tr.A == other || tr.B == other || tr.C == other;
        if (hasOther) continue;

        Float3 pa = tr.A == moving ? newPos : pos[tr.A];
        Float3 pb = tr.B == moving ? newPos : pos[tr.B];
        Float3 pc = tr.C == moving ? newPos : pos[tr.C];
        Float3 newN = ComputeTriNormal(pa, pb, pc, out double newArea);
        if (newArea <= 1e-12) return true;
        float dot = tr.Normal.X * newN.X + tr.Normal.Y * newN.Y + tr.Normal.Z * newN.Z;
        if (dot < 0.25f) return true;
      }
      return false;
    }

    private static void CheckBorderEdge(
      int a,
      int b,
      Float3 triNormal,
      Float3[] pos,
      Dictionary<long, int> edgeCounts,
      bool[] isBorder,
      HashSet<long> borderEdges,
      SymMatrix[] quadrics) {
      long key = EdgeKey(a, b);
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

    private static long EdgeKey(int a, int b) =>
      a < b ? (((long)a << 32) | (uint)b) : (((long)b << 32) | (uint)a);

    private static void IncrementEdge(Dictionary<long, int> counts, int a, int b) {
      long k = EdgeKey(a, b);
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
