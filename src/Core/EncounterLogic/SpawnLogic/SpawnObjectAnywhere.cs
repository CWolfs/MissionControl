using UnityEngine;
using System.Collections.Generic;

using BattleTech;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public class SpawnObjectAnywhere : SpawnLanceLogic {
    private string objectKey = "";
    private bool useOrientationTarget = false;
    private string orientationTargetKey = "";
    private GameObject target;
    private GameObject orientationTarget;

    private WithinOrBeyondDistanceType distanceCheckType = WithinOrBeyondDistanceType.NONE;
    private float distanceCheck = 400f;
    private float mustBeWithinDistance = 400f;
    private float mustBeBeyondDistance = 400f;

    private bool inited = false;
    private bool hasOrientationTarget = false;
    private Vector3 validOrientationTargetPosition;

    public SpawnObjectAnywhere(EncounterRules encounterRules, string objectKey, string orientationTargetKey) : base(encounterRules) {
      this.objectKey = objectKey;
      this.orientationTargetKey = orientationTargetKey;
    }

    public SpawnObjectAnywhere(EncounterRules encounterRules, string objectKey, string orientationTargetKey, float mustBeBeyondDistance) : base(encounterRules) {
      this.objectKey = objectKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = WithinOrBeyondDistanceType.MUST_BE_BEYOND;
      this.distanceCheck = mustBeBeyondDistance;
      this.mustBeBeyondDistance = mustBeBeyondDistance;
    }

    public SpawnObjectAnywhere(EncounterRules encounterRules, string objectKey, string orientationTargetKey, float mustBeBeyondDistance, float mustBeWithinDistance) : base(encounterRules) {
      this.objectKey = objectKey;
      this.useOrientationTarget = true;
      this.orientationTargetKey = orientationTargetKey;
      this.distanceCheckType = WithinOrBeyondDistanceType.BOTH;
      this.mustBeBeyondDistance = mustBeBeyondDistance;
      this.mustBeWithinDistance = mustBeWithinDistance;
      this.distanceCheck = mustBeBeyondDistance;
    }

    private void Init() {
      if (!inited) {
        if (orientationTarget != null) {
          Main.LogDebug($"[SpawnObjectAnywhere] Orientation target of '{orientationTarget.name}' at '{orientationTarget.transform.position}'. Resolving verified target hex.");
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

      bool startedLocalSession = BeginLocalSpawnSessionIfNeeded();
      try {
        SaveSpawnPositions(new List<GameObject>() { target });
        Main.Logger.Log($"[SpawnObjectAnywhere] Attempting for '{target.name}'");

        Init();

        if (TrySpawnFromNavigationPool()) {
          return;
        }

        if (TryPlaceObjectAtSafeFallback()) {
          return;
        }

        RestoreSpawnPositions(new List<GameObject>() { target });
        RestorePairedOrientationTarget();
        Main.Logger.LogWarning($"[SpawnObjectAnywhere] Could not find valid spawn for '{target.name}'. Restored original position (and paired target '{orientationTargetKey}' if relocated).");
      } finally {
        EndLocalSpawnSessionIfNeeded(startedLocalSession);
      }
    }

    private bool TrySpawnFromNavigationPool() {
      if (distanceCheckType != WithinOrBeyondDistanceType.NONE && !hasOrientationTarget) {
        return false;
      }

      if (!ResolveLanceReachabilityTargets(objectKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)) {
        return false;
      }

      List<Vector3> reachableHexes = new List<Vector3>(1024);
      if (!PathFinderManager.Instance.TryGetReachableHexes(primaryReachTarget, reachableHexes)) {
        return false;
      }

      // Always enforce footprint/region clearance (e.g. Assassinate TargetEscapeZone) even as requested distance relaxes
      float requiredSeparation = GetRequiredTargetSeparation();
      float curBeyond = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_BEYOND) ? distanceCheck : mustBeBeyondDistance;
      float curWithin = (distanceCheckType == WithinOrBeyondDistanceType.MUST_BE_WITHIN) ? distanceCheck : mustBeWithinDistance;
      List<Vector3> candidates = new List<Vector3>(256);
      HashSet<Vector3> tried = new HashSet<Vector3>();

      for (int widen = 0; widen < 8; widen++) {
        candidates.Clear();
        for (int i = 0; i < reachableHexes.Count; i++) {
          Vector3 hex = reachableHexes[i];
          if (tried.Contains(hex)) continue;
          if (!IsSeparatedFromOrientationTarget(hex, requiredSeparation)) continue;
          if (MatchesDistance(hex, curBeyond, curWithin)) {
            candidates.Add(hex);
          }
        }

        if (candidates.Count > 0) {
          candidates.Shuffle();
          for (int i = 0; i < candidates.Count && i < 20; i++) {
            Vector3 hex = candidates[i];
            if (!tried.Add(hex)) continue;
            if (!PathFinderManager.Instance.IsHexValidForSpawnSession(
              hex,
              primaryReachTarget,
              secondaryReachTarget,
              ignoreSpawnGo: target,
              requireNonTrivialPrimary: true,
              requireNonTrivialSecondary: secondaryReachTarget.HasValue)) {
              continue;
            }

            target.transform.position = hex;
            if (useOrientationTarget && orientationTarget != null) RotateToTarget(target, orientationTarget);
            Main.Logger.Log("[SpawnObjectAnywhere] Object spawn complete");
            return true;
          }
        }

        if (distanceCheckType == WithinOrBeyondDistanceType.NONE) break;
        curBeyond = Mathf.Max(requiredSeparation, curBeyond - 50f);
        curWithin += 50f;
      }

      return false;
    }

    private bool TryPlaceObjectAtSafeFallback() {
      if (distanceCheckType != WithinOrBeyondDistanceType.NONE && !hasOrientationTarget) {
        return false;
      }

      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      if (combatState == null || combatState.HexGrid == null || encounterLayerData == null) return false;
      if (!ResolveLanceReachabilityTargets(objectKey, validOrientationTargetPosition, out Vector3 primaryReachTarget, out Vector3? secondaryReachTarget)) {
        return false;
      }

      float requiredSeparation = GetRequiredTargetSeparation();

      // 1. Check whether the original vanilla position is still valid and clear of the target footprint after snapping
      RestoreSpawnPositions(new List<GameObject>() { target });
      Vector3 finalRestoredPos = target.transform.position.GetClosestHexLerpedPointOnGrid();
      if (IsSeparatedFromOrientationTarget(finalRestoredPos, requiredSeparation)
          && PathFinderManager.Instance.IsHexValidForSpawnSession(
            finalRestoredPos,
            primaryReachTarget,
            secondaryReachTarget,
            ignoreSpawnGo: target,
            requireNonTrivialPrimary: true,
            requireNonTrivialSecondary: secondaryReachTarget.HasValue)) {
        target.transform.position = finalRestoredPos;
        Main.Logger.LogWarning($"[SpawnObjectAnywhere] Restored '{target.name}' to verified original position '{target.transform.position}'.");
        return true;
      }

      // 2. Bounded nearest-first ring search around the orientation target for a reachable dry hex outside the region footprint
      int ringRadius = Mathf.Clamp(Mathf.CeilToInt(requiredSeparation / combatState.HexGrid.HexWidth) + 8, 15, 25);
      List<Vector3> ringHexes = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(primaryReachTarget, ringRadius);
      ringHexes.Sort((a, b) => (a - primaryReachTarget).sqrMagnitude.CompareTo((b - primaryReachTarget).sqrMagnitude));
      int budget = 40;
      for (int i = 0; i < ringHexes.Count && budget > 0; i++) {
        Vector3 hex = ringHexes[i].GetClosestHexLerpedPointOnGrid();
        if (!IsSeparatedFromOrientationTarget(hex, requiredSeparation)) continue;
        if (!encounterLayerData.IsInEncounterBounds(hex)) continue;
        if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex)) continue;

        budget--;
        if (!PathFinderManager.Instance.IsHexValidForSpawnSession(
          hex,
          primaryReachTarget,
          secondaryReachTarget,
          ignoreSpawnGo: target,
          requireNonTrivialPrimary: true,
          requireNonTrivialSecondary: secondaryReachTarget.HasValue)) {
          continue;
        }

        target.transform.position = hex;
        if (useOrientationTarget && orientationTarget != null) RotateToTarget(target, orientationTarget);
        Main.Logger.LogWarning($"[SpawnObjectAnywhere] Placed '{target.name}' at reachable ring fallback '{target.transform.position}'.");
        return true;
      }

      return false;
    }

    private void RestorePairedOrientationTarget() {
      if (string.IsNullOrEmpty(orientationTargetKey) || EncounterRules == null) return;
      foreach (LogicBlock logicBlock in EncounterRules.EncounterLogic) {
        if (logicBlock is SpawnLanceLogic spawnLanceLogic && spawnLanceLogic.TargetLanceKey == orientationTargetKey) {
          spawnLanceLogic.RestoreOriginalLanceSpawn();
        }
      }
    }

    private float GetRequiredTargetSeparation() {
      float requiredSeparation = 30f;
      if (target == null) return requiredSeparation;

      RegionGameLogic region = target.GetComponent<RegionGameLogic>();
      if (region != null) {
        float footprintRadius = region.radius;
        RegionPointGameLogic[] regionPoints = region.regionPointList;
        if (regionPoints != null && regionPoints.Length > 0) {
          Vector3 currentCenter = target.transform.position;
          foreach (RegionPointGameLogic rp in regionPoints) {
            if (rp != null) {
              float dist = currentCenter.DistanceFlat(rp.transform.position);
              if (dist > footprintRadius) footprintRadius = dist;
            }
          }
        }
        requiredSeparation = Mathf.Max(requiredSeparation, footprintRadius + 24f);
      }

      return requiredSeparation;
    }

    private bool IsSeparatedFromOrientationTarget(Vector3 position, float minDistance) {
      if (!useOrientationTarget) return true;
      if (hasOrientationTarget && position.DistanceFlat(validOrientationTargetPosition) <= minDistance) return false;
      if (orientationTarget != null) {
        if (position.DistanceFlat(orientationTarget.transform.position) <= minDistance) return false;
        List<GameObject> targetSpawns = orientationTarget.FindAllContains("SpawnPoint");
        foreach (GameObject targetSpawn in targetSpawns) {
          if (position.DistanceFlat(targetSpawn.transform.position) <= minDistance) return false;
        }
      }
      return true;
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
      target = null;
      orientationTarget = null;
      if (!string.IsNullOrEmpty(objectKey)) {
        this.EncounterRules.ObjectLookup.TryGetValue(objectKey, out target);
      }
      if (!string.IsNullOrEmpty(orientationTargetKey)) {
        this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget);
      }

      if (target == null) {
        Main.Logger.LogWarning($"[SpawnObjectAnywhere] Object reference for target '{objectKey}' is null. This will be handled gracefully.");
        return false;
      }

      return true;
    }
  }
}
