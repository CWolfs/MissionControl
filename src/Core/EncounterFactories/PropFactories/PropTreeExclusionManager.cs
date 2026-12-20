using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Newtonsoft.Json.Linq;
using Harmony;
using Gaia;
using BattleTech.Rendering.Trees;
using BTAssetReader.Unity;

namespace MissionControl.EncounterFactories {
  public static class PropTreeExclusionManager {
    private sealed class PendingExclusion {
      public GameObject OwnerGO;
      public bool IsCenterPivot;
      public PropFoundationSpec Foundation;
      public PropLocalFootprint? PresetFootprint;
    }

    private static readonly FieldInfo QuadTreeField = AccessTools.Field(typeof(RenderTrees), "_quadTree");
    private static readonly FieldInfo ImposterRootField = AccessTools.Field(typeof(RenderTrees), "_imposterRoot");
    private static readonly FieldInfo QuadTreePrototypesField = AccessTools.Field(typeof(RenderTrees), "quadTreePrototypes");
    private static readonly FieldInfo FakeNodeField = AccessTools.Field(typeof(RenderTrees), "_fakeNode");
    private static readonly FieldInfo TerrainField = AccessTools.Field(typeof(RenderTrees), "_terrain");

    private static readonly FieldInfo ImposterGenMaterialField = AccessTools.Field(typeof(QuadTreeImposter), "imposterGenerateMaterial");
    private static readonly FieldInfo ImposterCommandBufField = AccessTools.Field(typeof(QuadTreeImposter), "_commandBuf");
    private static readonly FieldInfo MaterialDictField = AccessTools.Field(typeof(QuadTreePrototype), "materialDict");
    private static readonly MethodInfo QuadTreeNodeCleanupMethod = AccessTools.Method(typeof(QuadTreeNode), "Cleanup");

    private static readonly List<PendingExclusion> pending = new List<PendingExclusion>();
    private static readonly List<TreeExclusionFootprint> activeFootprints = new List<TreeExclusionFootprint>();

    private static int capturedTerrainInstanceId = 0;
    private static readonly List<GameObject> capturedPlacedTreeParents = new List<GameObject>();
    private static List<GameObject> pendingInitCandidates = null;
    private static int pendingInitTerrainId = 0;

    public static bool HasActiveExclusions => activeFootprints.Count > 0;

    public static bool ParseClearTrees(JObject propJson) {
      if (propJson == null || !propJson.ContainsKey("ClearTrees")) {
        return PropTreeExclusion.DefaultClearTrees;
      }

      JToken token = propJson["ClearTrees"];
      if (token == null || token.Type == JTokenType.Null) {
        return PropTreeExclusion.DefaultClearTrees;
      }

      if (token.Type == JTokenType.Boolean) {
        return token.Value<bool>();
      }

      if (bool.TryParse(token.ToString(), out bool parsed)) {
        return parsed;
      }

      return PropTreeExclusion.DefaultClearTrees;
    }

    /// <summary>
    /// Clears pending and active exclusion footprints for a new contract build while preserving
    /// any captured placed-tree parent references for the current terrain scene.
    /// </summary>
    public static void ClearExclusions() {
      pending.Clear();
      activeFootprints.Clear();
    }

    /// <summary>
    /// Full reset on combat destruction / scene unload.
    /// </summary>
    public static void ResetForNewScene() {
      ClearExclusions();
      capturedTerrainInstanceId = 0;
      capturedPlacedTreeParents.Clear();
      pendingInitCandidates = null;
      pendingInitTerrainId = 0;
    }

    public static void Register(
      GameObject ownerGO,
      bool isCenterPivot,
      PropFoundationSpec foundation = null,
      PropLocalFootprint? presetFootprint = null) {
      if (ownerGO == null) return;

      pending.Add(new PendingExclusion {
        OwnerGO = ownerGO,
        IsCenterPivot = isCenterPivot,
        Foundation = foundation,
        PresetFootprint = presetFootprint
      });
    }

