using System;
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json.Linq;
using BTAssetReader.Unity;

namespace MissionControl.EncounterFactories {
  public static class PropFoundationManager {
    private sealed class PendingFoundation {
      public GameObject OwnerGO;
      public PropFoundationSpec Spec;
      public bool IsCenterPivot;
      public PropLocalFootprint? PresetFootprint;
      public BuildingFactory DeferredFadeBuildingFactory;
    }

    private static readonly List<PendingFoundation> pending = new List<PendingFoundation>();
    private static Terrain[] activeTerrainsSnapshot;
    private static Terrain activeTerrainSnapshot;
    private static bool hasTerrainSnapshot;

    public static void Clear() {
      pending.Clear();
    }

    public static PropFoundationSpec ParseFoundation(JObject propJson) {
      if (propJson == null || !propJson.ContainsKey("Foundation")) return null;
      JToken token = propJson["Foundation"];
      if (token == null || token.Type != JTokenType.Object) return null;

      JObject obj = (JObject)token;
      string styleRaw = obj.ContainsKey("Style") && obj["Style"] != null ? obj["Style"].ToString() : null;
      PropFoundationStyle style = PropFoundationSpec.ParseStyle(styleRaw, PropFoundationStyle.None);
      if (style == PropFoundationStyle.None) return null;

      string shapeRaw = obj.ContainsKey("Shape") && obj["Shape"] != null ? obj["Shape"].ToString() : null;
      PropFoundationShape shape = PropFoundationSpec.ParseShape(shapeRaw, PropFoundationShape.Box);

      float margin = PropFoundationSpec.DefaultMargin;
      if (obj.ContainsKey("Margin") && obj["Margin"] != null && obj["Margin"].Type != JTokenType.Null) {
        JToken marginToken = obj["Margin"];
        if (marginToken.Type == JTokenType.Float || marginToken.Type == JTokenType.Integer) {
          margin = PropFoundationSpec.ClampMargin(marginToken.Value<float>());
        } else if (float.TryParse(marginToken.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsedMargin)) {
          margin = PropFoundationSpec.ClampMargin(parsedMargin);
        }
      }

      return new PropFoundationSpec(style, shape, margin);
    }

    public static void Register(
      GameObject ownerGO,
      PropFoundationSpec spec,
      bool isCenterPivot,
      BuildingFactory deferredFadeBuildingFactory = null,
      PropLocalFootprint? presetFootprint = null) {
      if (ownerGO == null || spec == null || !spec.IsActive) return;

      pending.Add(new PendingFoundation {
        OwnerGO = ownerGO,
        Spec = spec,
        IsCenterPivot = isCenterPivot,
        PresetFootprint = presetFootprint,
        DeferredFadeBuildingFactory = deferredFadeBuildingFactory
      });
    }

    public static void FinaliseAll() {
      if (pending.Count == 0) return;

      activeTerrainsSnapshot = Terrain.activeTerrains;
      activeTerrainSnapshot = Terrain.activeTerrain;
      hasTerrainSnapshot = true;

      try {
        for (int i = 0; i < pending.Count; i++) {
          PendingFoundation item = pending[i];
          MeshRenderer renderer = null;

          try {
            if (item.OwnerGO != null) {
              PropLocalFootprint fp;
              bool ok = item.PresetFootprint.HasValue
                ? (fp = item.PresetFootprint.Value).IsValid
                : PropFoundationMesh.TryMeasureLocalFootprint(item.OwnerGO, item.IsCenterPivot, out fp);

              if (ok) {
                renderer = PropFoundationMesh.BuildOrUpdateFoundation(
                  item.OwnerGO,
                  fp,
                  item.Spec,
                  TrySampleTerrainHeight,
                  PropFactory.ResolveFoundationMaterial,
                  PropFactory.GetPlaceholderMaterial(),
                  msg => Main.Logger.LogWarning(msg));
              } else {
                Main.Logger.LogWarning($"[PropFoundationManager.FinaliseAll] Could not measure footprint for '{item.OwnerGO.name}'; skipping foundation.");
              }
            }

            if (item.DeferredFadeBuildingFactory != null && item.OwnerGO != null) {
              item.DeferredFadeBuildingFactory.AddToCameraFadeGroup(renderer);
            }
          } catch (Exception ex) {
            Main.Logger.LogError($"[PropFoundationManager.FinaliseAll] Failed building foundation for '{item.OwnerGO?.name}': {ex.Message}");
          }
        }
      } finally {
        pending.Clear();
        activeTerrainsSnapshot = null;
        activeTerrainSnapshot = null;
        hasTerrainSnapshot = false;
      }
    }

    public static bool TrySampleTerrainHeight(float worldX, float worldZ, out float worldY) {
      Terrain[] terrains = hasTerrainSnapshot ? activeTerrainsSnapshot : Terrain.activeTerrains;
      if (terrains != null && terrains.Length > 0) {
        for (int i = 0; i < terrains.Length; i++) {
          Terrain t = terrains[i];
          if (TrySampleSingleTerrain(t, worldX, worldZ, out worldY)) return true;
        }
      }

      Terrain activeTerrain = hasTerrainSnapshot ? activeTerrainSnapshot : Terrain.activeTerrain;
      if (TrySampleSingleTerrain(activeTerrain, worldX, worldZ, out worldY)) return true;

      worldY = 0f;
      return false;
    }

    private static bool TrySampleSingleTerrain(Terrain t, float worldX, float worldZ, out float worldY) {
      worldY = 0f;
      if (t == null || t.terrainData == null) return false;

      Vector3 pos = t.transform.position;
      Vector3 size = t.terrainData.size;
      if (size.x <= 0f || size.z <= 0f) return false;

      float u = (worldX - pos.x) / size.x;
      float v = (worldZ - pos.z) / size.z;
      if (u < 0f || u > 1f || v < 0f || v > 1f) return false;

      worldY = pos.y + t.terrainData.GetInterpolatedHeight(u, v);
      return !float.IsNaN(worldY) && !float.IsInfinity(worldY);
    }
  }
}
