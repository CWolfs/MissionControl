using System;
using System.Collections.Generic;
using BTAssetReader.Core.Geometry;
using BTAssetReader.Core.Models;

namespace BTAssetReader.Tests {
  internal static class MeshDecimatorTests {
    private static RawMeshData BuildSubdividedGrid(int divsX, int divsZ, bool twoSubmeshes = false) {
      int cols = divsX + 1;
      int rows = divsZ + 1;
      var verts = new Float3[cols * rows];
      var norms = new Float3[cols * rows];
      var uvs = new Float2[cols * rows];

      for (int z = 0; z < rows; z++) {
        for (int x = 0; x < cols; x++) {
          int idx = z * cols + x;
          float fx = (float)x / divsX * 10f - 5f;
          float fz = (float)z / divsZ * 10f - 5f;
          float fy = (float)(Math.Sin(fx * 0.5) * Math.Cos(fz * 0.5));
          verts[idx] = new Float3(fx, fy, fz);
          norms[idx] = new Float3(0f, 1f, 0f);
          uvs[idx] = new Float2((float)x / divsX, (float)z / divsZ);
        }
      }

      var sub0 = new List<int>();
      var sub1 = new List<int>();
      for (int z = 0; z < divsZ; z++) {
        for (int x = 0; x < divsX; x++) {
          int i00 = z * cols + x;
          int i10 = i00 + 1;
          int i01 = i00 + cols;
          int i11 = i01 + 1;
          var target = (twoSubmeshes && x >= divsX / 2) ? sub1 : sub0;
          target.Add(i00); target.Add(i01); target.Add(i10);
          target.Add(i10); target.Add(i01); target.Add(i11);
        }
      }

      var subIndices = twoSubmeshes ? new[] { sub0.ToArray(), sub1.ToArray() } : new[] { sub0.ToArray() };
      var subMeshes = new RawSubMesh[subIndices.Length];
      for (int s = 0; s < subIndices.Length; s++) {
        subMeshes[s] = new RawSubMesh { Topology = 0, IndexCount = (uint)subIndices[s].Length };
      }

      var mesh = new RawMeshData {
        Name = "Grid",
        VertexCount = verts.Length,
        Vertices = verts,
        Normals = norms,
        Uv0 = uvs,
        SubMeshes = subMeshes,
        SubMeshIndices = subIndices,
        OriginalIsReadable = true
      };
      MeshNormaliser.RecalculateBounds(mesh);
      return mesh;
    }

