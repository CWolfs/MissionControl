using System;
using System.Collections.Generic;

using Harmony;

using UnityEngine;

using BattleTech;
using BattleTech.Rendering.UI;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(ElementManager), "RefreshCommandBufferInt")]
  public static class ElementManagerRefreshCommandBufferPatch {
    private static readonly HashSet<long> loggedStaleEntries = new HashSet<long>();

    public static void ResetDiagnostics() {
      loggedStaleEntries.Clear();
    }

    public static void Prefix(ElementManager __instance) {
      if (__instance == null) return;

      List<UICreep> creeps = __instance.creepContainer;
      if (creeps != null) {
        for (int i = creeps.Count - 1; i >= 0; i--) {
          UICreep creep = creeps[i];
          if (creep == null) {
            creeps.RemoveAt(i);
            continue;
          }

          List<UICreep.RenderCacheObject> cache = creep.renderCache;
          if (cache == null || cache.Count == 0) continue;

          bool hasStaleEntry = false;
          for (int j = 0; j < cache.Count; j++) {
            UICreep.RenderCacheObject entry = cache[j];
            if (entry == null || entry.material == null) {
              hasStaleEntry = true;
              LogStaleCreepEntryOnce(creep, entry);
            }
          }

          if (!hasStaleEntry) continue;

          try {
            creep.RefreshCache();
          } catch (Exception e) {
            Main.Logger.LogWarning($"[ElementManagerRefreshCommandBufferPatch] Failed to refresh UICreep cache on '{GetHierarchyPath(creep.transform)}': {e.Message}");
          }

          // Guarantee no null/destroyed material reaches CommandBuffer.DrawRenderer even if RefreshCache could not rebuild it.
          List<UICreep.RenderCacheObject> refreshedCache = creep.renderCache;
          if (refreshedCache != null) {
            for (int j = refreshedCache.Count - 1; j >= 0; j--) {
              UICreep.RenderCacheObject entry = refreshedCache[j];
              if (entry == null || entry.renderer == null || entry.material == null) {
                refreshedCache.RemoveAt(j);
              }
            }
          }
        }
      }

      List<UISweep> sweeps = __instance.sweepContainer;
      if (sweeps != null) {
        for (int i = sweeps.Count - 1; i >= 0; i--) {
          UISweep sweep = sweeps[i];
          if (sweep == null || sweep.sweepRenderer == null) {
            sweeps.RemoveAt(i);
            continue;
          }

          if (sweep.sweepRenderer.enabled && sweep.sweepRenderer.sharedMaterial == null) {
            long key = ((long)sweep.GetInstanceID() << 32) ^ (uint)sweep.sweepRenderer.GetInstanceID();
            if (loggedStaleEntries.Add(key)) {
              Main.Logger.LogWarning($"[ElementManagerRefreshCommandBufferPatch] Removing UISweep with null sharedMaterial on '{GetHierarchyPath(sweep.transform)}' (scene='{sweep.gameObject.scene.name}').");
            }
            sweeps.RemoveAt(i);
          }
        }
      }
    }

    private static void LogStaleCreepEntryOnce(UICreep creep, UICreep.RenderCacheObject entry) {
      int creepId = creep.GetInstanceID();
      int rendererId = (entry != null && entry.renderer != null) ? entry.renderer.GetInstanceID() : 0;
      long key = ((long)creepId << 32) ^ (uint)rendererId;
      if (!loggedStaleEntries.Add(key)) return;

      string ownerPath = GetHierarchyPath(creep.transform);
      string sceneName = creep.gameObject.scene.name;
      string rendererPath = (entry != null && entry.renderer != null) ? GetHierarchyPath(entry.renderer.transform) : "<null>";
      Material liveMat = (entry != null && entry.renderer != null) ? entry.renderer.sharedMaterial : null;
      string liveMatDesc = liveMat != null ? $"{liveMat.name} (id={liveMat.GetInstanceID()})" : "<null>";
      int pass = entry != null ? entry.pass : -1;
      int numSubmesh = entry != null ? entry.numSubmesh : -1;

      string mechInfo = "";
      MechRepresentation mechRep = creep.GetComponent<MechRepresentation>() ?? creep.GetComponentInParent<MechRepresentation>();
      if (mechRep?.parentMech != null) {
        mechInfo = $", mech='{mechRep.parentMech.DisplayName}' (def='{mechRep.parentMech.MechDef?.Description?.Id}', guid='{mechRep.parentMech.MechDef?.GUID}')";
      }

      Main.Logger.LogWarning(
        $"[ElementManagerRefreshCommandBufferPatch] Stale/null UICreep cached material detected - refreshing cache. " +
        $"owner='{ownerPath}', scene='{sceneName}'{mechInfo}, renderer='{rendererPath}', liveSharedMaterial='{liveMatDesc}', pass={pass}, numSubmesh={numSubmesh}"
      );
    }

    private static string GetHierarchyPath(Transform t) {
      if (t == null) return "<null>";
      string path = t.name;
      Transform current = t.parent;
      int depth = 0;
      while (current != null && depth < 12) {
        path = current.name + "/" + path;
        current = current.parent;
        depth++;
      }
      return path;
    }
  }
}
