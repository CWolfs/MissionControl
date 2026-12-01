using Harmony;

using BattleTech;

using MissionControl.Result;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(EncounterLayerParent), "InitFromSavePassTwo")]
  public class EncounterLayerParentInitFromSavePassTwoPatch {
    static void Postfix() {
      SaveSupport.CombatStatePersistence.RestoreDelays(UnityGameInstance.BattleTechGame.Simulation);
      if (TeamRelationshipRefreshHelper.HasActiveRelationshipOverrides()) {
        TeamRelationshipRefreshHelper.RefreshAfterRelationshipChange(UnityGameInstance.BattleTechGame?.Combat);
      }
    }
  }
}
