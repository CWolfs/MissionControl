using UnityEngine;
using System;
using System.Collections;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Designed;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public class SpawnLanceAnywhere : SpawnLanceLogic {
    private string lanceKey = "";
    private bool useOrientationTarget = false;
    private string orientationTargetKey = "";
    private GameObject lance;
    private GameObject orientationTarget;

    private WithinOrBeyondDistanceType distanceCheckType = WithinOrBeyondDistanceType.NONE;
    private float distanceCheck = 400f;
    private float mustBeWithinDistance = 400f;
    private float mustBeBeyondDistance = 400f;

    private bool clusterUnits = false;

    private int AttemptCountMax { get; set; } = 3;
    private int AttemptCount { get; set; } = 0;
    private int TotalAttemptMax { get; set; } = 9;
    private int TotalAttemptCount { get; set; } = 0;

    private bool inited = false;
    private bool hasOrientationTarget = false;
    private Vector3 validOrientationTargetPosition;

    public SpawnLanceAnywhere(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.orientationTargetKey = orientationTargetKey;
      this.clusterUnits = clusterUnits;
    }

    public SpawnLanceAnywhere(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, float mustBeBeyondDistance, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = WithinOrBeyondDistanceType.MUST_BE_BEYOND;
      this.distanceCheck = mustBeBeyondDistance;
      this.mustBeBeyondDistance = mustBeBeyondDistance;
      this.clusterUnits = clusterUnits;
    }

    public SpawnLanceAnywhere(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, float mustBeBeyondDistance, float mustBeWithinDistance, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = WithinOrBeyondDistanceType.BOTH;
      this.mustBeBeyondDistance = mustBeBeyondDistance;
      this.mustBeWithinDistance = mustBeWithinDistance;
      this.distanceCheck = mustBeBeyondDistance;
      this.clusterUnits = clusterUnits;
    }

    public override string TargetLanceKey => lanceKey;

    private void Init() {
      if (!inited) {
        if (orientationTarget != null) {
          Main.LogDebug($"[SpawnLanceAnywhere] Orientation target of '{orientationTarget.name}' at '{orientationTarget.transform.position}'. Resolving verified target hex.");
          validOrientationTargetPosition = ResolveVerifiedOrientationTargetPosition(orientationTarget, $"OrientationTarget.{orientationTarget.name}");
          hasOrientationTarget = true;
        } else {
          validOrientationTargetPosition = Vector3.zero;
          hasOrientationTarget = false;
        }
        inited = true;
      }
    }

    private bool TrySpawnFromNavigationPool() {
      if (distanceCheckType != WithinOrBeyondDistanceType.NONE && !hasOrientationTarget) {
        return false;
      }

      if (!ResolveLanceReachabilityTargets(lanceKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)) {
        return false;
      }

      List<Vector3> reachableHexes = new List<Vector3>(1024);
      if (!PathFinderManager.Instance.TryGetReachableHexes(primaryReachTarget, reachableHexes)) {
        return false;
      }

      float curBeyond = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) ? distanceCheck : mustBeBeyondDistance;
      float curWithin = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_WITHIN) ? distanceCheck : mustBeWithinDistance;
      List<Vector3> candidates = new List<Vector3>(256);
      List<Vector3> failedAnchors = new List<Vector3>(24);
      int probeBudget = 180;

      for (int widen = 0; widen < 8 && probeBudget > 0; widen++) {
        candidates.Clear();
        for (int i = 0; i < reachableHexes.Count; i++) {
          Vector3 hex = reachableHexes[i];
          if (MatchesDistance(hex, curBeyond, curWithin)) {
            candidates.Add(hex);
          }
        }

        if (candidates.Count > 0) {
          candidates.Shuffle();
          if (TrySelectAndPackFromAnchors(lance, candidates, 8, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, sharedFailedAnchors: failedAnchors)) {
            Main.Logger.Log("[SpawnLanceAnywhere] Lance spawn complete");
            return true;
          }
        }

        if (distanceCheckType == WithinOrBeyondDistanceType.NONE) break;
        curBeyond = Mathf.Max(10f, curBeyond - 50f);
        curWithin += 50f;
      }

      return false;
    }

    private bool MatchesDistance(Vector3 candidate, float beyondDist, float withinDist) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE) return true;
      if (!hasOrientationTarget) return false;
      float dist = candidate.DistanceFlat(validOrientationTargetPosition);
      switch (distanceCheckType) {
        case WithinOrBeyondDistanceType.MUST_BE_WITHIN:
          return dist <= withinDist;
        case WithinOrBeyondDistanceType.MUST_BE_BEYOND:
          return dist >= beyondDist;
        case WithinOrBeyondDistanceType.BOTH:
          return dist >= beyondDist && dist <= withinDist;
        default:
          return false;
      }
    }

    public override void Run(RunPayload payload) {
      if (!GetObjectReferences()) return;

      SaveSpawnPositions(lance);
      Main.Logger.Log($"[SpawnLanceAnywhere] Attemping for '{lance.name}'");

      Init();

      // Cluster units to make a tigher spread - makes hitting a successful spawn position generally easier
      if (clusterUnits) {
        Main.LogDebug($"[SpawnLanceAnywhere] Clustering lance '{lance.name}'");
        ClusterLanceMembers(lance);
        clusterUnits = false;
        Main.LogDebug($"[SpawnLanceAnywhere] Finished clustering lance '{lance.name}'");
      }

      SaveAttemptFormation(lance);

      if (TotalAttemptCount == 0 && TrySpawnFromNavigationPool()) {
        return;
      }

      if (TotalAttemptCount > TotalAttemptMax) {
        HandleFallback(payload, this.lanceKey, this.orientationTargetKey);
        return;
      }

      Vector3 newPosition = GetRandomPositionWithinBounds();
      if (!MatchesDistanceWithSlack(newPosition, 50f)) {
        Main.LogDebug("[SpawnLanceAnywhere] Pre-check position failed distance constraint. Selecting a new spawn.");
        CheckAttempts();
        Run(payload);
        return;
      }

      Vector3 pathfindTarget = IsLancePlayerLance(lanceKey) ? validOrientationTargetPosition : Vector3.zero;
      if (!TryGetClosestValidPathFindingHex(null, newPosition, $"NewSpawnPosition.{lance.name}", pathfindTarget, out newPosition, 2)) {
        Main.LogDebugWarning("[SpawnLanceAnywhere] Could not find valid spawn position. Selecting a new spawn.");
        CheckAttempts();
        Run(payload);
        return;
      }
      Main.LogDebug($"[SpawnLanceAnywhere] Attempting selection of random position in bounds. Selected position '{newPosition}'");

      if (IsDistanceSetupValid(newPosition)) {
        if (PathFinderManager.Instance.IsSpawnSessionActive
            && ResolveLanceReachabilityTargets(lanceKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)
            && TryPackLanceAroundAnchor(lance, newPosition, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget)) {
          Main.Logger.Log("[SpawnLanceAnywhere] Lance spawn complete");
          return;
        }

        lance.transform.position = newPosition;
        if (useOrientationTarget && orientationTarget != null) RotateToTarget(lance, orientationTarget);

        if (!AreLanceMemberSpawnsValid(lance, validOrientationTargetPosition)) {
          RestoreAttemptFormation(lance);
          CheckAttempts();
          Run(payload);
        } else {
          Main.Logger.Log("[SpawnLanceAnywhere] Lance spawn complete");
          CorrectLanceMemberSpawns(lance);
        }
      } else {
        Main.Logger.Log("[SpawnLanceAnywhere] Spawn is too close to the target. Selecting a new spawn.");
        RestoreAttemptFormation(lance);
        CheckAttempts();
        Run(payload);
      }
    }

    private bool MatchesDistanceWithSlack(Vector3 candidate, float slack) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE) return true;
      if (!hasOrientationTarget) return false;
      float dist = candidate.DistanceFlat(validOrientationTargetPosition);
      switch (distanceCheckType) {
        case WithinOrBeyondDistanceType.MUST_BE_WITHIN:
          return dist <= (distanceCheck + slack);
        case WithinOrBeyondDistanceType.MUST_BE_BEYOND:
          return dist >= Mathf.Max(0f, distanceCheck - slack);
        case WithinOrBeyondDistanceType.BOTH:
          return dist >= Mathf.Max(0f, mustBeBeyondDistance - slack) && dist <= (mustBeWithinDistance + slack);
        default:
          return false;
      }
    }


    public bool IsDistanceSetupValid(Vector3 newSpawnPosition) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE) return true;
      if (!hasOrientationTarget) return false;

      switch (distanceCheckType) {
        case WithinOrBeyondDistanceType.NONE: return true;
        case WithinOrBeyondDistanceType.MUST_BE_WITHIN: {
          return IsWithinBoundedDistanceOfTarget(newSpawnPosition, validOrientationTargetPosition, distanceCheck);
        }
        case WithinOrBeyondDistanceType.MUST_BE_BEYOND: {
          return IsBeyondBoundedDistanceOfTarget(newSpawnPosition, validOrientationTargetPosition, distanceCheck);
        }
        case WithinOrBeyondDistanceType.BOTH: {
          bool success = IsWithinBoundedDistanceOfTarget(newSpawnPosition, validOrientationTargetPosition, mustBeWithinDistance);
          if (success) success = IsBeyondBoundedDistanceOfTarget(newSpawnPosition, validOrientationTargetPosition, mustBeBeyondDistance);
          return success;
        }
        default: return false;
      }
    }

    private void CheckAttempts() {
      AttemptCount++;
      TotalAttemptCount++;

      if (AttemptCount >= AttemptCountMax) {
        AttemptCount = 0;
        Main.LogDebug($"[SpawnLanceAnywhere] Cannot find a suitable lance spawn within distance constraints. Widening search");
        if (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) {
          distanceCheck = Mathf.Max(10f, distanceCheck - 50f);
          mustBeBeyondDistance = distanceCheck;
        } else if (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_WITHIN) {
          distanceCheck += 50f;
          mustBeWithinDistance = distanceCheck;
        } else if (distanceCheckType == WithinOrBeyondDistanceType.BOTH) {
          mustBeBeyondDistance = Mathf.Max(10f, mustBeBeyondDistance - 50f);
          mustBeWithinDistance += 50f;
          distanceCheck = mustBeBeyondDistance;
        }
      }
    }

    protected override bool GetObjectReferences() {
      this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out lance);
      this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget);

      if (lance == null) {
        Main.Logger.LogWarning($"[SpawnLanceAnywhere] Object reference for target '{lanceKey}' is null. This will be handled gracefully.");
        return false;
      }

      return true;
    }
  }
}