    public static void Run(Action<bool, string> assert) {
      RawMeshData src = BuildSubdividedGrid(16, 16); // 512 tris
      RawMeshData lod1 = MeshDecimator.Decimate(src, 0.40f, "Grid_LOD1");
      RawMeshData lod2 = MeshDecimator.Decimate(src, 0.15f, "Grid_LOD2");

      assert(lod1 != null && lod2 != null, "MeshDecimator should produce LOD1 and LOD2");
      int t1 = lod1.SubMeshIndices[0].Length / 3;
      int t2 = lod2.SubMeshIndices[0].Length / 3;
      assert(t1 >= 140 && t1 <= 260, $"LOD1 triangles should be ~40% of 512 (got {t1})");
      assert(t2 >= 40 && t2 <= 120 && t2 < t1, $"LOD2 triangles should be ~15% of 512 and < LOD1 (got {t2})");

      bool validIdx = true;
      foreach (int idx in lod1.SubMeshIndices[0]) {
        if (idx < 0 || idx >= lod1.VertexCount) validIdx = false;
      }
      assert(validIdx && lod1.VertexCount == lod1.Vertices.Length && lod1.Normals.Length == lod1.VertexCount && lod1.Uv0.Length == lod1.VertexCount,
        "MeshDecimator output indices, normals and UVs should stay aligned and in bounds");

      RawMeshData multi = BuildSubdividedGrid(12, 12, twoSubmeshes: true); // 288 tris across 2 submeshes
      RawMeshData multiLod = MeshDecimator.Decimate(multi, 0.40f, "Multi_LOD1");
      assert(multiLod != null && multiLod.SubMeshIndices.Length == 2, "MeshDecimator should preserve submesh count");
      assert(multiLod.SubMeshIndices[0].Length >= 18 && multiLod.SubMeshIndices[1].Length >= 18,
        "MeshDecimator should retain triangles in both submeshes");
      int multiTris = (multiLod.SubMeshIndices[0].Length + multiLod.SubMeshIndices[1].Length) / 3;
      assert(multiTris < 200, $"Multi-submesh LOD1 should reduce triangle count below 200 (got {multiTris})");

      // Long open strip (exercises borderEdges rewiring across multiple collapses)
      RawMeshData strip = BuildSubdividedGrid(24, 2); // 96 tris, mostly open border vertices
      RawMeshData stripLod = MeshDecimator.Decimate(strip, 0.35f, "Strip_LOD1");
      int stripTris = stripLod.SubMeshIndices[0].Length / 3;
      assert(stripLod != null && stripTris < 55 && stripTris >= 12,
        $"Open strip should simplify along rewired border edges (got {stripTris} tris from 96)");

      // Duplicated UV seam (verifies seam vertices stay pinned with zero cracks between halves)
      RawMeshData seamMesh = BuildDuplicatedUvSeamGrid(8, 8); // 128 tris, vertical seam at x=4 with split UVs
      RawMeshData seamLod = MeshDecimator.Decimate(seamMesh, 0.45f, "Seam_LOD1");
      int seamTris = seamLod.SubMeshIndices[0].Length / 3;
      assert(seamLod != null && seamTris < 80, $"UV-seam mesh should simplify interior cleanly (got {seamTris} tris)");
      // Verify every seam position x=0 still appears on both sides (paired vertices preserved)
      var seamLeftCount = 0;
      var seamRightCount = 0;
      for (int i = 0; i < seamLod.VertexCount; i++) {
        if (Math.Abs(seamLod.Vertices[i].X) < 1e-3f) {
          if (seamLod.Uv0[i].X < 0.25f) seamLeftCount++;
          else if (seamLod.Uv0[i].X > 0.75f) seamRightCount++;
        }
      }
      assert(seamLeftCount == seamRightCount && seamLeftCount >= 9,
        $"Duplicated UV seam vertices should stay paired without cracking (left={seamLeftCount}, right={seamRightCount})");

      // Single-pass DecimateMulti should produce descending LOD1 & LOD2 matching single calls
      RawMeshData[] multiPass = MeshDecimator.DecimateMulti(src, new[] { 0.40f, 0.15f }, new[] { "Grid_M1", "Grid_M2" });
      assert(multiPass.Length == 2 && multiPass[0] != null && multiPass[1] != null, "DecimateMulti should return both LODs");
      int m1 = multiPass[0].SubMeshIndices[0].Length / 3;
      int m2 = multiPass[1].SubMeshIndices[0].Length / 3;
      assert(m1 == t1 && m2 == t2, $"DecimateMulti progressive pass should match single-pass counts (got {m1}/{m2}, expected {t1}/{t2})");

      // Heavy UV-seam fallback (Phase 2): aggressive reduction below interior-only limit should still reach target
      RawMeshData seamLod2 = MeshDecimator.Decimate(seamMesh, 0.15f, "Seam_LOD2");
      int seamTris2 = seamLod2.SubMeshIndices[0].Length / 3;
      assert(seamLod2 != null && seamTris2 <= 32 && seamTris2 >= 12,
        $"Phase 2 seam fallback should reach aggressive target ratio (got {seamTris2} tris from 128)");

      Console.WriteLine($"MeshDecimator verified: 512 -> LOD1={t1}, LOD2={t2}; multi-submesh 288 -> {multiTris}; strip 96 -> {stripTris}; seam 128 -> {seamTris}/{seamTris2}.");
    }

    private static RawMeshData BuildDuplicatedUvSeamGrid(int divsX, int divsZ) {
      int half = divsX / 2;
      int rows = divsZ + 1;
      var verts = new List<Float3>();
      var norms = new List<Float3>();
      var uvs = new List<Float2>();
      var tris = new List<int>();

      void AddHalf(int startCol, int endCol, float uMin, float uMax) {
        int baseIdx = verts.Count;
        int cols = endCol - startCol + 1;
        for (int z = 0; z < rows; z++) {
          for (int x = startCol; x <= endCol; x++) {
            float fx = (float)x / divsX * 10f - 5f;
            float fz = (float)z / divsZ * 10f - 5f;
            verts.Add(new Float3(fx, 0f, fz));
            norms.Add(new Float3(0f, 1f, 0f));
            float t = (float)(x - startCol) / (endCol - startCol);
            uvs.Add(new Float2(uMin + (uMax - uMin) * t, (float)z / divsZ));
          }
        }
        for (int z = 0; z < divsZ; z++) {
          for (int c = 0; c < cols - 1; c++) {
            int i00 = baseIdx + z * cols + c;
            int i10 = i00 + 1;
            int i01 = i00 + cols;
            int i11 = i01 + 1;
            tris.Add(i00); tris.Add(i01); tris.Add(i10);
            tris.Add(i10); tris.Add(i01); tris.Add(i11);
          }
        }
      }

      // Left half ends at x=0 with u=0.1; right half starts at x=0 with u=0.9 (duplicated seam positions)
      AddHalf(0, half, 0.0f, 0.1f);
      AddHalf(half, divsX, 0.9f, 1.0f);

      var mesh = new RawMeshData {
        Name = "SeamGrid",
        VertexCount = verts.Count,
        Vertices = verts.ToArray(),
        Normals = norms.ToArray(),
        Uv0 = uvs.ToArray(),
        SubMeshes = new[] { new RawSubMesh { Topology = 0, IndexCount = (uint)tris.Count } },
        SubMeshIndices = new[] { tris.ToArray() },
        OriginalIsReadable = true
      };
      MeshNormaliser.RecalculateBounds(mesh);
      return mesh;
    }
  }
}