    public static void FinaliseAll() {
      activeFootprints.Clear();

      if (pending.Count == 0) return;

      try {
        for (int i = 0; i < pending.Count; i++) {
          PendingExclusion item = pending[i];
          if (item.OwnerGO == null) continue;

          try {
            if (PropTreeExclusion.TryBuildFootprint(item.OwnerGO, item.IsCenterPivot, item.Foundation, out TreeExclusionFootprint fp, item.PresetFootprint)) {
              activeFootprints.Add(fp);
            } else if (Main.Settings.DebugMode) {
              Main.Logger.LogDebug($"[PropTreeExclusionManager.FinaliseAll] Could not measure footprint for '{item.OwnerGO.name}'; skipping tree exclusion.");
            }
          } catch (Exception ex) {
            Main.Logger.LogError($"[PropTreeExclusionManager.FinaliseAll] Failed measuring footprint for '{item.OwnerGO?.name}': {ex}");
          }
        }
      } finally {
        pending.Clear();
      }

      if (activeFootprints.Count > 0) {
        Main.LogDebug($"[PropTreeExclusionManager.FinaliseAll] Registered {activeFootprints.Count} prop tree exclusion footprint(s).");
        RebuildRenderTreesIfInitialised();
      }
    }

    public static bool IsExcluded(float worldX, float worldZ) {
      if (activeFootprints.Count == 0) return false;
      return PropTreeExclusion.ContainsAny(activeFootprints, worldX, worldZ);
    }

    /// <summary>
    /// Called from a Harmony prefix on <see cref="RenderTrees.InitQuadTree"/>. Snapshots active placed/stamp tree
    /// parent candidates on first init for a terrain, and re-activates only the parents vanilla previously
    /// deactivated before a subsequent rebuild.
    /// </summary>
    public static void OnInitQuadTreePrefix(RenderTrees instance) {
      pendingInitCandidates = null;
      pendingInitTerrainId = 0;
      if (instance == null) return;

      Terrain terrain = ResolveTerrain(instance);
      if (terrain == null) return;

      int terrainId = terrain.GetInstanceID();
      if (capturedTerrainInstanceId == terrainId) {
        for (int i = 0; i < capturedPlacedTreeParents.Count; i++) {
          GameObject go = capturedPlacedTreeParents[i];
          if (go != null && !go.activeSelf) {
            go.SetActive(true);
          }
        }
        return;
      }

      pendingInitTerrainId = terrainId;
      pendingInitCandidates = CollectActivePlacedTreeParentCandidates(instance);
    }

    /// <summary>
    /// Called from a Harmony postfix on <see cref="RenderTrees.InitQuadTree"/>. Retains only the candidates
    /// that vanilla <see cref="RenderTrees.InitQuadTree"/> actually transitioned from active to inactive.
    /// </summary>
    public static void OnInitQuadTreePostfix(RenderTrees instance) {
      if (pendingInitCandidates == null) return;

      try {
        capturedTerrainInstanceId = pendingInitTerrainId;
        capturedPlacedTreeParents.Clear();

        for (int i = 0; i < pendingInitCandidates.Count; i++) {
          GameObject go = pendingInitCandidates[i];
          if (go != null && !go.activeSelf) {
            capturedPlacedTreeParents.Add(go);
          }
        }
      } finally {
        pendingInitCandidates = null;
        pendingInitTerrainId = 0;
      }
    }

    private static Terrain ResolveTerrain(RenderTrees instance) {
      Terrain terrain = null;
      if (TerrainField != null) {
        terrain = TerrainField.GetValue(instance) as Terrain;
      }
      if (terrain == null) {
        terrain = Terrain.activeTerrain;
      }
      return terrain;
    }

