using UnityEngine;
using System.Collections.Generic;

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

    public override void Run(RunPayload payload) {
      if (!GetObjectReferences()) return;
      if (!IsLanceEligibleToMove(lance)) return;

      bool startedLocalSession = BeginLocalSpawnSessionIfNeeded();
      try {
        SaveSpawnPositions(lance);
        Main.Logger.Log($"[SpawnLanceAnywhere] Attempting for '{lance.name}'");

        Init();

        if (clusterUnits) {
          Main.LogDebug($"[SpawnLanceAnywhere] Clustering lance '{lance.name}'");
          ClusterLanceMembers(lance);
          clusterUnits = false;
          Main.LogDebug($"[SpawnLanceAnywhere] Finished clustering lance '{lance.name}'");
        }

        SaveAttemptFormation(lance);

        if (TrySpawnFromNavigationPool()) {
          return;
        }

        HandleFallback(payload, this.lanceKey, this.orientationTargetKey);
      } finally {
        EndLocalSpawnSessionIfNeeded(startedLocalSession);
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
      if (!TryGetReachableHexesForLance(lance, primaryReachTarget, reachableHexes)) {
        return false;
      }

      float curBeyond = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) ? distanceCheck : mustBeBeyondDistance;
      float curWithin = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_WITHIN) ? distanceCheck : mustBeWithinDistance;
      List<Vector3> candidates = new List<Vector3>(256);
      List<Vector3> failedAnchors = new List<Vector3>(24);
      int probeBudget = 180;
      CandidateSpacingContext spacingContext = BuildCandidateSpacingContext(lance, lanceKey, orientationTarget, orientationTargetKey);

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
          PrioritiseCandidatesBySpacing(candidates, spacingContext, isLanceAnchor: true);
          if (TrySelectAndPackFromAnchors(lance, candidates, 8, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, requireNonTrivialPrimary: true, allowMemberRepacking: true, sharedFailedAnchors: failedAnchors, spacingContext: spacingContext)) {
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

    public bool IsDistanceSetupValid(Vector3 newSpawnPosition) {
      float beyond = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) ? distanceCheck : mustBeBeyondDistance;
      float within = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_WITHIN) ? distanceCheck : mustBeWithinDistance;
      return MatchesDistance(newSpawnPosition, beyond, within);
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
