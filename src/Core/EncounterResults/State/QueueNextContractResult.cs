using BattleTech;

using MissionControl.SaveSupport;

namespace MissionControl.Result {
  /// <summary>
  /// Queues a follow-up contract override to launch immediately in the current star system once this
  /// contract finishes, with optional immediate consecutive-drop handoff (no Lance Configuration or
  /// repair/training popups between stages).
  /// </summary>
  public class QueueNextContractResult : EncounterResult {
    public string ContractOverrideId { get; set; }
    public string TargetFaction { get; set; }
    public string EmployerFaction { get; set; }
    public string TargetAllyFaction { get; set; }
    public string EmployerAllyFaction { get; set; }
    public string NeutralToAllFaction { get; set; }
    public string HostileToAllFaction { get; set; }
    public bool IgnoreBiomes { get; set; } = true;
    public bool ImmediateConsecutiveDrop { get; set; } = true;
    public bool OnlyOnVictory { get; set; } = true;
    public bool InheritDifficulty { get; set; } = true;
    public int DifficultyOffset { get; set; } = 0;

    public override void Trigger(MessageCenterMessage inMessage, string triggeringName) {
      if (string.IsNullOrEmpty(ContractOverrideId)) {
        Main.Logger.LogError("[QueueNextContractResult] ContractOverrideId is empty. Skipping.");
        return;
      }

      CombatGameState combat = UnityGameInstance.BattleTechGame?.Combat;
      Contract activeContract = combat?.ActiveContract;
      if (activeContract == null || activeContract.Simulated) {
        Main.LogDebug("[QueueNextContractResult] No live non-simulated ActiveContract; skipping.");
        return;
      }

      if (UnityGameInstance.BattleTechGame?.Simulation == null) {
        Main.LogDebug("[QueueNextContractResult] Not in SimGame (e.g. Skirmish); skipping.");
        return;
      }

      QueuedNextContractRequest request = new QueuedNextContractRequest {
        ContractOverrideId = ContractOverrideId.Trim(),
        TargetFaction = TargetFaction?.Trim() ?? "",
        EmployerFaction = EmployerFaction?.Trim() ?? "",
        TargetAllyFaction = TargetAllyFaction?.Trim() ?? "",
        EmployerAllyFaction = EmployerAllyFaction?.Trim() ?? "",
        NeutralToAllFaction = NeutralToAllFaction?.Trim() ?? "",
        HostileToAllFaction = HostileToAllFaction?.Trim() ?? "",
        IgnoreBiomes = IgnoreBiomes,
        ImmediateConsecutiveDrop = ImmediateConsecutiveDrop,
        OnlyOnVictory = OnlyOnVictory,
        InheritDifficulty = InheritDifficulty,
        DifficultyOffset = DifficultyOffset
      };

      NextContractPersistence.QueuePendingFromCombat(activeContract, request);
    }
  }
}
