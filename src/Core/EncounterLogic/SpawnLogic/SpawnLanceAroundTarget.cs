using UnityEngine;
using System.Collections.Generic;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public class SpawnLanceAroundTarget : SpawnLanceLogic {
    private string lanceKey = "";
    private string orientationTargetKey = "";

    private GameObject lance;
    private GameObject orientationTarget;
    private float minDistanceFromTarget = 50f;
    private float maxDistanceFromTarget = 150f;
    private LookDirection lookDirection = LookDirection.TOWARDS_TARGET;
    private bool fitLanceMembers = false;
    private bool clusterUnits = false;
    private bool preferNearTargetFallback = false;

    private bool inited = false;
    private Vector3 validOrientationTargetPosition;

    public SpawnLanceAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, LookDirection lookDirection) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.orientationTargetKey = orientationTargetKey;
      this.lookDirection = lookDirection;
    }

    public SpawnLanceAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, LookDirection lookDirection, float minDistance, float maxDistance, bool fitLanceMembers)
      : this(encounterRules, lanceKey, orientationTargetKey, lookDirection, minDistance, maxDistance, fitLanceMembers, false, false) { }

    public SpawnLanceAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, LookDirection lookDirection, float minDistance, float maxDistance, bool fitLanceMembers, bool clusterUnits, bool preferNearTargetFallback) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.orientationTargetKey = orientationTargetKey;
      this.minDistanceFromTarget = Mathf.Min(minDistance, maxDistance);
      this.maxDistanceFromTarget = Mathf.Max(minDistance, maxDistance);
      this.lookDirection = lookDirection;
      this.fitLanceMembers = fitLanceMembers;
      this.clusterUnits = clusterUnits;
      this.preferNearTargetFallback = preferNearTargetFallback;
    }

    public override string TargetLanceKey => lanceKey;

    private void Init() {
      if (!inited) {
        Main.LogDebug($"[SpawnLanceAroundTarget] Orientation target of '{orientationTarget.name}' at '{orientationTarget.transform.position}'. Resolving verified target hex.");
        validOrientationTargetPosition = ResolveVerifiedOrientationTargetPosition(orientationTarget, $"OrientationTarget.{orientationTarget.name}");
        inited = true;
      }
    }

    public override void Run(RunPayload payload) {
      if (!GetObjectReferences()) return;

      bool startedLocalSession = BeginLocalSpawnSessionIfNeeded();
      try {
        SaveSpawnPositions(lance);
        if (clusterUnits) {
          Main.LogDebug($"[SpawnLanceAroundTarget] Clustering lance '{lance.name}'");
          ClusterLanceMembers(lance);
          clusterUnits = false;
          Main.LogDebug($"[SpawnLanceAroundTarget] Finished clustering lance '{lance.name}'");
        }
        SaveAttemptFormation(lance);
        Main.Logger.Log($"[SpawnLanceAroundTarget] Attempting for '{lance.name}'");

        Init();

        if (TrySpawnFromNavigationPool()) {
          return;
        }

        HandleFallback(payload, this.lanceKey, this.orientationTargetKey, this.preferNearTargetFallback, this.lookDirection);
      } finally {
        EndLocalSpawnSessionIfNeeded(startedLocalSession);
      }
    }

    private bool TrySpawnFromNavigationPool() {
      if (!ResolveLanceReachabilityTargets(lanceKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)) {
        return false;
      }

      List<Vector3> reachableHexes = new List<Vector3>(1024);
      if (!TryGetReachableHexesForLance(lance, primaryReachTarget, reachableHexes)) {
        return false;
      }

      float minDist = minDistanceFromTarget;
      float maxDist = maxDistanceFromTarget;
      List<Vector3> candidates = new List<Vector3>(256);
      List<Vector3> failedAnchors = new List<Vector3>(24);
      int probeBudget = 180;
      CandidateSpacingContext spacingContext = BuildCandidateSpacingContext(lance, lanceKey, orientationTarget, orientationTargetKey);

      for (int widen = 0; widen < 8 && probeBudget > 0; widen++) {
        candidates.Clear();
        float minSqr = minDist * minDist;
        float maxSqr = maxDist * maxDist;

        for (int i = 0; i < reachableHexes.Count; i++) {
          Vector3 hex = reachableHexes[i];
          float dx = hex.x - validOrientationTargetPosition.x;
          float dz = hex.z - validOrientationTargetPosition.z;
          float distSqr = (dx * dx) + (dz * dz);
          if (distSqr >= minSqr && distSqr <= maxSqr) {
            candidates.Add(hex);
          }
        }

        if (candidates.Count > 0) {
          candidates.Shuffle();
          PrioritiseCandidatesBySpacing(candidates, spacingContext, isLanceAnchor: true);
          if (TrySelectAndPackFromAnchors(lance, candidates, 8, orientationTarget, true, lookDirection, primaryReachTarget, secondaryReachTarget, ref probeBudget, requireNonTrivialPrimary: true, allowMemberRepacking: fitLanceMembers, sharedFailedAnchors: failedAnchors, spacingContext: spacingContext)) {
            Main.Logger.Log("[SpawnLanceAroundTarget] Lance spawn complete");
            return true;
          }
        }

        minDist = Mathf.Max(10f, minDist - 25f);
        maxDist += 50f;
      }

      // Small-map / tight-band fallback: pick from reachable hexes closest to the requested [min, max] band
      // rather than dropping into unconstrained SpawnAnywhere (e.g. FireMission 500-700m on a 450x450 map)
      if (probeBudget > 0 && reachableHexes.Count > 0) {
        List<Vector3> closestToBand = new List<Vector3>(reachableHexes);
        closestToBand.Sort((a, b) => GetDistanceBandPenalty(a).CompareTo(GetDistanceBandPenalty(b)));
        float bestPenalty = GetDistanceBandPenalty(closestToBand[0]);
        int bandEnd = 1;
        while (bandEnd < closestToBand.Count && bandEnd < 24) {
          if (bandEnd >= 8 && GetDistanceBandPenalty(closestToBand[bandEnd]) > bestPenalty + 48f) {
            break;
          }
          bandEnd++;
        }
        ShuffleRange(closestToBand, 0, bandEnd);
        PrioritiseCandidatesBySpacing(closestToBand, spacingContext, isLanceAnchor: true, count: bandEnd);
        if (TrySelectAndPackFromAnchors(lance, closestToBand, 8, orientationTarget, true, lookDirection, primaryReachTarget, secondaryReachTarget, ref probeBudget, requireNonTrivialPrimary: true, allowMemberRepacking: fitLanceMembers, sharedFailedAnchors: failedAnchors, spacingContext: spacingContext)) {
          Main.Logger.Log("[SpawnLanceAroundTarget] Lance spawn complete (closest-to-band)");
          return true;
        }
      }

      return false;
    }

    private float GetDistanceBandPenalty(Vector3 candidate) {
      float dist = candidate.DistanceFlat(validOrientationTargetPosition);
      if (dist < minDistanceFromTarget) return minDistanceFromTarget - dist;
      if (dist > maxDistanceFromTarget) return dist - maxDistanceFromTarget;
      return 0f;
    }

    private static void ShuffleRange(List<Vector3> list, int startIndex, int count) {
      int end = System.Math.Min(list.Count, startIndex + count);
      for (int i = end - 1; i > startIndex; i--) {
        int j = UnityEngine.Random.Range(startIndex, i + 1);
        Vector3 tmp = list[i];
        list[i] = list[j];
        list[j] = tmp;
      }
    }

    protected override bool GetObjectReferences() {
      this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out lance);
      this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget);

      if (lance == null) {
        Main.Logger.LogWarning($"[SpawnLanceAroundTarget] Object reference for target '{lanceKey}' is null. This will be handled gracefully.");
        return false;
      }

      if (orientationTarget == null) {
        Main.Logger.LogWarning($"[SpawnLanceAroundTarget] Object reference for orientation target '{orientationTargetKey}' is null. This will be handled gracefully.");
        return false;
      }

      return true;
    }
  }
}