    private static List<GameObject> CollectActivePlacedTreeParentCandidates(RenderTrees instance) {
      List<GameObject> candidates = new List<GameObject>();

      GameObject stampRoot = null;
      GameObject placedRoot = GameObject.Find("Parent_Placed_Trees");

      if (instance.captureGaia) {
        StampParent stampParent = UnityEngine.Object.FindObjectOfType<StampParent>();
        if (stampParent != null) {
          stampRoot = stampParent.gameObject;
        } else {
          GameObject gameGo = GameObject.Find("GAME");
          if (gameGo != null) {
            for (int i = 0; i < gameGo.transform.childCount; i++) {
              GameObject child = gameGo.transform.GetChild(i).gameObject;
              if (child.name == "Parent_Stamp_Deco") {
                stampRoot = child;
                break;
              }
            }
          }
        }
      }

      if ((stampRoot == null || !stampRoot.activeInHierarchy) && (placedRoot == null || !placedRoot.activeInHierarchy)) {
        return candidates;
      }

      HashSet<GameObject> seen = new HashSet<GameObject>();
      void TrackActive(GameObject go) {
        if (go != null && go.activeSelf && seen.Add(go)) {
          candidates.Add(go);
        }
      }

      TrackActive(placedRoot);

      List<LODGroup> lodGroups = new List<LODGroup>();
      if (stampRoot != null && stampRoot.activeInHierarchy) {
        lodGroups.AddRange(stampRoot.GetComponentsInChildren<LODGroup>());
      }
      if (placedRoot != null && placedRoot.activeInHierarchy) {
        lodGroups.AddRange(placedRoot.GetComponentsInChildren<LODGroup>());
      }

      for (int i = 0; i < lodGroups.Count; i++) {
        LODGroup lg = lodGroups[i];
        if (lg == null || lg.gameObject == null) continue;
        string name = lg.gameObject.name;
        if (!name.Contains("Tree") && !name.Contains("Bush")) continue;
        if (lg.transform.parent != null) {
          TrackActive(lg.transform.parent.gameObject);
        }
      }

      return candidates;
    }

    private static void RebuildRenderTreesIfInitialised() {
      if (QuadTreeField == null) return;

      RenderTrees[] renderers = UnityEngine.Object.FindObjectsOfType<RenderTrees>();
      if (renderers == null || renderers.Length == 0) return;

      List<RenderTrees> toReenable = new List<RenderTrees>();
      List<QuadTree> oldQuadTrees = new List<QuadTree>();
      List<QuadTreePrototype[]> oldPrototypeArrays = new List<QuadTreePrototype[]>();
      List<Array> oldFakeNodeArrays = new List<Array>();
      List<Material> oldMaterialKeys = CaptureMaterialDictKeys();

      try {
        for (int i = 0; i < renderers.Length; i++) {
          RenderTrees rt = renderers[i];
          if (rt == null || !rt.enabled) continue;
          QuadTree oldTree = QuadTreeField.GetValue(rt) as QuadTree;
          if (oldTree == null) continue;

          oldQuadTrees.Add(oldTree);

          if (QuadTreePrototypesField != null && QuadTreePrototypesField.GetValue(rt) is QuadTreePrototype[] protos) {
            oldPrototypeArrays.Add(protos);
          }

          if (FakeNodeField != null && FakeNodeField.GetValue(rt) is Array fakeNodes) {
            oldFakeNodeArrays.Add(fakeNodes);
          }

          toReenable.Add(rt);
          rt.enabled = false;

          if (QuadTreePrototypesField != null) {
            QuadTreePrototypesField.SetValue(rt, null);
          }
          if (FakeNodeField != null) {
            FakeNodeField.SetValue(rt, null);
          }
        }

        if (toReenable.Count == 0) return;

        CleanupDisposedRenderTreesResources(oldQuadTrees, oldPrototypeArrays, oldFakeNodeArrays, oldMaterialKeys);
        DestroyImposterRoot();
      } catch (Exception ex) {
        Main.Logger.LogError($"[PropTreeExclusionManager.RebuildRenderTreesIfInitialised] Failed rebuilding RenderTrees: {ex}");
      } finally {
        for (int i = 0; i < toReenable.Count; i++) {
          RenderTrees rt = toReenable[i];
          if (rt != null) {
            rt.enabled = true;
          }
        }
      }
    }

