using System;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;

using MissionControl.Data;

using Newtonsoft.Json;

namespace MissionControl.SaveSupport {
  public class QueuedNextContractRequest {
    public string SourceContractKey { get; set; }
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
  }

  public static class NextContractPersistence {
    private const string GAME_LOGIC_DATA_KEY = "MC_QueuedNextContract";

    // Pending request queued during active combat; discarded on combat teardown (Restart Mission / Load Save)
    // unless promoted by SimGameState.OnCompleteContract first.
    private static QueuedNextContractRequest pendingRequest = null;

    // Request accepted by SimGameState.OnCompleteContract and scoped to its exact SimGameState and Contract instance.
    private static QueuedNextContractRequest acceptedRequest = null;
    private static SimGameState acceptedSimGame = null;
    private static Contract acceptedSourceContract = null;
    private static bool addedTagOnAccept = false;

    public static void QueuePendingFromCombat(Contract sourceContract, QueuedNextContractRequest request) {
      if (sourceContract == null || request == null || string.IsNullOrEmpty(request.ContractOverrideId)) return;

      request.SourceContractKey = LastLancePersistence.GetContractKey(sourceContract);
      pendingRequest = request;

      try {
        MissionControl.Instance.SetGameLogicData(GAME_LOGIC_DATA_KEY, JsonConvert.SerializeObject(request));
      } catch (Exception e) {
        Main.Logger.LogWarning($"[NextContractPersistence.QueuePendingFromCombat] Could not persist queued contract to mid-combat save data: {e.Message}");
      }

      Main.Logger.Log($"[NextContractPersistence] Queued follow-up contract '{request.ContractOverrideId}' from '{request.SourceContractKey}' (ImmediateConsecutiveDrop={request.ImmediateConsecutiveDrop}, OnlyOnVictory={request.OnlyOnVictory}).");
    }

    public static void PromotePendingForAcceptedContract(Contract completedContract, SimGameState simGame) {
      // Any new accepted contract replaces any stale unconsumed accepted state from an abandoned transition.
      ClearAccepted();

      if (completedContract == null || simGame == null || completedContract.Simulated) return;

      QueuedNextContractRequest candidate = pendingRequest;
      if (candidate == null) {
        string persisted = MissionControl.Instance.GetGameLogicData(GAME_LOGIC_DATA_KEY);
        if (!string.IsNullOrEmpty(persisted)) {
          try {
            candidate = JsonConvert.DeserializeObject<QueuedNextContractRequest>(persisted);
          } catch (Exception e) {
            Main.Logger.LogWarning($"[NextContractPersistence.PromotePendingForAcceptedContract] Could not deserialise mid-combat queued contract: {e.Message}");
          }
        }
      }

      if (candidate == null) return;

      string resolvedKey = LastLancePersistence.GetContractKey(completedContract);
      if (!string.Equals(candidate.SourceContractKey, resolvedKey, StringComparison.Ordinal)) {
        DiscardPending();
        return;
      }

      if (candidate.OnlyOnVictory && completedContract.State != Contract.ContractState.Complete) {
        Main.Logger.Log($"[NextContractPersistence] Skipping queued follow-up '{candidate.ContractOverrideId}' because '{resolvedKey}' ended in state '{completedContract.State}' (OnlyOnVictory=true).");
        DiscardPending();
        return;
      }

      acceptedRequest = candidate;
      acceptedSimGame = simGame;
      acceptedSourceContract = completedContract;
      pendingRequest = null;

      if (acceptedRequest.ImmediateConsecutiveDrop && simGame.CompanyTags != null) {
        bool alreadyHadTag = simGame.CompanyTags.Contains(LastLancePersistence.CONSECUTIVE_DROP_TAG);
        simGame.CompanyTags.Add(LastLancePersistence.CONSECUTIVE_DROP_TAG);
        addedTagOnAccept = !alreadyHadTag;
        LastLancePersistence.SetExpectedConsecutiveContractId(simGame, acceptedRequest.ContractOverrideId);
        Main.LogDebug($"[NextContractPersistence] Armed '{LastLancePersistence.CONSECUTIVE_DROP_TAG}' for accepted follow-up '{acceptedRequest.ContractOverrideId}'.");
      }
    }

