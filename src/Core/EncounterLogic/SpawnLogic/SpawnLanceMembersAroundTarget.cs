using UnityEngine;
using System;
using System.Collections;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Designed;

using MissionControl.Rules;
using MissionControl.Utils;

namespace MissionControl.Logic {
  public class SpawnLanceMembersAroundTarget : SpawnLanceLogic {
    private string lanceKey = "";
    private string orientationTargetKey = "";
    private string lookTargetKey = "";

    private GameObject lance;
    private GameObject orientationTarget;
    private GameObject lookTarget;
    private LookDirection lookDirection;
    private float mustBeBeyondDistance = 50f;
    private float mustBeWithinDistance = 100f;
    private List<Vector3> invalidSpawnLocations = new List<Vector3>();

    private int AttemptCountMax { get; set; } = 5;
    private int AttemptCount { get; set; } = 0;
    private int TotalAttemptMax { get; set; } = 20;
    private int TotalAttemptCount { get; set; } = 0;

    private RunPayload payload;
    private Vector3 playableAreaReference = Vector3.zero;

    public SpawnLanceMembersAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, LookDirection lookDirection) :
      this(encounterRules, lanceKey, orientationTargetKey, lookDirection, 10, 10) { } // TODO: Replace the hard coded values with a setting.json setting

