using System;
using System.Collections.Generic;

using BattleTech;

using HBS.Collections;

using MissionControl.Utils;

using UnityEngine;

namespace MissionControl.Result {
  public enum MoveRegionTargetType {
    EncounterTags,
    Team
  }

  public enum MoveRegionSelectionMode {
    Random,
    ClosestToRegion,
    FurthestFromRegion,
    Centroid
  }

  public class MoveRegionToUnitResult : EncounterResult {
    public string RegionGuid { get; set; } = "";
    public MoveRegionTargetType TargetType { get; set; } = MoveRegionTargetType.EncounterTags;
    public string[] TargetTags { get; set; } = Array.Empty<string>();
    public bool MustMatchAllTags { get; set; } = true;
    public string Team { get; set; } = "Player1";
    public MoveRegionSelectionMode SelectionMode { get; set; } = MoveRegionSelectionMode.Random;
    public bool AliveOnly { get; set; } = true;
    public float OffsetRadius { get; set; } = 0f;

    public override void Trigger(MessageCenterMessage inMessage, string triggeringName) {
      CombatGameState combat = UnityGameInstance.BattleTechGame?.Combat;
      if (combat == null || combat.ItemRegistry == null) {
        Main.Logger.LogError("[MoveRegionToUnitResult] Combat state is not ready. Skipping.");
        return;
      }

      if (string.IsNullOrEmpty(RegionGuid)) {
        Main.Logger.LogError("[MoveRegionToUnitResult] No RegionGuid configured. Skipping.");
        return;
      }

      RegionGameLogic region = combat.ItemRegistry.GetItemByGUID<RegionGameLogic>(RegionGuid);
      if (region == null) {
        Main.Logger.LogError($"[MoveRegionToUnitResult] Could not find Region with GUID '{RegionGuid}'. Skipping.");
        return;
      }

      List<AbstractActor> candidates = CollectCandidateActors(combat);
      if (candidates.Count == 0) {
        Main.Logger.LogWarning($"[MoveRegionToUnitResult] No matching units found for Region '{region.name}' ({RegionGuid}). Keeping current position.");
        return;
      }

      Vector3 targetPos = SelectTargetPosition(combat, region, candidates);

      if (OffsetRadius > 0f) {
        float angle = UnityEngine.Random.Range(0f, 360f) * Mathf.Deg2Rad;
        float distance = UnityEngine.Random.Range(0f, OffsetRadius);
        targetPos.x += Mathf.Cos(angle) * distance;
        targetPos.z += Mathf.Sin(angle) * distance;
      }

      Main.LogDebug($"[MoveRegionToUnitResult] Moving Region '{region.name}' ({RegionGuid}) to ({targetPos.x:F1}, {targetPos.z:F1}) using {TargetType}/{SelectionMode} ({candidates.Count} candidate(s)).");
      region.RepositionTo(targetPos, updateActors: true, persistTag: true);
    }

    private List<AbstractActor> CollectCandidateActors(CombatGameState combat) {
      List<AbstractActor> candidates = new List<AbstractActor>();
      if (combat.AllActors == null) return candidates;

      if (TargetType == MoveRegionTargetType.Team) {
        string trimmedTeam = Team?.Trim();
        bool anyTeam = string.IsNullOrEmpty(trimmedTeam) || string.Equals(trimmedTeam, "Any", StringComparison.OrdinalIgnoreCase);
        string requiredTeamGuid = anyTeam ? null : TeamUtils.GetTeamGuid(trimmedTeam);

        if (!anyTeam && string.IsNullOrEmpty(requiredTeamGuid)) {
          Main.Logger.LogWarning($"[MoveRegionToUnitResult] Unknown team '{Team}'.");
          return candidates;
        }

        for (int i = 0; i < combat.AllActors.Count; i++) {
          AbstractActor actor = combat.AllActors[i];
          if (actor == null) continue;
          if (AliveOnly && actor.IsDead) continue;
          if (!anyTeam && !string.Equals(actor.TeamId, requiredTeamGuid, StringComparison.OrdinalIgnoreCase)) continue;
          candidates.Add(actor);
        }

        return candidates;
      }

      List<string> validTags = new List<string>();
      if (TargetTags != null) {
        for (int i = 0; i < TargetTags.Length; i++) {
          string tag = TargetTags[i]?.Trim();
          if (!string.IsNullOrEmpty(tag)) validTags.Add(tag);
        }
      }

      if (validTags.Count == 0) {
        Main.Logger.LogWarning("[MoveRegionToUnitResult] No valid TargetTags specified.");
        return candidates;
      }

      TagSet requiredTagSet = new TagSet(validTags.ToArray());

      for (int i = 0; i < combat.AllActors.Count; i++) {
        AbstractActor actor = combat.AllActors[i];
        if (actor == null || actor.EncounterTags == null) continue;
        if (AliveOnly && actor.IsDead) continue;

        bool matched = MustMatchAllTags
          ? actor.EncounterTags.ContainsAll(requiredTagSet)
          : actor.EncounterTags.ContainsAny(requiredTagSet);

        if (matched) {
          candidates.Add(actor);
        }
      }

      return candidates;
    }

    private Vector3 SelectTargetPosition(CombatGameState combat, RegionGameLogic region, List<AbstractActor> candidates) {
      switch (SelectionMode) {
        case MoveRegionSelectionMode.Centroid: {
          Vector3 sum = Vector3.zero;
          for (int i = 0; i < candidates.Count; i++) {
            sum += candidates[i].CurrentPosition;
          }
          return sum / candidates.Count;
        }
        case MoveRegionSelectionMode.ClosestToRegion: {
          Vector3 origin = region.Position;
          AbstractActor best = candidates[0];
          float bestDistSq = HorizontalDistSq(origin, best.CurrentPosition);
          for (int i = 1; i < candidates.Count; i++) {
            float dSq = HorizontalDistSq(origin, candidates[i].CurrentPosition);
            if (dSq < bestDistSq) {
              bestDistSq = dSq;
              best = candidates[i];
            }
          }
          return best.CurrentPosition;
        }
        case MoveRegionSelectionMode.FurthestFromRegion: {
          Vector3 origin = region.Position;
          AbstractActor best = candidates[0];
          float bestDistSq = HorizontalDistSq(origin, best.CurrentPosition);
          for (int i = 1; i < candidates.Count; i++) {
            float dSq = HorizontalDistSq(origin, candidates[i].CurrentPosition);
            if (dSq > bestDistSq) {
              bestDistSq = dSq;
              best = candidates[i];
            }
          }
          return best.CurrentPosition;
        }
        case MoveRegionSelectionMode.Random:
        default: {
          int index = RandomUtils.GetCombatSafeRandomIndex(combat, candidates.Count);
          return candidates[index].CurrentPosition;
        }
      }
    }

    private static float HorizontalDistSq(Vector3 a, Vector3 b) {
      float dx = a.x - b.x;
      float dz = a.z - b.z;
      return (dx * dx) + (dz * dz);
    }
  }
}