    public static void LaunchAcceptedForResolvedContract(Contract completedContract, SimGameState simGame) {
      if (completedContract == null || simGame == null || acceptedRequest == null) return;

      QueuedNextContractRequest request = acceptedRequest;
      SimGameState expectedSim = acceptedSimGame;
      Contract expectedContract = acceptedSourceContract;
      bool ownsTag = addedTagOnAccept;
      ClearAccepted();

      if (!ReferenceEquals(simGame, expectedSim) || !ReferenceEquals(completedContract, expectedContract)) {
        Main.Logger.LogWarning($"[NextContractPersistence] Discarding stale accepted follow-up '{request.ContractOverrideId}' from a different SimGame or Contract instance.");
        return;
      }

      if (request.OnlyOnVictory && completedContract.State != Contract.ContractState.Complete) {
        ReleaseOwnedConsecutiveDropHandOff(simGame, request, ownsTag);
        return;
      }

      if (simGame.PendingMilestoneContract != null) {
        Main.Logger.LogWarning($"[NextContractPersistence] PendingMilestoneContract is already set; skipping follow-up '{request.ContractOverrideId}'.");
        ReleaseOwnedConsecutiveDropHandOff(simGame, request, ownsTag);
        return;
      }

      Contract nextContract = null;
      try {
        nextContract = GenerateImmediateFollowUpContract(simGame, completedContract, request);
      } catch (Exception e) {
        Main.Logger.LogError($"[NextContractPersistence] Exception while generating follow-up contract '{request.ContractOverrideId}': {e}");
      }

      if (nextContract == null) {
        Main.Logger.LogError($"[NextContractPersistence] Failed to generate follow-up contract '{request.ContractOverrideId}'.");
        ReleaseOwnedConsecutiveDropHandOff(simGame, request, ownsTag);
        return;
      }

      Main.Logger.Log($"[NextContractPersistence] Queueing immediate follow-up contract '{request.ContractOverrideId}' (difficulty {nextContract.Difficulty}) in '{simGame.CurSystem?.ID}'.");
      if (request.ImmediateConsecutiveDrop && simGame.CompanyTags != null) {
        simGame.CompanyTags.Add(LastLancePersistence.CONSECUTIVE_DROP_TAG);
        LastLancePersistence.SetExpectedConsecutiveContractId(simGame, request.ContractOverrideId);
      }

      // Because SimGameState.CompletedContract is non-null during ResolveCompleteContract,
      // vanilla ForceTakeContract stores nextContract in PendingMilestoneContract, skips returning
      // to DropshipLocation.SHIP, and launches it immediately on the next eligible SimGameState.Update() tick.
      simGame.ForceTakeContract(nextContract, breadcrumb: false);
    }

    public static void DiscardPending() {
      pendingRequest = null;
    }

    public static void ClearAll() {
      pendingRequest = null;
      ClearAccepted();
    }

    private static void ClearAccepted() {
      acceptedRequest = null;
      acceptedSimGame = null;
      acceptedSourceContract = null;
      addedTagOnAccept = false;
    }

    private static void ReleaseOwnedConsecutiveDropHandOff(SimGameState simGame, QueuedNextContractRequest request, bool ownsTag) {
      if (simGame == null || request == null || !request.ImmediateConsecutiveDrop) return;
      string expectedId = LastLancePersistence.GetExpectedConsecutiveContractId(simGame);
      if (string.Equals(expectedId, request.ContractOverrideId, StringComparison.Ordinal)) {
        LastLancePersistence.ClearExpectedConsecutiveContractId(simGame);
      }
      if (ownsTag) {
        LastLancePersistence.ClearConsecutiveDropTag(simGame);
      }
    }

