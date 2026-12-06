using Harmony;

using BattleTech;
using BattleTech.Data;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(SimGameState), "HasValidMaps")]
  public class SimGameStateHasValidMapsPatch {
    static void Postfix(SimGameState __instance, StarSystem system, WeightedList<MapAndEncounters> contractMaps) {
      MissionControl.Instance.System = system;
      MissionControl.Instance.PlayableMaps = contractMaps;
    }
  }
}