    private static List<Material> CaptureMaterialDictKeys() {
      List<Material> keys = new List<Material>();
      if (MaterialDictField == null) return keys;

      if (MaterialDictField.GetValue(null) is Dictionary<Material, Material> dict && dict.Count > 0) {
        foreach (Material key in dict.Keys) {
          if (key != null) keys.Add(key);
        }
      }
      return keys;
    }

    private static void CleanupDisposedRenderTreesResources(
      List<QuadTree> oldQuadTrees,
      List<QuadTreePrototype[]> oldPrototypeArrays,
      List<Array> oldFakeNodeArrays,
      List<Material> oldMaterialKeys) {
      // H1: QuadTree.Dispose() disposes the native CullingGroup that vanilla RenderTrees.OnDisable() leaks
      for (int i = 0; i < oldQuadTrees.Count; i++) {
        try {
          oldQuadTrees[i]?.Dispose();
        } catch (Exception ex) {
          Main.Logger.LogWarning($"[PropTreeExclusionManager] QuadTree.Dispose failed: {ex.Message}");
        }
      }

      // H2: Destroy Texture2Ds, imposterGenerateMaterial, and CommandBuffers that QuadTreeImposter.CleanupTextures() omits
      for (int i = 0; i < oldPrototypeArrays.Count; i++) {
        QuadTreePrototype[] protos = oldPrototypeArrays[i];
        if (protos == null) continue;
        for (int j = 0; j < protos.Length; j++) {
          QuadTreePrototype proto = protos[j];
          QuadTreeImposter imp = proto?.imposter;
          if (imp == null) continue;

          if (imp.imposterAlbedoTex != null) UnityEngine.Object.DestroyImmediate(imp.imposterAlbedoTex);
          if (imp.imposterSpecularTex != null) UnityEngine.Object.DestroyImmediate(imp.imposterSpecularTex);
          if (imp.imposterNormalTex != null) UnityEngine.Object.DestroyImmediate(imp.imposterNormalTex);

          if (ImposterGenMaterialField != null) {
            Material genMat = ImposterGenMaterialField.GetValue(imp) as Material;
            if (genMat != null) {
              UnityEngine.Object.DestroyImmediate(genMat);
              ImposterGenMaterialField.SetValue(imp, null);
            }
          }

          if (ImposterCommandBufField != null) {
            CommandBuffer cb = ImposterCommandBufField.GetValue(imp) as CommandBuffer;
            if (cb != null) {
              cb.Release();
              cb.Dispose();
              ImposterCommandBufField.SetValue(imp, null);
            }
          }
        }
      }

      // H2: Destroy runtime-cloned Material keys left behind when vanilla OnDisable() only destroyed materialDict.Values
      for (int i = 0; i < oldMaterialKeys.Count; i++) {
        Material keyMat = oldMaterialKeys[i];
        if (keyMat != null) {
          UnityEngine.Object.DestroyImmediate(keyMat);
        }
      }

      // H3: Clean up _fakeNode mesh allocations that vanilla OnDisable() leaves behind
      if (QuadTreeNodeCleanupMethod != null) {
        for (int i = 0; i < oldFakeNodeArrays.Count; i++) {
          Array arr = oldFakeNodeArrays[i];
          if (arr == null) continue;
          for (int j = 0; j < arr.Length; j++) {
            object node = arr.GetValue(j);
            if (node != null) {
              QuadTreeNodeCleanupMethod.Invoke(node, null);
            }
          }
        }
      }
    }

    private static void DestroyImposterRoot() {
      if (ImposterRootField == null) return;
      Transform oldRoot = ImposterRootField.GetValue(null) as Transform;
      if (oldRoot != null) {
        oldRoot.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(oldRoot.gameObject);
      }
      ImposterRootField.SetValue(null, null);
    }
  }
}
