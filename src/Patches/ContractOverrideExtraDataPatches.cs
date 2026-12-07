using Harmony;

using BattleTech.Framework;

using MissionControl.Data;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(ContractOverride), "FromJSON")]
  public static class ContractOverrideFromJsonExtraDataPatch {
    public static void Postfix(ContractOverride __instance, string json) {
      ContractOverrideDataStore.CaptureFromJson(__instance, json);
    }
  }

  [HarmonyPatch(typeof(ContractOverride), "FromJSONFull")]
  public static class ContractOverrideFromJsonFullExtraDataPatch {
    public static void Postfix(ContractOverride __instance, string json) {
      ContractOverrideDataStore.CaptureFromJson(__instance, json);
    }
  }

  [HarmonyPatch(typeof(ContractOverride), "Copy")]
  public static class ContractOverrideCopyExtraDataPatch {
    public static void Postfix(ContractOverride __instance, ContractOverride __result) {
      ContractOverrideDataStore.CopyData(__instance, __result);
    }
  }
}
