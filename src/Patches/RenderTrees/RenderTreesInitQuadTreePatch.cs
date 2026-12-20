using Harmony;
using BattleTech.Rendering.Trees;
using MissionControl.EncounterFactories;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(RenderTrees), "InitQuadTree")]
  public static class RenderTreesInitQuadTreePatch {
    public static void Prefix(RenderTrees __instance) {
      PropTreeExclusionManager.OnInitQuadTreePrefix(__instance);
    }

    public static void Postfix(RenderTrees __instance) {
      PropTreeExclusionManager.OnInitQuadTreePostfix(__instance);
    }
  }
}
