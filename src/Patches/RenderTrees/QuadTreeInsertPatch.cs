using Harmony;
using UnityEngine;
using BattleTech.Rendering.Trees;
using MissionControl.EncounterFactories;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(QuadTree), "Insert")]
  public static class QuadTreeInsertPatch {
    public static bool Prefix(Vector3 pos) {
      if (PropTreeExclusionManager.IsExcluded(pos.x, pos.z)) {
        return false;
      }
      return true;
    }
  }
}
