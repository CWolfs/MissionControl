using Harmony;

using BattleTech;

using MissionControl.SaveSupport;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(Contract), "CompleteContract")]
  public static class ContractCompleteContractPatch {
    public static void Prefix(Contract __instance) {
      if (__instance == null || __instance.State != Contract.ContractState.InProgress || __instance.Simulated) return;

      SimGameState simGame = UnityGameInstance.BattleTechGame?.Simulation;
      if (simGame == null) return;

      // Buffer the live combat state of all local-player mechs before combat tears down.
      // It is only promoted into CompanyStats when SimGameState.ResolveCompleteContract commits
      // the contract, so "Restart Mission" on a failed Stage 2 never overwrites Stage 1's snapshot.
      LastLancePersistence.CapturePendingFromCombat(__instance, simGame);
    }
  }

  [HarmonyPatch(typeof(SimGameState), "OnCompleteContract")]
  public static class SimGameStateOnCompleteContractCarryOverPatch {
    public static void Prefix(SimGameState __instance, Contract contract) {
      if (__instance == null || contract == null || contract.Simulated) return;

      // AAR_SalvageScreen.OnCompleted calls OnCompleteContract(contract) immediately BEFORE ClearCombat()
      // (which tears down MissionControl and discards unaccepted pending buffers). Promote the matching
      // buffered snapshot here so it survives combat teardown, while Restart Mission / Load Save (which
      // never invoke OnCompleteContract) still discard the pending buffer cleanly.
      LastLancePersistence.CommitPendingForAcceptedContract(contract, __instance);
      NextContractPersistence.PromotePendingForAcceptedContract(contract, __instance);
    }
  }

  [HarmonyPatch(typeof(SimGameState), "ResolveCompleteContract")]
  public static class SimGameStateResolveCompleteContractCarryOverPatch {
    public static void Prefix(SimGameState __instance) {
      if (__instance == null || __instance.CompletedContract == null || __instance.CompletedContract.ResultsResolved) return;

      LastLancePersistence.CommitPendingForResolvedContract(__instance.CompletedContract, __instance);
      NextContractPersistence.LaunchAcceptedForResolvedContract(__instance.CompletedContract, __instance);
    }
  }

  [HarmonyPatch(typeof(GameInstance), "ClearSimulation")]
  public static class GameInstanceClearSimulationCarryOverPatch {
    public static void Prefix() {
      LastLancePersistence.DiscardPendingSnapshot();
      NextContractPersistence.ClearAll();
    }
  }
}