    public SpawnLanceMembersAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, LookDirection lookDirection, float mustBeBeyondDistance, float mustBeWithinDistance) :
      this(encounterRules, lanceKey, orientationTargetKey, orientationTargetKey, lookDirection, mustBeBeyondDistance, mustBeWithinDistance) { }

    public SpawnLanceMembersAroundTarget(EncounterRules encounterRules, string lanceKey, string orientationTargetKey, string lookTargetKey, LookDirection lookDirection, float mustBeBeyondDistance, float mustBeWithinDistance) : base(encounterRules) {
      this.lanceKey = lanceKey;
      this.orientationTargetKey = orientationTargetKey;
      this.lookTargetKey = lookTargetKey;
      this.lookDirection = lookDirection;
      this.mustBeBeyondDistance = mustBeBeyondDistance;
      this.mustBeWithinDistance = mustBeWithinDistance;
    }

    public override string TargetLanceKey => lanceKey;

    public override void Run(RunPayload payload) {
      if (!GetObjectReferences()) return;

      this.payload = payload;
      SaveSpawnPositions(lance);
      Main.Logger.Log($"[SpawnLanceMembersAroundTarget] Attempting for '{lance.name}'");
      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;

      playableAreaReference = Vector3.zero;
      if (IsLancePlayerLance(lanceKey)) {
        if (lookTarget != null && lookTarget != orientationTarget && lookTarget != lance) {
          playableAreaReference = ResolveVerifiedOrientationTargetPosition(lookTarget, $"PlayableRef.{lookTarget.name}");
        } else if (HasSavedOriginalPositions() && !IsUnplacedGeneratedLance(lance)) {
          playableAreaReference = ResolveVerifiedOrientationTargetPosition(lance, $"PlayableRef.{lance.name}");
        }
      }

      Vector3 validOrientationTargetPosition = ResolveVerifiedOrientationTargetPosition(orientationTarget, $"OrientationTarget.{orientationTarget.name}");

      List<GameObject> spawnPoints = lance.FindAllContains("SpawnPoint");
      if (TrySpawnMembersFromNavigationPool(spawnPoints, validOrientationTargetPosition)) {
        invalidSpawnLocations.Clear();
        return;
      }

      lance.transform.position = validOrientationTargetPosition;
      foreach (GameObject spawnPoint in spawnPoints) {
        bool success = SpawnLanceMember(spawnPoint, validOrientationTargetPosition, lookTarget, lookDirection);
        if (!success) break;
      }

      invalidSpawnLocations.Clear();
    }

    private bool TrySpawnMembersFromNavigationPool(List<GameObject> spawnPoints, Vector3 orientationTargetPosition) {
      if (spawnPoints == null || spawnPoints.Count == 0 || orientationTargetPosition == Vector3.zero) return false;

      Vector3 primaryReachTarget = orientationTargetPosition;
      Vector3? secondaryReachTarget = null;
      if (IsLancePlayerLance(lanceKey)) {
        if (playableAreaReference != Vector3.zero && playableAreaReference.DistanceFlat(orientationTargetPosition) > 1f) {
          secondaryReachTarget = playableAreaReference;
        }
      } else {
        if (!ResolveLanceReachabilityTargets(lanceKey, orientationTargetPosition, out primaryReachTarget, out secondaryReachTarget)) {
          primaryReachTarget = orientationTargetPosition;
        }
      }

      List<Vector3> reachableHexes = new List<Vector3>(1024);
      if (!PathFinderManager.Instance.TryGetReachableHexes(primaryReachTarget, reachableHexes)) {
        return false;
      }

      // Capture look target position before staging off-map (handles self-targeting where lookTarget == lance)
      Vector3 capturedLookTargetPos = (lookTarget != null && lookTarget != lance)
        ? lookTarget.transform.position
        : orientationTargetPosition;

      bool committed = false;
      try {
        Vector3 offMapStaging = new Vector3(10000f, 0f, 10000f);
        lance.transform.position = offMapStaging;
        for (int i = 0; i < spawnPoints.Count; i++) {
          spawnPoints[i].transform.position = offMapStaging;
        }

        List<Vector3> placed = new List<Vector3>(spawnPoints.Count);
        HashSet<Vector3> tried = new HashSet<Vector3>();
        List<Vector3> ringCandidates = new List<Vector3>(256);

        float minDist = mustBeBeyondDistance;
        float maxDist = mustBeWithinDistance;
        int nextMember = 0;
        bool requireNonTrivialSecondary = secondaryReachTarget.HasValue;
        int probeBudget = 180;

        for (int widen = 0; widen < 12 && nextMember < spawnPoints.Count && probeBudget > 0; widen++) {
          ringCandidates.Clear();
          float minSqr = minDist * minDist;
          float maxSqr = maxDist * maxDist;

          for (int i = 0; i < reachableHexes.Count; i++) {
            Vector3 hex = reachableHexes[i];
            if (tried.Contains(hex)) continue;
            float dx = hex.x - orientationTargetPosition.x;
            float dz = hex.z - orientationTargetPosition.z;
            float distSqr = (dx * dx) + (dz * dz);
            if (distSqr >= minSqr && distSqr <= maxSqr) {
              ringCandidates.Add(hex);
            }
          }

          ringCandidates.Shuffle();
          for (int i = 0; i < ringCandidates.Count && nextMember < spawnPoints.Count && probeBudget > 0; i++) {
            Vector3 hex = ringCandidates[i];
            if (!tried.Add(hex)) continue;
            if (IsTooCloseToPlacedHexes(hex, placed)) continue;

            GameObject sp = spawnPoints[nextMember];
            if (hex.IsTooCloseToAnotherSpawn(sp)) continue;
            probeBudget--;
            if (!PathFinderManager.Instance.IsHexValidForSpawnSession(
              hex,
              primaryReachTarget,
              secondaryReachTarget,
              ignoreSpawnGo: sp,
              requireNonTrivialPrimary: true,
              requireNonTrivialSecondary: requireNonTrivialSecondary)) {
              continue;
            }

            sp.transform.position = hex;
            RotateSpawnToPosition(sp, capturedLookTargetPos, lookDirection);
            placed.Add(hex);
            nextMember++;
          }

          minDist = Mathf.Max(10f, minDist - 25f);
          maxDist = Mathf.Min(700f, maxDist + 50f);
        }

        if (nextMember < spawnPoints.Count) {
          return false;
        }

        // Restore lance root to orientationTargetPosition (matching existing contract) while preserving placed child world positions
        SetLanceRootPreservingChildren(lance, orientationTargetPosition, spawnPoints);
        Main.Logger.Log("[SpawnLanceMembersAroundTarget] Lance spawn complete");
        committed = true;
        return true;
      } finally {
        if (!committed) {
          RestoreSpawnPositions(lance);
        }
      }
    }

    private static void RotateSpawnToPosition(GameObject focus, Vector3 targetPos, LookDirection direction) {
      Vector3 focusPos = focus.transform.position;
      if (direction == LookDirection.AWAY_FROM_TARGET) {
        Vector3 awayPos = focusPos - (targetPos - focusPos);
        focus.transform.LookAt(new Vector3(awayPos.x, focusPos.y, awayPos.z));
      } else {
        focus.transform.LookAt(new Vector3(targetPos.x, focusPos.y, targetPos.z));
      }
    }

    protected override bool GetObjectReferences() {
      this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out lance);
      this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget);
      this.EncounterRules.ObjectLookup.TryGetValue(lookTargetKey, out lookTarget);

      if (lance == null) {
        Main.Logger.LogWarning($"[SpawnLanceMembersAroundTarget] Object reference for target '{lanceKey}' is null. This will be handled gracefully.");
        return false;
      }

      if (orientationTarget == null) {
        Main.Logger.LogWarning($"[SpawnLanceMembersAroundTarget] Object reference for orientation target '{orientationTargetKey}' is null. This will be handled gracefully.");
        return false;
      }

      if (lookTarget == null) {
        Main.Logger.LogWarning($"[SpawnLanceMembersAroundTarget] Object reference for look target '{lookTarget}' is null. This will be handled gracefully.");
        return false;
      }

      return true;
    }

    public bool SpawnLanceMember(GameObject spawnPoint, Vector3 orientationTargetPosition, GameObject lookTarget, LookDirection lookDirection) {
      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
      MissionControl encounterManager = MissionControl.Instance;

      if (TotalAttemptCount >= TotalAttemptMax) {
        HandleFallback(this.payload, this.lanceKey, this.orientationTargetKey);
        return false;
      }

      Vector3 newSpawnPosition = GetRandomPositionFromTarget(orientationTargetPosition, mustBeBeyondDistance, mustBeWithinDistance);
      Vector3 pathfindTarget = IsLancePlayerLance(lanceKey) ? orientationTargetPosition : Vector3.zero;
      bool foundSpawn = TryGetClosestValidPathFindingHex(spawnPoint, newSpawnPosition, $"NewRandomSpawnPositionFromOrientationTarget.{orientationTarget.name}", pathfindTarget, out newSpawnPosition, 2);

      if (foundSpawn && encounterManager.EncounterLayerData.IsInEncounterBounds(newSpawnPosition)) {
        if (!IsWithinDistanceOfInvalidPosition(newSpawnPosition) && !newSpawnPosition.IsTooCloseToAnotherSpawn(spawnPoint)) {
          spawnPoint.transform.position = newSpawnPosition;

          if (lookDirection == LookDirection.TOWARDS_TARGET) {
            RotateToTarget(spawnPoint, lookTarget);
          } else {
            RotateAwayFromTarget(spawnPoint, lookTarget);
          }

          bool validForPlayableArea = (playableAreaReference == Vector3.zero)
            || (playableAreaReference.DistanceFlat(orientationTargetPosition) <= 1f)
            || IsSpawnValid(spawnPoint, playableAreaReference);

          if (!IsSpawnValid(spawnPoint, orientationTargetPosition) || !validForPlayableArea) {
            CheckAttempts();
            return SpawnLanceMember(spawnPoint, orientationTargetPosition, lookTarget, lookDirection);
          } else {
            invalidSpawnLocations.Add(newSpawnPosition);
            AttemptCount = 0;
            Main.Logger.Log("[SpawnLanceMembersAroundTarget] Lance member spawn complete");
          }
        } else {
          Main.LogDebugWarning("[SpawnLanceMembersAroundTarget] Cannot spawn a lance member on an invalid spawn. Finding new spawn point.");
          CheckAttempts();
          return SpawnLanceMember(spawnPoint, orientationTargetPosition, lookTarget, lookDirection);
        }
      } else {
        Main.LogDebugWarning("[SpawnLanceMembersAroundTarget] Selected lance spawn point is invalid or outside of the boundary. Select a new lance spawn point.");
        CheckAttempts();
        return SpawnLanceMember(spawnPoint, orientationTargetPosition, lookTarget, lookDirection);
      }

      return true;
    }

    private bool IsWithinDistanceOfInvalidPosition(Vector3 newSpawn) {
      foreach (Vector3 invalidSpawn in invalidSpawnLocations) {
        Vector3 vectorToInvalidSpawn = newSpawn - invalidSpawn;
        vectorToInvalidSpawn.y = 0;
        float distanceToInvalidSpawn = vectorToInvalidSpawn.magnitude;
        if (distanceToInvalidSpawn < minDistanceToSpawnFromInvalidSpawn) return true;
      }
      return false;
    }

    private void CheckAttempts() {
      AttemptCount++;
      TotalAttemptCount++;

      if (AttemptCount > AttemptCountMax) {
        AttemptCount = 0;
        Main.Logger.Log($"[SpawnLanceMembersAroundTarget] Cannot find a suitable lance member spawn within the boundaries of {mustBeBeyondDistance} and {mustBeWithinDistance}. Widening search");
        mustBeBeyondDistance -= 10;
        if (mustBeBeyondDistance <= 10) mustBeBeyondDistance = 10;
        mustBeWithinDistance += 25;
        if (mustBeWithinDistance > 700) mustBeWithinDistance = 700;
      }
    }
  }
}