    private static Contract GenerateImmediateFollowUpContract(SimGameState simGame, Contract completedContract, QueuedNextContractRequest request) {
      BattleTech.Data.DataManager btDataManager = UnityGameInstance.BattleTechGame?.DataManager;
      if (btDataManager == null || simGame.CurSystem == null) return null;

      if (!btDataManager.ContractOverrides.TryGet(request.ContractOverrideId, out ContractOverride rawOverride) || rawOverride == null) {
        Main.Logger.LogError($"[NextContractPersistence] No ContractOverride found with ID '{request.ContractOverrideId}'.");
        return null;
      }
      ContractOverride contractOverride = rawOverride.Copy();

      ContractTypeValue contractTypeValue = contractOverride.ContractTypeValue;
      StarSystem starSystem = simGame.CurSystem;
      List<Biome.BIOMESKIN> supportedBiomes = starSystem.Def?.SupportedBiomes ?? new List<Biome.BIOMESKIN>();

      FactionValue targetFaction = ResolveFaction(request.TargetFaction, completedContract.GetTeamFaction(TeamUtils.TARGET_TEAM_ID));
      FactionValue employerFaction = ResolveFaction(request.EmployerFaction, completedContract.GetTeamFaction(TeamUtils.EMPLOYER_TEAM_ID));
      FactionValue targetAllyFaction = ResolveFaction(request.TargetAllyFaction, completedContract.GetTeamFaction(TeamUtils.TARGETS_ALLY_TEAM_ID));
      FactionValue employerAllyFaction = ResolveFaction(request.EmployerAllyFaction, completedContract.GetTeamFaction(TeamUtils.EMPLOYER_ALLY_TEAM_ID));
      FactionValue neutralToAllFaction = ResolveFaction(request.NeutralToAllFaction, completedContract.GetTeamFaction(TeamUtils.NEUTRAL_TO_ALL_TEAM_ID));
      FactionValue hostileToAllFaction = ResolveFaction(request.HostileToAllFaction, completedContract.GetTeamFaction(TeamUtils.HOSTILE_TO_ALL_TEAM_ID));

      if (targetFaction == null || targetFaction.IsInvalidUnset || employerFaction == null || employerFaction.IsInvalidUnset) {
        Main.Logger.LogError($"[NextContractPersistence] Invalid Target or Employer faction while generating '{request.ContractOverrideId}'.");
        return null;
      }

      if (targetAllyFaction == null || targetAllyFaction.IsInvalidUnset) targetAllyFaction = targetFaction;
      if (employerAllyFaction == null || employerAllyFaction.IsInvalidUnset) employerAllyFaction = employerFaction;
      if (neutralToAllFaction == null) neutralToAllFaction = FactionEnumeration.GetInvalidUnsetFactionValue();
      if (hostileToAllFaction == null) hostileToAllFaction = FactionEnumeration.GetInvalidUnsetFactionValue();

      List<MapAndEncounters> allPlayableMaps = MetadataDatabase.Instance.GetReleasedMapsAndEncountersByContractTypeAndOwnership(
        contractTypeValue.ID,
        includeUnpublishedContractTypes: false
      );

      List<MapAndEncounters> playableMaps = new List<MapAndEncounters>();
      if (allPlayableMaps != null) {
        for (int i = 0; i < allPlayableMaps.Count; i++) {
          MapAndEncounters entry = allPlayableMaps[i];
          if (entry?.Map == null) continue;
          if (!request.IgnoreBiomes && supportedBiomes.Count > 0 && !supportedBiomes.Contains(entry.Map.BiomeSkinEntry.BiomeSkin)) {
            continue;
          }
          playableMaps.Add(entry);
        }
      }

      if (playableMaps.Count == 0) {
        Main.Logger.LogError($"[NextContractPersistence] No playable maps found for contract type '{contractTypeValue.Name}' (IgnoreBiomes={request.IgnoreBiomes}).");
        return null;
      }

      MapAndEncounters selectedMap = playableMaps[simGame.NetworkRandom.Int(0, playableMaps.Count)];
      List<EncounterLayer_MDD> matchingEncounters = new List<EncounterLayer_MDD>();
      foreach (EncounterLayer_MDD layer in selectedMap.Encounters) {
        if (layer.ContractTypeRow.ContractTypeID == contractTypeValue.ID) {
          matchingEncounters.Add(layer);
        }
      }

      if (matchingEncounters.Count == 0) {
        Main.Logger.LogError($"[NextContractPersistence] Map '{selectedMap.Map.MapName}' has no encounters matching contract type '{contractTypeValue.Name}'.");
        return null;
      }

      string encounterLayerGuid = matchingEncounters[simGame.NetworkRandom.Int(0, matchingEncounters.Count)].EncounterLayerGUID;
      GameContext gameContext = new GameContext(simGame.Context);
      gameContext.SetObject(GameContextObjectTagEnum.TargetStarSystem, starSystem);

      int inheritedDifficulty = completedContract.Difficulty > 0
        ? completedContract.Difficulty
        : (completedContract.Override != null && completedContract.Override.finalDifficulty > 0
          ? completedContract.Override.finalDifficulty
          : 0);

      int baseDifficulty = (request.InheritDifficulty && inheritedDifficulty > 0)
        ? inheritedDifficulty
        : (contractOverride.difficulty > 0 ? contractOverride.difficulty : 1);
      int difficulty = Math.Max(1, baseDifficulty + request.DifficultyOffset);

      Contract nextContract = new Contract(
        selectedMap.Map.MapName,
        selectedMap.Map.MapPath,
        encounterLayerGuid,
        contractTypeValue,
        UnityGameInstance.BattleTechGame,
        contractOverride,
        gameContext,
        fromSim: true,
        difficulty
      );
      nextContract.SetFinalDifficulty(difficulty);

      simGame.PrepContract(
        nextContract,
        employerFaction,
        employerAllyFaction,
        targetFaction,
        targetAllyFaction,
        neutralToAllFaction,
        hostileToAllFaction,
        selectedMap.Map.BiomeSkinEntry.BiomeSkin,
        nextContract.Override.travelSeed,
        starSystem
      );

      return nextContract;
    }

    private static FactionValue ResolveFaction(string factionName, FactionValue inheritedFallback) {
      if (!string.IsNullOrEmpty(factionName)) {
        FactionValue parsed = FactionEnumeration.GetFactionByName(factionName.Trim());
        if (parsed != null && !parsed.IsInvalidUnset) return parsed;
        Main.Logger.LogWarning($"[NextContractPersistence] Unknown faction '{factionName}'; falling back to inherited faction.");
      }

      return inheritedFallback ?? FactionEnumeration.GetInvalidUnsetFactionValue();
    }
  }
}
