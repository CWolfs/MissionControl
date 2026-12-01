using UnityEngine;
using System;
using System.Collections;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Designed;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public class SpawnLanceAtEdgeOfBoundary : SpawnLanceLogic {
    private string lanceKey = "";
    private string orientationTargetKey = "";

    private GameObject lance;
    private bool useOrientationTarget = false;
    private GameObject orientationTarget;
    private RectExtensions.RectEdge edge = RectExtensions.RectEdge.ANY;

    private WithinOrBeyondDistanceType distanceCheckType = WithinOrBeyondDistanceType.NONE;
    private float distanceCheck = 400f;
    private float mustBeWithinDistance = 400f;
    private float mustBeBeyondDistance = 400f;

    private bool clusterUnits = false;

    private int AttemptCountMax { get; set; } = 3;
    private int AttemptCount { get; set; } = 0;
    private int EdgeCheckMax { get; set; } = 3;
    private int EdgeCheckCount { get; set; } = 0;

    private bool inited = false;
    private bool hasOrientationTarget = false;
    private Vector3 validOrientationTargetPosition;

    public SpawnLanceAtEdgeOfBoundary(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.clusterUnits = clusterUnits;
    }

    public SpawnLanceAtEdgeOfBoundary(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, float mustBeBeyondDistance, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = WithinOrBeyondDistanceType.MUST_BE_BEYOND;
      this.distanceCheck = mustBeBeyondDistance;
      this.clusterUnits = clusterUnits;
    }

    public SpawnLanceAtEdgeOfBoundary(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, WithinOrBeyondDistanceType distanceCheckType, float checkDistance, bool clusterUnits = false) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = distanceCheckType;
      this.distanceCheck = checkDistance;
      this.clusterUnits = clusterUnits;
    }

    /*
    * Beyond = Must be beyond X distance
    * Within = Must be within Y distance
    */
    public SpawnLanceAtEdgeOfBoundary(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, float mustBeBeyondDistance, float mustBeWithinDistance, bool clusterUnits = false) : base(encounterRules) {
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

    private void Init(bool forced = false) {
      if (!inited || forced) {
        Main.LogDebug($"[SpawnLanceAtEdgeBoundary] Forcing Re-init");
        if (orientationTarget != null) {
          Main.LogDebug($"[SpawnLanceAtEdgeBoundary] Orientation target of '{orientationTarget.name}' at '{orientationTarget.transform.position}'. Resolving verified target hex.");
          validOrientationTargetPosition = ResolveVerifiedOrientationTargetPosition(orientationTarget, $"OrientationTarget.{orientationTarget.name}");
          hasOrientationTarget = true;
        } else {
          validOrientationTargetPosition = Vector3.zero;
          hasOrientationTarget = false;
        }

        // Cluster units to make a tigher spread - makes hitting a successful spawn position generally easier
        if (clusterUnits) {
          Main.LogDebug($"[SpawnLanceAtEdgeBoundary] Clustering lance '{lance.name}'");
          ClusterLanceMembers(lance);
          clusterUnits = false;
          Main.LogDebug($"[SpawnLanceAtEdgeBoundary] Finished clustering lance '{lance.name}'");
        }

        inited = true;
      }
    }

    private static float GetExposedEdgeDistance(Vector2 pt, List<Rect> usableRects) {
      if (usableRects.Count == 1) {
        Rect r = usableRects[0];
        return Mathf.Min(
          Mathf.Min(pt.x - r.xMin, r.xMax - pt.x),
          Mathf.Min(pt.y - r.yMin, r.yMax - pt.y)
        );
      }

      // For multi-rectangle boundaries, measure distance to the nearest boundary edge not covered by another rectangle
      float bestDist = float.MaxValue;
      const float probeOffset = 1f;
      for (int i = 0; i < usableRects.Count; i++) {
        Rect r = usableRects[i];
        if (!r.Contains(pt)) continue;

        float dLeft = pt.x - r.xMin;
        if (dLeft < bestDist && !IsCoveredByOtherRect(new Vector2(r.xMin - probeOffset, pt.y), usableRects, i)) bestDist = dLeft;

        float dRight = r.xMax - pt.x;
        if (dRight < bestDist && !IsCoveredByOtherRect(new Vector2(r.xMax + probeOffset, pt.y), usableRects, i)) bestDist = dRight;

        float dBottom = pt.y - r.yMin;
        if (dBottom < bestDist && !IsCoveredByOtherRect(new Vector2(pt.x, r.yMin - probeOffset), usableRects, i)) bestDist = dBottom;

        float dTop = r.yMax - pt.y;
        if (dTop < bestDist && !IsCoveredByOtherRect(new Vector2(pt.x, r.yMax + probeOffset), usableRects, i)) bestDist = dTop;
      }

      return bestDist == float.MaxValue ? 0f : bestDist;
    }

    private static bool IsCoveredByOtherRect(Vector2 pt, List<Rect> rects, int skipIndex) {
      for (int i = 0; i < rects.Count; i++) {
        if (i == skipIndex) continue;
        if (rects[i].Contains(pt)) return true;
      }
      return false;
    }

    private static bool IsContainedInAnyRect(Vector2 pt, List<Rect> rects) {
      for (int i = 0; i < rects.Count; i++) {
        if (rects[i].Contains(pt)) return true;
      }
      return false;
    }

    private bool TrySpawnFromNavigationPool(Rect usableEnvelope, List<Rect> usableRects) {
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

      usableEnvelope.GetClampedBoundaryBuffers(out float minBuffer, out float maxBuffer);
      float relaxedMaxInset = Mathf.Max(maxBuffer, 48f);

      List<Vector3> configuredEdgeCandidates = new List<Vector3>(256);
      List<Vector3> outerEdgeCandidates = new List<Vector3>(256);
      List<Vector3> relaxedDistanceEdgeCandidates = new List<Vector3>(256);
      List<Vector3> anywhereDistanceCandidates = new List<Vector3>(256);

      for (int i = 0; i < reachableHexes.Count; i++) {
        Vector3 hex = reachableHexes[i];
        Vector2 pt = new Vector2(hex.x, hex.z);
        if (!IsContainedInAnyRect(pt, usableRects)) continue;

        float distToEdge = GetExposedEdgeDistance(pt, usableRects);
        bool inConfiguredBand = distToEdge >= minBuffer && distToEdge <= maxBuffer;
        bool inOuterEdgeBand = distToEdge <= relaxedMaxInset;
        bool distanceOk = IsDistanceSetupValidSilent(hex);

        if (inConfiguredBand && distanceOk) {
          configuredEdgeCandidates.Add(hex);
        } else if (inOuterEdgeBand && distanceOk) {
          outerEdgeCandidates.Add(hex);
        } else if (distanceOk) {
          anywhereDistanceCandidates.Add(hex);
        } else if (inOuterEdgeBand) {
          relaxedDistanceEdgeCandidates.Add(hex);
        }
      }

      List<Vector3> failedAnchors = new List<Vector3>(24);
      int probeBudget = 180;

      if (configuredEdgeCandidates.Count > 0) {
        configuredEdgeCandidates.Shuffle();
        if (TrySelectAndPackFromAnchors(lance, configuredEdgeCandidates, 8, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, sharedFailedAnchors: failedAnchors)) {
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
          return true;
        }
      }

      if (outerEdgeCandidates.Count > 0 && probeBudget > 0) {
        outerEdgeCandidates.Shuffle();
        if (TrySelectAndPackFromAnchors(lance, outerEdgeCandidates, 6, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, sharedFailedAnchors: failedAnchors)) {
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
          return true;
        }
      }

      if (anywhereDistanceCandidates.Count > 0 && probeBudget > 0) {
        anywhereDistanceCandidates.Sort((a, b) => GetExposedEdgeDistance(new Vector2(a.x, a.z), usableRects).CompareTo(GetExposedEdgeDistance(new Vector2(b.x, b.z), usableRects)));
        int bandCount = Math.Min(anywhereDistanceCandidates.Count, 16);
        ShuffleRange(anywhereDistanceCandidates, 0, bandCount);
        if (TrySelectAndPackFromAnchors(lance, anywhereDistanceCandidates, 6, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, sharedFailedAnchors: failedAnchors)) {
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
          return true;
        }
      }

      if (relaxedDistanceEdgeCandidates.Count > 0 && probeBudget > 0) {
        // Small map where full distance cannot be satisfied: shuffle only the narrow band within 48m of the best achievable distance
        relaxedDistanceEdgeCandidates.Sort((a, b) => GetDistanceConstraintPenalty(a).CompareTo(GetDistanceConstraintPenalty(b)));
        float bestPenalty = GetDistanceConstraintPenalty(relaxedDistanceEdgeCandidates[0]);
        int bandEnd = 1;
        while (bandEnd < relaxedDistanceEdgeCandidates.Count && bandEnd < 16) {
          if (bandEnd >= 6 && GetDistanceConstraintPenalty(relaxedDistanceEdgeCandidates[bandEnd]) > bestPenalty + 48f) {
            break;
          }
          bandEnd++;
        }
        ShuffleRange(relaxedDistanceEdgeCandidates, 0, bandEnd);
        if (TrySelectAndPackFromAnchors(lance, relaxedDistanceEdgeCandidates, 6, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget, ref probeBudget, sharedFailedAnchors: failedAnchors)) {
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
          return true;
        }
      }

      return false;
    }

    private float GetDistanceConstraintPenalty(Vector3 candidate) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE || !hasOrientationTarget) return 0f;
      float dist = candidate.DistanceFlat(validOrientationTargetPosition);
      switch (distanceCheckType) {
        case WithinOrBeyondDistanceType.MUST_BE_BEYOND:
          return Mathf.Max(0f, distanceCheck - dist);
        case WithinOrBeyondDistanceType.MUST_BE_WITHIN:
          return Mathf.Max(0f, dist - distanceCheck);
        case WithinOrBeyondDistanceType.BOTH:
          if (dist < mustBeBeyondDistance) return mustBeBeyondDistance - dist;
          if (dist > mustBeWithinDistance) return dist - mustBeWithinDistance;
          return 0f;
        default:
          return 0f;
      }
    }

    private static void ShuffleRange(List<Vector3> list, int startIndex, int count) {
      int end = Math.Min(list.Count, startIndex + count);
      for (int i = end - 1; i > startIndex; i--) {
        int j = UnityEngine.Random.Range(startIndex, i + 1);
        Vector3 tmp = list[i];
        list[i] = list[j];
        list[j] = tmp;
      }
    }

    public override void Run(RunPayload payload) {
      if (!GetObjectReferences()) return;

      SaveSpawnPositions(lance);
      Main.Logger.Log($"[SpawnLanceAtEdgeOfBoundary] Attemping for '{lance.name}'. Attempt: '{AttemptCount}/{AttemptCountMax}' and Edge Check: '{EdgeCheckCount}/{EdgeCheckMax}'");

      Init();
      SaveAttemptFormation(lance);

      EncounterBoundaryChunkGameLogic chunkBoundary = MissionControl.Instance.EncounterLayerData.encounterBoundaryChunk;
      if (!chunkBoundary.TryGetSafeBoundaryRects(out Rect boundaryRec, out List<Rect> rawRects)) {
        HandleFallback(payload, this.lanceKey, this.orientationTargetKey);
        return;
      }

      Rect usableBounds = boundaryRec.GenerateUsableBoundary();
      List<Rect> usableRects = new List<Rect>(rawRects.Count);
      for (int i = 0; i < rawRects.Count; i++) {
        Rect usableRect = rawRects[i].GenerateUsableBoundary();
        if (usableRect.width > 0f && usableRect.height > 0f) {
          usableRects.Add(usableRect);
        }
      }
      if (usableRects.Count == 0) {
        usableRects.Add(usableBounds);
      }

      if (AttemptCount == 0 && EdgeCheckCount == 0 && TrySpawnFromNavigationPool(usableBounds, usableRects)) {
        return;
      }

      AttemptCount++;

      if (AttemptCount > AttemptCountMax) {  // Attempt to spawn on the selected edge. If it's not possible, select another edge
        edge = RectExtensions.RectEdge.ANY;
        if (EdgeCheckCount >= EdgeCheckMax) {
          HandleFallback(payload, this.lanceKey, this.orientationTargetKey);
          return;
        }
      }

      Vector3 usableCenter = new Vector3(usableBounds.center.x, 0f, usableBounds.center.y);
      RectEdgePosition xzEdge = usableBounds.CalculateRandomXZEdge(usableCenter, edge);

      Vector3 lancePosition = lance.transform.position.GetClosestHexLerpedPointOnGrid();
      Vector3 newSpawnPosition = new Vector3(xzEdge.Position.x, lancePosition.y, xzEdge.Position.z);

      // Cheap distance pre-check before expensive pathfinding (allow 50m slack for hex snapping)
      if (!IsDistanceSetupValidWithSlack(newSpawnPosition, 50f)) {
        CheckAttempts();
        Main.LogDebug("[SpawnLanceAtEdgeOfBoundary] Pre-check edge sample is too close or too far from target. Selecting a new spawn.");
        edge = RectExtensions.RectEdge.ANY;
        Run(payload);
        return;
      }

      Vector3 pathfindTarget = IsLancePlayerLance(lanceKey) ? validOrientationTargetPosition : Vector3.zero;
      bool foundSpawn = TryGetClosestValidPathFindingHex(lance, newSpawnPosition, $"NewSpawnPosition.{lance.name}", pathfindTarget, out newSpawnPosition, 2);
      if (!foundSpawn || !MissionControl.Instance.EncounterLayerData.IsInEncounterBounds(newSpawnPosition)) {
        CheckAttempts();
        Main.LogDebug("[SpawnLanceAtEdgeOfBoundary] Could not find valid spawn near boundary edge. Selecting a new spawn.");
        edge = (AttemptCount == 0) ? RectExtensions.RectEdge.ANY : xzEdge.Edge;
        Run(payload);
        return;
      }

      if (IsDistanceSetupValid(newSpawnPosition)) {
        if (PathFinderManager.Instance.IsSpawnSessionActive
            && ResolveLanceReachabilityTargets(lanceKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)
            && TryPackLanceAroundAnchor(lance, newSpawnPosition, orientationTarget, useOrientationTarget, LookDirection.TOWARDS_TARGET, primaryReachTarget, secondaryReachTarget)) {
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
          return;
        }

        lance.transform.position = newSpawnPosition;
        Main.LogDebug($"[SpawnLanceAtEdgeBoundary] Attempting to spawn lance at point on lerped grid '{newSpawnPosition}'");
        if (useOrientationTarget && orientationTarget != null) RotateToTarget(lance, orientationTarget);

        List<GameObject> invalidLanceSpawns = GetInvalidLanceMemberSpawns(lance, validOrientationTargetPosition, maxAllowedInvalid: 2);

        if (invalidLanceSpawns.Count > 0) {
          if (invalidLanceSpawns.Count <= 2) {
            Main.Logger.Log($"[SpawnLanceAtEdgeOfBoundary] Fitting invalid lance member spawns");
            bool allMembersFitted = true;
            foreach (GameObject invalidSpawn in invalidLanceSpawns) {
              if (!SpawnLanceMember(invalidSpawn, lance.transform.position)) {
                allMembersFitted = false;
                break;
              }
            }

            if (allMembersFitted) {
              Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
            } else {
              Main.LogDebugWarning("[SpawnLanceAtEdgeOfBoundary] Could not fit all invalid lance members safely. Selecting a new lance spawn.");
              RestoreAttemptFormation(lance);
              CheckAttempts();
              edge = (AttemptCount == 0) ? RectExtensions.RectEdge.ANY : xzEdge.Edge;
              Run(payload);
            }
          } else {
            RestoreAttemptFormation(lance);
            CheckAttempts();
            edge = (AttemptCount == 0) ? RectExtensions.RectEdge.ANY : edge;
            Run(payload);
          }
        } else {
          CorrectLanceMemberSpawns(lance);
          Main.Logger.Log("[SpawnLanceAtEdgeOfBoundary] Lance spawn complete");
        }
      } else {
        RestoreAttemptFormation(lance);
        CheckAttempts();
        Main.LogDebug("[SpawnLanceAtEdgeOfBoundary] Spawn is too close or too far to/from the target. Selecting a new spawn.");
        edge = RectExtensions.RectEdge.ANY;
        Run(payload);
      }
    }

    private bool IsDistanceSetupValidSilent(Vector3 newSpawnPosition) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE) return true;
      if (!hasOrientationTarget) return false;
      float dist = newSpawnPosition.DistanceFlat(validOrientationTargetPosition);
      switch (distanceCheckType) {
        case WithinOrBeyondDistanceType.MUST_BE_WITHIN:
          return dist <= distanceCheck;
        case WithinOrBeyondDistanceType.MUST_BE_BEYOND:
          return dist >= distanceCheck;
        case WithinOrBeyondDistanceType.BOTH:
          return dist >= mustBeBeyondDistance && dist <= mustBeWithinDistance;
        default:
          return false;
      }
    }

    private bool IsDistanceSetupValidWithSlack(Vector3 newSpawnPosition, float slack) {
      if (distanceCheckType == WithinOrBeyondDistanceType.NONE) return true;
      if (!hasOrientationTarget) return false;
      float dist = newSpawnPosition.DistanceFlat(validOrientationTargetPosition);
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

    private bool SpawnLanceMember(GameObject spawnPoint, Vector3 anchorPoint) {
      Main.Logger.Log($"[SpawnLanceAtEdgeOfBoundary.SpawnLanceMember] Fitting member '{spawnPoint.name}' at anchor point '{anchorPoint}'");
      bool isPlayerLance = IsLancePlayerLance(lanceKey);
      Vector3 pathfindTarget = isPlayerLance ? validOrientationTargetPosition : Vector3.zero;
      if (!TryGetClosestValidPathFindingHex(spawnPoint, anchorPoint, $"SpawnLanceMember.{spawnPoint.name}", pathfindTarget, out Vector3 newSpawnLocation, out bool usedOriginalTarget, 2)) {
        Main.LogDebugWarning($"[SpawnLanceAtEdgeOfBoundary.SpawnLanceMember] Could not find valid pathfinding hex for '{spawnPoint.name}'.");
        return false;
      }

      if (!MissionControl.Instance.EncounterLayerData.IsInEncounterBounds(newSpawnLocation)
          || newSpawnLocation.IsTooCloseToAnotherSpawn(spawnPoint)
          || (!(usedOriginalTarget && isPlayerLance) && !PathFinderManager.Instance.IsSpawnValid(spawnPoint, newSpawnLocation, validOrientationTargetPosition, UnitType.Mech, spawnPoint.name))) {
        Main.LogDebugWarning($"[SpawnLanceAtEdgeOfBoundary.SpawnLanceMember] Fitted spawn '{newSpawnLocation}' for '{spawnPoint.name}' failed validation.");
        return false;
      }

      spawnPoint.transform.position = newSpawnLocation;
      return true;
    }

    private void CheckAttempts() {
      if (AttemptCount > AttemptCountMax) {
        EdgeCheckCount++;
        AttemptCount = 0;

        if (distanceCheckType == WithinOrBeyondDistanceType.NONE || distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) {
          Main.LogDebug($"[SpawnLanceAtEdgeOfBoundary] Cannot find a suitable lance spawn beyond the boundaries of {distanceCheck}. Widening search");
          distanceCheck -= 50f;
          if (distanceCheck <= 0f) distanceCheck = 0f;
        } else if (distanceCheckType == WithinOrBeyondDistanceType.BOTH) {
          Main.LogDebug($"[SpawnLanceAtEdgeOfBoundary] Cannot find a suitable lance spawn within [{mustBeBeyondDistance}, {mustBeWithinDistance}]. Widening search");
          mustBeBeyondDistance = Mathf.Max(0f, mustBeBeyondDistance - 50f);
          mustBeWithinDistance += 50f;
          distanceCheck = mustBeBeyondDistance;
        } else {
          Main.LogDebug($"[SpawnLanceAtEdgeOfBoundary] Cannot find a suitable lance spawn within the boundaries of {distanceCheck}. Widening search");
          distanceCheck += 50f;
        }
      }
    }

    protected override bool GetObjectReferences() {
      this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out lance);
      this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget);

      if (lance == null) {
        Main.Logger.LogWarning($"[SpawnLanceAtEdgeOfBoundary] Object reference for target '{lanceKey}' is null. This will be handled gracefully.");
        return false;
      }

      return true;
    }
  }
}