using UnityEngine;

using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Designed;
using BattleTech.Framework;
using HBS.Collections;

using MissionControl.Rules;

namespace MissionControl.Logic {
  public abstract class SpawnLanceLogic : SpawnLogic {
    public enum WithinOrBeyondDistanceType {
      NONE, MUST_BE_WITHIN, MUST_BE_BEYOND, BOTH
    };
    protected float minDistanceToSpawnFromInvalidSpawn = 10f;
    private List<string> softAvoidTargetKeys;
    private List<string> hardAvoidTargetKeys;
    private float hardAvoidRegionMargin = 24f;
    private string requiredEnabledObjectKey;
    private string reachabilityTargetKey;
    protected int maxWidenStepsOverride = -1;
    protected bool disallowClosestToBandFallback = false;

    public SpawnLanceLogic(EncounterRules encounterRules) : base(encounterRules) { }

    public SpawnLanceLogic WithSoftAvoidTargetKeys(params string[] targetKeys) {
      if (targetKeys == null || targetKeys.Length == 0) return this;
      if (softAvoidTargetKeys == null) {
        softAvoidTargetKeys = new List<string>(targetKeys.Length);
      }
      for (int i = 0; i < targetKeys.Length; i++) {
        if (!string.IsNullOrEmpty(targetKeys[i]) && !softAvoidTargetKeys.Contains(targetKeys[i])) {
          softAvoidTargetKeys.Add(targetKeys[i]);
        }
      }
      return this;
    }

    public SpawnLanceLogic WithHardAvoidTargetKeys(params string[] targetKeys) {
      if (targetKeys == null || targetKeys.Length == 0) return this;
      if (hardAvoidTargetKeys == null) {
        hardAvoidTargetKeys = new List<string>(targetKeys.Length);
      }
      for (int i = 0; i < targetKeys.Length; i++) {
        if (!string.IsNullOrEmpty(targetKeys[i]) && !hardAvoidTargetKeys.Contains(targetKeys[i])) {
          hardAvoidTargetKeys.Add(targetKeys[i]);
        }
      }
      return this;
    }

    public SpawnLanceLogic WithRequiredEnabledObjectKey(string objectKey) {
      requiredEnabledObjectKey = objectKey;
      return this;
    }

    public SpawnLanceLogic WithReachabilityTargetKey(string targetKey) {
      reachabilityTargetKey = targetKey;
      return this;
    }

    public SpawnLanceLogic WithStrictDistanceBand(int maxWidenSteps) {
      maxWidenStepsOverride = Math.Max(0, maxWidenSteps);
      disallowClosestToBandFallback = true;
      return this;
    }

    protected bool IsLanceEligibleToMove(GameObject lance) {
      if (lance == null) return false;
      if (PathFinderManager.Instance.IsLanceExcludedFromSpawnSession(lance)) {
        Main.LogDebug($"[{this.GetType().Name}] Skipping session-excluded lance '{lance.name}'.");
        return false;
      }

      EncounterObjectGameLogic lanceObj = lance.GetComponent<EncounterObjectGameLogic>();
      if (lanceObj != null && IsEffectivelyFinished(lanceObj)) {
        Main.LogDebug($"[{this.GetType().Name}] Skipping contract-disabled or finished lance '{lance.name}'.");
        return false;
      }

      if (!string.IsNullOrEmpty(requiredEnabledObjectKey)) {
        if (this.EncounterRules?.ObjectLookup == null
            || !this.EncounterRules.ObjectLookup.TryGetValue(requiredEnabledObjectKey, out GameObject requiredGo)
            || requiredGo == null
            || IsEffectivelyFinished(requiredGo.GetComponent<EncounterObjectGameLogic>())) {
          Main.LogDebug($"[{this.GetType().Name}] Skipping lance '{lance.name}' because required object '{requiredEnabledObjectKey}' is disabled or missing.");
          return false;
        }
      }

      return true;
    }

    protected bool BeginLocalSpawnSessionIfNeeded() {
      if (PathFinderManager.Instance.IsSpawnSessionActive) return false;
      PathFinderManager.Instance.BeginSpawnSession();
      return true;
    }

    protected void EndLocalSpawnSessionIfNeeded(bool startedLocal) {
      if (startedLocal) {
        PathFinderManager.Instance.EndSpawnSession();
      }
    }

    protected void RunFallbackSpawn(RunPayload payload, string lanceKey, string orientationTargetKey) {
      SpawnLanceAnywhere spawnAnywhere = new SpawnLanceAnywhere(EncounterRules, lanceKey, orientationTargetKey);
      if (softAvoidTargetKeys != null && softAvoidTargetKeys.Count > 0) {
        spawnAnywhere.WithSoftAvoidTargetKeys(softAvoidTargetKeys.ToArray());
      }
      if (hardAvoidTargetKeys != null && hardAvoidTargetKeys.Count > 0) {
        spawnAnywhere.WithHardAvoidTargetKeys(hardAvoidTargetKeys.ToArray());
      }
      if (!string.IsNullOrEmpty(reachabilityTargetKey)) {
        spawnAnywhere.WithReachabilityTargetKey(reachabilityTargetKey);
      }
      if (!string.IsNullOrEmpty(requiredEnabledObjectKey)) {
        spawnAnywhere.WithRequiredEnabledObjectKey(requiredEnabledObjectKey);
      }
      spawnAnywhere.Run(payload);
    }

    public virtual string TargetLanceKey => null;

    public virtual void RestoreOriginalLanceSpawn() {
      if (string.IsNullOrEmpty(TargetLanceKey)) return;
      if (!HasSavedOriginalPositions()) return;
      if (this.EncounterRules.ObjectLookup.TryGetValue(TargetLanceKey, out GameObject lance) && lance != null) {
        if (IsUnplacedGeneratedLance(lance)) return;
        RestoreSpawnPositions(lance);
        RefreshRestoredLanceAnchor(lance);
      }
    }

    protected void RefreshRestoredLanceAnchor(GameObject lance) {
      if (lance == null) return;
      if (TryComputeInBoundsLanceCentroid(lance, MissionControl.Instance.EncounterLayerData, out Vector3 restoredCentroid)) {
        PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, restoredCentroid);
      } else {
        PathFinderManager.Instance.RemovePlacedLanceAnchor(lance);
      }
    }

    protected Vector3 ResolveVerifiedOrientationTargetPosition(GameObject orientationTarget, string keyPrefix) {
      if (orientationTarget == null) return Vector3.zero;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      Vector3 connectivityRef = (EncounterRules.SpawnerPlayerLanceGo != null && orientationTarget != EncounterRules.SpawnerPlayerLanceGo)
        ? EncounterRules.SpawnerPlayerLanceGo.transform.position.GetClosestHexLerpedPointOnGrid()
        : Vector3.zero;
      if (TryFindVerifiedAnchor(orientationTarget, keyPrefix, encounterLayerData, connectivityRef, out Vector3 verifiedAnchor)) {
        return verifiedAnchor;
      }
      return orientationTarget.transform.position.GetClosestHexLerpedPointOnGrid();
    }

    protected void HandleFallback(RunPayload payload, string lanceKey, string orientationTargetKey) {
      HandleFallback(payload, lanceKey, orientationTargetKey, preferNearTargetFallback: false, fallbackLookDirection: LookDirection.TOWARDS_TARGET, fallbackLookTargetKey: null);
    }

    protected void HandleFallback(RunPayload payload, string lanceKey, string orientationTargetKey, bool preferNearTargetFallback, LookDirection fallbackLookDirection, string fallbackLookTargetKey = null) {
      this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out GameObject lance);
      if (IsUnplacedGeneratedLance(lance)) {
        if (this is SpawnLanceAnywhere) {
          Main.Logger.LogWarning($"[{this.GetType().Name}] Generated lance '{lanceKey}' exhausted fallback attempts. Attempting placement around a verified in-bounds anchor near '{orientationTargetKey}'.");
          PlaceGeneratedLanceAtSafeFallback(lanceKey, orientationTargetKey);
        } else if (preferNearTargetFallback) {
          Main.Logger.LogWarning($"[{this.GetType().Name}] Generated lance '{lanceKey}' exhausted attempts. Attempting near-target anchor placement around '{orientationTargetKey}'.");
          if (!PlaceGeneratedLanceAtSafeFallback(lanceKey, orientationTargetKey, restrictToTargetArea: true)) {
            if (lance != null) {
              RestoreSpawnPositions(lance);
            }
            Main.LogDebug($"[{this.GetType().Name}] Near-target anchor placement failed. Falling back to 'SpawnAnywhere' profile.");
            RunFallbackSpawn(payload, lanceKey, orientationTargetKey);
          }
        } else {
          if (lance != null) {
            RestoreSpawnPositions(lance);
          }
          Main.LogDebug($"[{this.GetType().Name}] Cannot find valid spawn. Spawning with 'SpawnAnywhere' profile.");
          RunFallbackSpawn(payload, lanceKey, orientationTargetKey);
        }
      } else if (lance != null) {
        RestoreSpawnPositions(lance);
        RefreshRestoredLanceAnchor(lance);
        Main.LogDebug($"[{this.GetType().Name}] Cannot find valid spawn. Spawning at vanilla location for the encounter");
      }

      string effectiveLookTargetKey = !string.IsNullOrEmpty(fallbackLookTargetKey) ? fallbackLookTargetKey : orientationTargetKey;
      if (lance != null && lance.activeInHierarchy && !string.IsNullOrEmpty(effectiveLookTargetKey)) {
        GameObject lookTargetGo = null;
        this.EncounterRules?.ObjectLookup?.TryGetValue(effectiveLookTargetKey, out lookTargetGo);
        if (lookTargetGo != null && !AreTransformsRelated(lookTargetGo, lance)) {
          if (fallbackLookDirection == LookDirection.AWAY_FROM_TARGET) {
            LookAwayFromTarget lookAwayFromTarget = new LookAwayFromTarget(this.EncounterRules, lanceKey, effectiveLookTargetKey, true);
            lookAwayFromTarget.Run(payload);
          } else {
            LookAtTarget lookAtTarget = new LookAtTarget(this.EncounterRules, lanceKey, effectiveLookTargetKey, true);
            lookAtTarget.Run(payload);
          }
        }
      }
    }

    private const int MAX_RING_FALLBACK_TERRAIN_PROBES = 400;
    private const int MAX_RING_FALLBACK_PATHFIND_CHECKS = 80;
    private const int MAX_BOUNDARY_FALLBACK_TERRAIN_PROBES = 400;
    private const int MAX_BOUNDARY_FALLBACK_PATHFIND_CHECKS = 120;

    private bool PlaceGeneratedLanceAtSafeFallback(string lanceKey, string orientationTargetKey, bool restrictToTargetArea = false) {
      if (!this.EncounterRules.ObjectLookup.TryGetValue(lanceKey, out GameObject lance) || lance == null) return false;

      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      List<Vector3> candidateAnchors = new List<Vector3>();
      bool isHostile = IsLanceHostileToPlayer(lance, lanceKey);

      Vector3 actualPlayerPos = Vector3.zero;
      Vector3 validPlayerAnchor = Vector3.zero;
      bool hasValidPlayerAnchor = false;
      if (EncounterRules.SpawnerPlayerLanceGo != null) {
        actualPlayerPos = EncounterRules.SpawnerPlayerLanceGo.transform.position.GetClosestHexLerpedPointOnGrid();
        hasValidPlayerAnchor = TryFindVerifiedAnchor(EncounterRules.SpawnerPlayerLanceGo, "FallbackAnchor.PlayerLance", encounterLayerData, Vector3.zero, out validPlayerAnchor);
      }

      Vector3 verifiedPlayerTarget = hasValidPlayerAnchor ? validPlayerAnchor : actualPlayerPos;

      Vector3 actualOrientationPos = Vector3.zero;
      Vector3 validOrientationAnchor = Vector3.zero;
      bool hasValidOrientationAnchor = false;
      GameObject orientationTarget = null;
      if (!string.IsNullOrEmpty(orientationTargetKey)
          && this.EncounterRules.ObjectLookup.TryGetValue(orientationTargetKey, out orientationTarget)
          && orientationTarget != null) {
        actualOrientationPos = orientationTarget.transform.position.GetClosestHexLerpedPointOnGrid();
        hasValidOrientationAnchor = TryFindVerifiedAnchor(orientationTarget, $"FallbackAnchor.{orientationTarget.name}", encounterLayerData, verifiedPlayerTarget, out validOrientationAnchor);
        if (hasValidOrientationAnchor) {
          candidateAnchors.Add(validOrientationAnchor);
        }
      }

      // Never centre a hostile fallback search directly on the player anchor when avoiding player hot-drops
      if (!isHostile && hasValidPlayerAnchor && !candidateAnchors.Contains(validPlayerAnchor)) {
        candidateAnchors.Add(validPlayerAnchor);
      }

      CandidateSpacingContext spacingContext = BuildCandidateSpacingContext(lance, lanceKey, orientationTarget, orientationTargetKey);

      Vector3 verifiedOrientationTarget = hasValidOrientationAnchor ? validOrientationAnchor : actualOrientationPos;
      bool isPlayerLance = IsLancePlayerLance(lanceKey);
      Vector3 reachabilityTarget = isPlayerLance
        ? (verifiedOrientationTarget != Vector3.zero ? verifiedOrientationTarget : verifiedPlayerTarget)
        : (verifiedPlayerTarget != Vector3.zero ? verifiedPlayerTarget : verifiedOrientationTarget);
      Vector3 secondaryReachabilityTarget = (!isPlayerLance && hasValidOrientationAnchor && validOrientationAnchor != reachabilityTarget)
        ? validOrientationAnchor
        : Vector3.zero;

      List<GameObject> spawnPoints = lance.FindAllContains("SpawnPoint");
      if (spawnPoints.Count == 0) return false;

      Vector3 offMapStaging = new Vector3(10000f, 0f, 10000f);
      bool committed = false;

      try {
        // Deterministic, strictly budgeted search over nearest-first anchor rings and evenly distributed axial boundary hexes
        // Move generated lance members off-map while probing so vacated placeholder transforms do not block sibling placement
        StageLanceOffMap(lance, spawnPoints, offMapStaging);

        EncounterBoundaryChunkGameLogic chunkBoundary = encounterLayerData != null ? encounterLayerData.encounterBoundaryChunk : null;
        bool hasBoundaryRect = chunkBoundary.TryGetSafeBoundaryRects(out Rect boundaryRect, out _);

        List<Vector3> scanCenters = new List<Vector3>();
        foreach (Vector3 anchor in candidateAnchors) {
          if (!scanCenters.Contains(anchor)) scanCenters.Add(anchor);
        }
        if (!isHostile && reachabilityTarget != Vector3.zero && !scanCenters.Contains(reachabilityTarget)) {
          scanCenters.Add(reachabilityTarget);
        }
        if (!restrictToTargetArea && hasBoundaryRect) {
          Vector3 boundaryCenter = new Vector3(boundaryRect.center.x, 0f, boundaryRect.center.y).GetClosestHexLerpedPointOnGrid();
          if (!scanCenters.Contains(boundaryCenter)) scanCenters.Add(boundaryCenter);
        }

        if (TryPlaceGeneratedFallbackWithContext(
          combatState, encounterLayerData, lance, spawnPoints, scanCenters, restrictToTargetArea, hasBoundaryRect, boundaryRect,
          reachabilityTarget, secondaryReachabilityTarget, spacingContext, enforceHardExclusions: true, enforceHardPlayerClearance: true)) {
          committed = true;
          return true;
        }

        // Last-resort emergency relaxation only on the final unrestricted fallback (preserve 200m player clearance if possible)
        if (!restrictToTargetArea && spacingContext != null && spacingContext.HasHardExclusions) {
          Main.Logger.LogWarning($"[{this.GetType().Name}] Generated lance '{lanceKey}' exhausted strict hard-exclusion fallback. Attempting emergency relaxation while preserving player clearance.");
          StageLanceOffMap(lance, spawnPoints, offMapStaging);
          if (TryPlaceGeneratedFallbackWithContext(
            combatState, encounterLayerData, lance, spawnPoints, scanCenters, restrictToTargetArea: false, hasBoundaryRect, boundaryRect,
            reachabilityTarget, secondaryReachabilityTarget, spacingContext, enforceHardExclusions: false, enforceHardPlayerClearance: true)) {
            committed = true;
            return true;
          }

          Main.Logger.LogWarning($"[{this.GetType().Name}] Generated lance '{lanceKey}' exhausted player-clearance fallback. Attempting final unconstrained emergency placement.");
          StageLanceOffMap(lance, spawnPoints, offMapStaging);
          if (TryPlaceGeneratedFallbackWithContext(
            combatState, encounterLayerData, lance, spawnPoints, scanCenters, restrictToTargetArea: false, hasBoundaryRect, boundaryRect,
            reachabilityTarget, secondaryReachabilityTarget, spacingContext: null, enforceHardExclusions: false, enforceHardPlayerClearance: false)) {
            committed = true;
            return true;
          }
        }

        Main.Logger.LogError($"[{this.GetType().Name}] Could not place generated lance '{lanceKey}' on distinct reachable in-bounds hexes.");
        return false;
      } finally {
        if (!committed) {
          RestoreSpawnPositions(lance);
        }
      }
    }

    private bool TryPlaceGeneratedFallbackWithContext(
      CombatGameState combatState,
      EncounterLayerData encounterLayerData,
      GameObject lance,
      List<GameObject> spawnPoints,
      List<Vector3> scanCenters,
      bool restrictToTargetArea,
      bool hasBoundaryRect,
      Rect boundaryRect,
      Vector3 reachabilityTarget,
      Vector3 secondaryReachabilityTarget,
      CandidateSpacingContext spacingContext,
      bool enforceHardExclusions,
      bool enforceHardPlayerClearance
    ) {
      int nextMemberIdx = 0;
      HashSet<Vector3> visitedHexes = new HashSet<Vector3>();
      int ringTerrainProbeBudget = MAX_RING_FALLBACK_TERRAIN_PROBES;
      int ringPathfindBudget = MAX_RING_FALLBACK_PATHFIND_CHECKS;

      for (int centerIdx = 0; centerIdx < scanCenters.Count; centerIdx++) {
        if (ringTerrainProbeBudget <= 0 || ringPathfindBudget <= 0) break;

        Vector3 center = scanCenters[centerIdx];
        int centersRemaining = scanCenters.Count - centerIdx;
        int centerTerrainBudget = Math.Max(1, ringTerrainProbeBudget / centersRemaining);
        int centerPathfindBudget = Math.Max(1, ringPathfindBudget / centersRemaining);
        int terrainBefore = centerTerrainBudget;
        int pathfindBefore = centerPathfindBudget;

        List<Vector3> ringHexes = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(center, 20);
        ringHexes.Sort((a, b) => (a - center).sqrMagnitude.CompareTo((b - center).sqrMagnitude));
        bool done = TryCollectFallbackHexes(combatState, encounterLayerData, spawnPoints, ref nextMemberIdx, ringHexes, visitedHexes, reachabilityTarget, secondaryReachabilityTarget, ref centerTerrainBudget, ref centerPathfindBudget, spacingContext, enforceHardExclusions, enforceHardPlayerClearance);
        ringTerrainProbeBudget -= (terrainBefore - centerTerrainBudget);
        ringPathfindBudget -= (pathfindBefore - centerPathfindBudget);
        if (done) {
          SetLanceRootPreservingChildren(lance, spawnPoints[0].transform.position, spawnPoints);
          if (TryComputeInBoundsLanceCentroid(lance, encounterLayerData, out Vector3 fallbackCentroid)) {
            PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, fallbackCentroid);
          }
          return true;
        }
      }

      if (!restrictToTargetArea && hasBoundaryRect) {
        List<Vector3> allBoundaryHexes = EnumerateBoundaryHexes(combatState.HexGrid, boundaryRect);
        if (allBoundaryHexes.Count > 0) {
          int terrainProbeBudget = MAX_BOUNDARY_FALLBACK_TERRAIN_PROBES;
          int boundaryPathfindBudget = MAX_BOUNDARY_FALLBACK_PATHFIND_CHECKS;
          int step = PickCoprimeStep(allBoundaryHexes.Count);
          int idx = 0;

          for (int probed = 0; probed < allBoundaryHexes.Count && terrainProbeBudget > 0 && boundaryPathfindBudget > 0 && nextMemberIdx < spawnPoints.Count; probed++) {
            Vector3 hex = allBoundaryHexes[idx].GetClosestHexLerpedPointOnGrid();
            idx = (idx + step) % allBoundaryHexes.Count;

            if (!visitedHexes.Add(hex)) continue;
            if (!encounterLayerData.IsInEncounterBounds(hex)) continue;
            if (IsFallbackHexHardExcluded(hex, spacingContext, enforceHardExclusions, enforceHardPlayerClearance)) continue;

            terrainProbeBudget--;
            if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex)) continue;

            GameObject spawnPoint = spawnPoints[nextMemberIdx];
            if (hex.IsTooCloseToAnotherSpawn(spawnPoint)) continue;

            if (!IsFallbackHexReachable(spawnPoint, hex, reachabilityTarget, secondaryReachabilityTarget, ref boundaryPathfindBudget)) continue;

            spawnPoint.transform.position = hex;
            nextMemberIdx++;

            if (nextMemberIdx < spawnPoints.Count && terrainProbeBudget > 0 && boundaryPathfindBudget > 0) {
              // Once we find a reachable landmass, check immediate surrounding hexes first for the rest of the lance
              int localTerrainBudget = Math.Min(terrainProbeBudget, 60);
              int localPathfindBudget = Math.Min(boundaryPathfindBudget, 24);
              List<Vector3> localHexes = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(hex, 5);
              localHexes.Sort((a, b) => (a - hex).sqrMagnitude.CompareTo((b - hex).sqrMagnitude));
              int terrainBefore = localTerrainBudget;
              int pathfindBefore = localPathfindBudget;
              bool done = TryCollectFallbackHexes(combatState, encounterLayerData, spawnPoints, ref nextMemberIdx, localHexes, visitedHexes, reachabilityTarget, secondaryReachabilityTarget, ref localTerrainBudget, ref localPathfindBudget, spacingContext, enforceHardExclusions, enforceHardPlayerClearance);
              terrainProbeBudget -= (terrainBefore - localTerrainBudget);
              boundaryPathfindBudget -= (pathfindBefore - localPathfindBudget);
              if (done) {
                SetLanceRootPreservingChildren(lance, spawnPoints[0].transform.position, spawnPoints);
                if (TryComputeInBoundsLanceCentroid(lance, encounterLayerData, out Vector3 fallbackCentroid)) {
                  PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, fallbackCentroid);
                }
                return true;
              }
            }
          }

          if (nextMemberIdx >= spawnPoints.Count) {
            SetLanceRootPreservingChildren(lance, spawnPoints[0].transform.position, spawnPoints);
            if (TryComputeInBoundsLanceCentroid(lance, encounterLayerData, out Vector3 fallbackCentroid)) {
              PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, fallbackCentroid);
            }
            return true;
          }
        }
      }

      return false;
    }

    private static bool IsFallbackHexHardExcluded(
      Vector3 hex,
      CandidateSpacingContext spacingContext,
      bool enforceHardExclusions,
      bool enforceHardPlayerClearance
    ) {
      if (spacingContext == null) return false;
      if (enforceHardPlayerClearance && spacingContext.HardPlayerMinDistSqr > 0f && spacingContext.PlayerPoints != null && spacingContext.PlayerPoints.Count > 0) {
        if (GetMinFlatDistSqr(hex, spacingContext.PlayerPoints) < spacingContext.HardPlayerMinDistSqr) {
          return true;
        }
      }
      if (enforceHardExclusions && spacingContext.HardExclusions != null) {
        for (int i = 0; i < spacingContext.HardExclusions.Count; i++) {
          HardClearanceZone zone = spacingContext.HardExclusions[i];
          float dx = hex.x - zone.Center.x;
          float dz = hex.z - zone.Center.z;
          if ((dx * dx) + (dz * dz) < zone.RadiusSqr) {
            return true;
          }
        }
      }
      return false;
    }

    private bool IsFallbackHexReachable(
      GameObject spawnPoint,
      Vector3 hex,
      Vector3 primaryTarget,
      Vector3 secondaryTarget,
      ref int remainingPathfindBudget
    ) {
      if (remainingPathfindBudget <= 0) return false;
      UnitType memberUnitType = GetSpawnPointUnitType(spawnPoint);

      if (PathFinderManager.Instance.IsSpawnSessionActive) {
        remainingPathfindBudget--;
        Vector3? secondary = (secondaryTarget != Vector3.zero) ? (Vector3?)secondaryTarget : null;
        return PathFinderManager.Instance.IsHexValidForSpawnSession(
          hex,
          primaryTarget,
          secondary,
          ignoreSpawnGo: spawnPoint,
          requireNonTrivialPrimary: true,
          requireNonTrivialSecondary: secondary.HasValue,
          unitType: memberUnitType
        );
      }

      if (memberUnitType == UnitType.Vehicle) {
        CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
        if (combatState != null && !PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex, UnitType.Vehicle)) {
          return false;
        }
      }

      remainingPathfindBudget--;
      if (!PathFinderManager.Instance.IsSpawnValid(spawnPoint, hex, primaryTarget, UnitType.Mech, spawnPoint.name)) {
        return false;
      }

      if (secondaryTarget != Vector3.zero) {
        if (remainingPathfindBudget <= 0) return false;
        remainingPathfindBudget--;
        if (!PathFinderManager.Instance.IsSpawnValid(spawnPoint, hex, secondaryTarget, UnitType.Mech, spawnPoint.name)) {
          return false;
        }
      }

      return true;
    }

    private const int MIN_PLAYABLE_ANCHOR_COMPONENT_HEXES = 20;

    private bool TryFindVerifiedAnchor(GameObject targetGo, string keyPrefix, EncounterLayerData encounterLayerData, Vector3 connectivityReference, out Vector3 verifiedAnchor) {
      verifiedAnchor = Vector3.zero;
      if (targetGo == null) return false;

      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
      List<Vector3> componentScratch = new List<Vector3>(256);

      // For a lance, prefer an actual child spawn point that is on the playable landmass (not an isolated courtyard/ledge)
      List<GameObject> childSpawnPoints = targetGo.FindAllContains("SpawnPoint");
      Vector3 bestFallbackCandidate = Vector3.zero;
      int bestFallbackComponentSize = -1;

      bool EvaluateAnchorCandidate(GameObject ownerGo, Vector3 candidatePos) {
        if (!encounterLayerData.IsInEncounterBounds(candidatePos)) return false;
        if (!PathFinderManager.Instance.HasValidPathNodeAndNeighbours(combatState, candidatePos, UnitType.Mech)) return false;

        if (connectivityReference != Vector3.zero) {
          // Use session navigation map without unit-occupancy filtering so an active turret next to a PlotBase
          // does not reject the plot reference anchor, while still requiring a non-trivial path to connectivityReference
          if (PathFinderManager.Instance.TryCanReachTargetInSession(
            candidatePos,
            connectivityReference,
            allowTargetZoneFallback: true,
            requireNonTrivialPath: true,
            out bool reachableInSession)) {
            return reachableInSession;
          }

          return PathFinderManager.Instance.IsSpawnValid(ownerGo, candidatePos, connectivityReference, UnitType.Mech, keyPrefix);
        }

        // Without a connectivity reference, prefer a hex on a playable landmass (>= 20 hexes);
        // if no session nav map is active, accept the first locally walkable candidate immediately
        if (!PathFinderManager.Instance.TryGetReachableHexes(candidatePos, componentScratch, allowTargetZoneFallback: false)) {
          return true;
        }

        int compSize = componentScratch.Count;
        if (compSize > bestFallbackComponentSize) {
          bestFallbackComponentSize = compSize;
          bestFallbackCandidate = candidatePos;
        }

        return compSize >= MIN_PLAYABLE_ANCHOR_COMPONENT_HEXES;
      }

      foreach (GameObject child in childSpawnPoints) {
        Vector3 childPos = child.transform.position.GetClosestHexLerpedPointOnGrid();
        if (EvaluateAnchorCandidate(child, childPos)) {
          verifiedAnchor = childPos;
          return true;
        }
      }

      // Check the target's own snapped hex directly
      Vector3 rootPos = targetGo.transform.position.GetClosestHexLerpedPointOnGrid();
      if (EvaluateAnchorCandidate(targetGo, rootPos)) {
        verifiedAnchor = rootPos;
        return true;
      }

      // Widen perimeter search around blocked/isolated plot footprints (radius 5 then radius 12 covers large urban bases),
      // with separate per-pass budgets so disconnected inner courtyards cannot starve the outer ring search
      Vector3 referenceTarget = (childSpawnPoints.Count > 0)
        ? childSpawnPoints[0].transform.position.GetClosestHexLerpedPointOnGrid()
        : rootPos;

      int[] searchRadii = new int[] { 5, 12 };
      int[] perPassBudgets = new int[] { 25, 25 };
      HashSet<Vector3> checkedHexes = new HashSet<Vector3>();

      for (int pass = 0; pass < searchRadii.Length; pass++) {
        List<Vector3> nearbyHexes = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(referenceTarget, searchRadii[pass]);
        nearbyHexes.Sort((a, b) => {
          float da = ((a.x - referenceTarget.x) * (a.x - referenceTarget.x)) + ((a.z - referenceTarget.z) * (a.z - referenceTarget.z));
          float db = ((b.x - referenceTarget.x) * (b.x - referenceTarget.x)) + ((b.z - referenceTarget.z) * (b.z - referenceTarget.z));
          return da.CompareTo(db);
        });

        int passChecks = 0;
        for (int i = 0; i < nearbyHexes.Count && passChecks < perPassBudgets[pass]; i++) {
          Vector3 hex = nearbyHexes[i].GetClosestHexLerpedPointOnGrid();
          if (!checkedHexes.Add(hex)) continue;
          if (!encounterLayerData.IsInEncounterBounds(hex)) continue;
          if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex)) continue;

          passChecks++;
          if (EvaluateAnchorCandidate(targetGo, hex)) {
            verifiedAnchor = hex;
            return true;
          }
        }
      }

      // Only degrade to largest local component when no connectivityReference was supplied
      if (connectivityReference == Vector3.zero && bestFallbackComponentSize >= 0) {
        verifiedAnchor = bestFallbackCandidate;
        return true;
      }

      return false;
    }

    private void StageLanceOffMap(GameObject lance, List<GameObject> spawnPoints, Vector3 offMapStaging) {
      lance.transform.position = offMapStaging;
      foreach (GameObject sp in spawnPoints) {
        sp.transform.position = offMapStaging;
      }
    }

    private bool TryCollectFallbackHexes(
      CombatGameState combatState,
      EncounterLayerData encounterLayerData,
      List<GameObject> spawnPoints,
      ref int nextMemberIdx,
      IEnumerable<Vector3> candidatePoints,
      HashSet<Vector3> visitedHexes,
      Vector3 reachabilityTarget,
      Vector3 secondaryReachabilityTarget,
      ref int remainingTerrainProbeBudget,
      ref int remainingPathfindBudget,
      CandidateSpacingContext spacingContext = null,
      bool enforceHardExclusions = true,
      bool enforceHardPlayerClearance = true
    ) {
      foreach (Vector3 rawPoint in candidatePoints) {
        if (nextMemberIdx >= spawnPoints.Count) return true;
        if (remainingTerrainProbeBudget <= 0 || remainingPathfindBudget <= 0) return false;

        Vector3 hex = rawPoint.GetClosestHexLerpedPointOnGrid();
        if (!visitedHexes.Add(hex)) continue;
        if (!encounterLayerData.IsInEncounterBounds(hex)) continue;
        if (IsFallbackHexHardExcluded(hex, spacingContext, enforceHardExclusions, enforceHardPlayerClearance)) continue;

        remainingTerrainProbeBudget--;
        if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex)) continue;

        GameObject spawnPoint = spawnPoints[nextMemberIdx];
        if (hex.IsTooCloseToAnotherSpawn(spawnPoint)) continue;

        if (!IsFallbackHexReachable(spawnPoint, hex, reachabilityTarget, secondaryReachabilityTarget, ref remainingPathfindBudget)) continue;

        spawnPoint.transform.position = hex;
        nextMemberIdx++;
      }

      return nextMemberIdx >= spawnPoints.Count;
    }

    private List<Vector3> EnumerateBoundaryHexes(HexGrid hexGrid, Rect boundaryRect) {
      List<Vector3> hexes = new List<Vector3>();
      Vector2 c0 = hexGrid.CartesianToHexAxial(new Vector3(boundaryRect.xMin, 0f, boundaryRect.yMin));
      Vector2 c1 = hexGrid.CartesianToHexAxial(new Vector3(boundaryRect.xMin, 0f, boundaryRect.yMax));
      Vector2 c2 = hexGrid.CartesianToHexAxial(new Vector3(boundaryRect.xMax, 0f, boundaryRect.yMin));
      Vector2 c3 = hexGrid.CartesianToHexAxial(new Vector3(boundaryRect.xMax, 0f, boundaryRect.yMax));

      int minQ = Mathf.FloorToInt(Mathf.Min(Mathf.Min(c0.x, c1.x), Mathf.Min(c2.x, c3.x))) - 1;
      int maxQ = Mathf.CeilToInt(Mathf.Max(Mathf.Max(c0.x, c1.x), Mathf.Max(c2.x, c3.x))) + 1;
      int minR = Mathf.FloorToInt(Mathf.Min(Mathf.Min(c0.y, c1.y), Mathf.Min(c2.y, c3.y))) - 1;
      int maxR = Mathf.CeilToInt(Mathf.Max(Mathf.Max(c0.y, c1.y), Mathf.Max(c2.y, c3.y))) + 1;

      for (int q = minQ; q <= maxQ; q++) {
        for (int r = minR; r <= maxR; r++) {
          Vector3 worldPos = hexGrid.HexAxialToCartesian(new Vector2(q, r));
          if (boundaryRect.Contains(new Vector2(worldPos.x, worldPos.z))) {
            hexes.Add(worldPos);
          }
        }
      }
      return hexes;
    }

    private int PickCoprimeStep(int count) {
      if (count <= 2) return 1;
      int step = Math.Max(1, (int)(count * 0.61803398875f));
      while (Gcd(step, count) != 1) {
        step++;
        if (step >= count) step = 1;
      }
      return step;
    }

    private int Gcd(int a, int b) {
      while (b != 0) {
        int t = a % b;
        a = b;
        b = t;
      }
      return Math.Abs(a);
    }

    protected void SetLanceRootPreservingChildren(GameObject lance, Vector3 rootPosition, List<GameObject> spawnPoints) {
      List<Vector3> worldPositions = new List<Vector3>(spawnPoints.Count);
      for (int i = 0; i < spawnPoints.Count; i++) {
        worldPositions.Add(spawnPoints[i].transform.position);
      }
      lance.transform.position = rootPosition;
      for (int i = 0; i < spawnPoints.Count; i++) {
        spawnPoints[i].transform.position = worldPositions[i];
      }
    }

    protected bool ResolveLanceReachabilityTargets(
      string lanceKey,
      Vector3 orientationTargetPosition,
      out Vector3 primaryTarget,
      out Vector3? secondaryTarget
    ) {
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      bool isPlayerLance = IsLancePlayerLance(lanceKey);

      Vector3 explicitReachTarget = Vector3.zero;
      if (!string.IsNullOrEmpty(reachabilityTargetKey)
          && this.EncounterRules?.ObjectLookup != null
          && this.EncounterRules.ObjectLookup.TryGetValue(reachabilityTargetKey, out GameObject reachGo)
          && reachGo != null) {
        explicitReachTarget = ResolveVerifiedOrientationTargetPosition(reachGo, $"Reachability.{reachGo.name}");
      }

      if (isPlayerLance) {
        if (orientationTargetPosition != Vector3.zero) {
          primaryTarget = orientationTargetPosition;
          secondaryTarget = (explicitReachTarget != Vector3.zero && explicitReachTarget.DistanceFlat(orientationTargetPosition) > 1f)
            ? (Vector3?)explicitReachTarget
            : null;
          return true;
        }
        if (explicitReachTarget != Vector3.zero) {
          primaryTarget = explicitReachTarget;
          secondaryTarget = null;
          return true;
        }
        primaryTarget = Vector3.zero;
        secondaryTarget = null;
        return false;
      }

      Vector3 playerTarget = Vector3.zero;
      if (EncounterRules.SpawnerPlayerLanceGo != null) {
        if (!TryFindVerifiedAnchor(EncounterRules.SpawnerPlayerLanceGo, "Reachability.PlayerLance", encounterLayerData, Vector3.zero, out playerTarget)) {
          playerTarget = EncounterRules.SpawnerPlayerLanceGo.transform.position.GetClosestHexLerpedPointOnGrid();
        }
      }

      if (orientationTargetPosition != Vector3.zero) {
        primaryTarget = orientationTargetPosition;
        // Honour an explicitly configured reachability target ahead of the implicit player target
        if (explicitReachTarget != Vector3.zero && explicitReachTarget.DistanceFlat(orientationTargetPosition) > 1f) {
          secondaryTarget = explicitReachTarget;
        } else if (playerTarget != Vector3.zero && playerTarget.DistanceFlat(orientationTargetPosition) > 1f) {
          secondaryTarget = playerTarget;
        } else {
          secondaryTarget = null;
        }
        return true;
      }

      primaryTarget = (playerTarget != Vector3.zero) ? playerTarget : explicitReachTarget;
      secondaryTarget = null;
      return primaryTarget != Vector3.zero;
    }

    protected bool TrySelectAndPackFromAnchors(
      GameObject lance,
      List<Vector3> candidateAnchors,
      int maxAnchorsToTry,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      bool requireNonTrivialPrimary = true,
      bool allowMemberRepacking = true,
      List<Vector3> sharedFailedAnchors = null,
      int maxLocalProbeBudget = 160
    ) {
      int probeBudget = maxLocalProbeBudget;
      return TrySelectAndPackFromAnchors(
        lance,
        candidateAnchors,
        maxAnchorsToTry,
        orientationTarget,
        rotateLance,
        lookDirection,
        primaryReachTarget,
        secondaryReachTarget,
        ref probeBudget,
        requireNonTrivialPrimary,
        allowMemberRepacking,
        sharedFailedAnchors
      );
    }

    protected bool TrySelectAndPackFromAnchors(
      GameObject lance,
      List<Vector3> candidateAnchors,
      int maxAnchorsToTry,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      ref int localProbeBudget,
      bool requireNonTrivialPrimary = true,
      bool allowMemberRepacking = true,
      List<Vector3> sharedFailedAnchors = null
    ) {
      return TrySelectAndPackFromAnchors(
        lance,
        candidateAnchors,
        maxAnchorsToTry,
        orientationTarget,
        rotateLance,
        lookDirection,
        primaryReachTarget,
        secondaryReachTarget,
        ref localProbeBudget,
        requireNonTrivialPrimary,
        allowMemberRepacking,
        sharedFailedAnchors,
        spacingContext: null
      );
    }

    protected bool TrySelectAndPackFromAnchors(
      GameObject lance,
      List<Vector3> candidateAnchors,
      int maxAnchorsToTry,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      ref int localProbeBudget,
      bool requireNonTrivialPrimary,
      bool allowMemberRepacking,
      List<Vector3> sharedFailedAnchors,
      CandidateSpacingContext spacingContext
    ) {
      if (lance == null || candidateAnchors == null || candidateAnchors.Count == 0 || localProbeBudget <= 0) return false;

      List<Vector3> failedAnchors = sharedFailedAnchors ?? new List<Vector3>(maxAnchorsToTry);
      const float minFailedSpacingSqr = 48f * 48f;
      int attempts = 0;
      int dryCheckBudget = Math.Max(maxAnchorsToTry * 8, 64);
      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      UnitType anchorDryProfile = LanceHasVehicles(lance) ? UnitType.Vehicle : UnitType.Mech;

      for (int i = 0; i < candidateAnchors.Count && attempts < maxAnchorsToTry && localProbeBudget > 0 && dryCheckBudget > 0; i++) {
        Vector3 anchor = candidateAnchors[i];
        if (IsCandidateHardExcluded(anchor, spacingContext)) continue;

        bool nearFailed = false;
        for (int f = 0; f < failedAnchors.Count; f++) {
          float dx = anchor.x - failedAnchors[f].x;
          float dz = anchor.z - failedAnchors[f].z;
          if ((dx * dx) + (dz * dz) < minFailedSpacingSqr) {
            nearFailed = true;
            break;
          }
        }
        if (nearFailed) continue;

        // Skip non-dry traversable hexes (e.g. bridges over deep water or street-connected urban building rooftops)
        // before counting an anchor packing attempt, while bounding worst-case cold raycast scans
        if (combatState != null) {
          dryCheckBudget--;
          if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, anchor, anchorDryProfile)) {
            continue;
          }
        }

        attempts++;
        if (TryPackLanceAroundAnchor(lance, anchor, orientationTarget, rotateLance, lookDirection, primaryReachTarget, secondaryReachTarget, ref localProbeBudget, requireNonTrivialPrimary, allowMemberRepacking, spacingContext)) {
          return true;
        }
        failedAnchors.Add(anchor);
      }

      return false;
    }

    protected bool TryPackLanceAroundAnchor(
      GameObject lance,
      Vector3 anchorPosition,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      bool requireNonTrivialPrimary = true,
      bool allowMemberRepacking = true
    ) {
      int probeBudget = 120;
      return TryPackLanceAroundAnchor(
        lance,
        anchorPosition,
        orientationTarget,
        rotateLance,
        lookDirection,
        primaryReachTarget,
        secondaryReachTarget,
        ref probeBudget,
        requireNonTrivialPrimary,
        allowMemberRepacking,
        spacingContext: null
      );
    }

    protected bool TryPackLanceAroundAnchor(
      GameObject lance,
      Vector3 anchorPosition,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      ref int localProbeBudget,
      bool requireNonTrivialPrimary = true,
      bool allowMemberRepacking = true
    ) {
      return TryPackLanceAroundAnchor(
        lance,
        anchorPosition,
        orientationTarget,
        rotateLance,
        lookDirection,
        primaryReachTarget,
        secondaryReachTarget,
        ref localProbeBudget,
        requireNonTrivialPrimary,
        allowMemberRepacking,
        spacingContext: null
      );
    }

    protected bool TryPackLanceAroundAnchor(
      GameObject lance,
      Vector3 anchorPosition,
      GameObject orientationTarget,
      bool rotateLance,
      LookDirection lookDirection,
      Vector3 primaryReachTarget,
      Vector3? secondaryReachTarget,
      ref int localProbeBudget,
      bool requireNonTrivialPrimary,
      bool allowMemberRepacking,
      CandidateSpacingContext spacingContext
    ) {
      if (lance == null || localProbeBudget <= 0) return false;

      CombatGameState combatState = UnityGameInstance.BattleTechGame.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      if (combatState == null || encounterLayerData == null) return false;

      List<GameObject> spawnPoints = lance.FindAllContains("SpawnPoint");
      Vector3 savedLancePosition = lance.transform.position;
      bool committed = false;

      try {
        Vector3 snappedAnchor = anchorPosition.GetClosestHexLerpedPointOnGrid();
        lance.transform.position = snappedAnchor;
        if (rotateLance && orientationTarget != null && !AreTransformsRelated(orientationTarget, lance)) {
          if (lookDirection == LookDirection.AWAY_FROM_TARGET) {
            RotateAwayFromTarget(lance, orientationTarget);
          } else {
            RotateToTarget(lance, orientationTarget);
          }
        }

        if (spawnPoints.Count == 0) {
          PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, snappedAnchor);
          committed = true;
          return true;
        }

        Vector3[] desiredPositions = new Vector3[spawnPoints.Count];
        for (int i = 0; i < spawnPoints.Count; i++) {
          desiredPositions[i] = spawnPoints[i].transform.position.GetClosestHexLerpedPointOnGrid();
        }

        // Stage this lance's spawn points off-map so unplaced siblings cannot falsely trigger occupancy against each other
        Vector3 offMapStaging = new Vector3(10000f, 0f, 10000f);
        for (int i = 0; i < spawnPoints.Count; i++) {
          spawnPoints[i].transform.position = offMapStaging;
        }

        List<Vector3> placedPositions = new List<Vector3>(spawnPoints.Count);
        List<int> unplacedIndices = new List<int>(spawnPoints.Count);
        bool requireNonTrivialSecondary = secondaryReachTarget.HasValue;
        bool hasMemberHazards = spacingContext != null && spacingContext.HasHazardPreferences;
        Vector3[] deferredFallbackPos = hasMemberHazards ? new Vector3[spawnPoints.Count] : null;
        int[] deferredFallbackTier = hasMemberHazards ? new int[spawnPoints.Count] : null;

        // Pass 1: preserve any formation members that already land on distinct valid reachable hexes.
        // If repacking is allowed and a valid formation slot falls inside a soft hazard zone, defer it
        // to Pass 2 with its verified hex reserved as a zero-probe fallback so a cleaner nearby hex is preferred.
        for (int i = 0; i < spawnPoints.Count; i++) {
          Vector3 candidate = desiredPositions[i];
          GameObject sp = spawnPoints[i];
          UnitType memberUnitType = GetSpawnPointUnitType(sp);
          bool valid = false;
          if (!IsCandidateHardExcluded(candidate, spacingContext)
              && !IsTooCloseToPlacedHexes(candidate, placedPositions)
              && !IsTooCloseToReservedFallbacks(candidate, deferredFallbackPos, deferredFallbackTier, ignoreIndex: i)
              && localProbeBudget > 0) {
            localProbeBudget--;
            valid = PathFinderManager.Instance.IsHexValidForSpawnSession(
              candidate,
              primaryReachTarget,
              secondaryReachTarget,
              ignoreSpawnGo: sp,
              requireNonTrivialPrimary: requireNonTrivialPrimary,
              requireNonTrivialSecondary: requireNonTrivialSecondary,
              unitType: memberUnitType);
          }

          if (valid) {
            int hazardTier = hasMemberHazards ? GetCandidateHazardTier(candidate, spacingContext, isLanceAnchor: false) : 0;
            if (hazardTier > 0 && allowMemberRepacking) {
              deferredFallbackPos[i] = candidate;
              deferredFallbackTier[i] = hazardTier;
              unplacedIndices.Add(i);
            } else {
              sp.transform.position = candidate;
              placedPositions.Add(candidate);
            }
          } else {
            if (!allowMemberRepacking) {
              return false;
            }
            unplacedIndices.Add(i);
          }
        }

        // Pass 2: flexibly pack all remaining members (supports 4, 6, 8, 12+ units) into nearest valid connected hexes around anchor.
        // Place Vehicles before Mechs with separate per-profile rejection sets so a 35-deg slope rejected by a Vehicle stays available for Mechs.
        if (unplacedIndices.Count > 0) {
          unplacedIndices.Sort((a, b) => {
            int ta = (GetSpawnPointUnitType(spawnPoints[a]) == UnitType.Vehicle) ? 0 : 1;
            int tb = (GetSpawnPointUnitType(spawnPoints[b]) == UnitType.Vehicle) ? 0 : 1;
            int cmp = ta.CompareTo(tb);
            if (cmp != 0) return cmp;
            // Place genuinely unplaced members before deferred exposed members within the same profile
            int fa = (deferredFallbackTier != null && deferredFallbackTier[a] > 0) ? 1 : 0;
            int fb = (deferredFallbackTier != null && deferredFallbackTier[b] > 0) ? 1 : 0;
            return fa.CompareTo(fb);
          });

          int initialRadius = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(spawnPoints.Count)) + 4, 6, 10);
          int[] searchRadii = new int[] { initialRadius, Math.Max(initialRadius + 4, 14) };
          int nextUnplaced = 0;
          HashSet<Vector3> triedVehicleHexes = new HashSet<Vector3>(placedPositions);
          HashSet<Vector3> triedMechHexes = new HashSet<Vector3>(placedPositions);

          for (int pass = 0; pass < searchRadii.Length && nextUnplaced < unplacedIndices.Count && localProbeBudget > 0; pass++) {
            List<Vector3> ringHexes = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(snappedAnchor, searchRadii[pass]);
            ringHexes.Sort((a, b) => {
              float da = ((a.x - snappedAnchor.x) * (a.x - snappedAnchor.x)) + ((a.z - snappedAnchor.z) * (a.z - snappedAnchor.z));
              float db = ((b.x - snappedAnchor.x) * (b.x - snappedAnchor.x)) + ((b.z - snappedAnchor.z) * (b.z - snappedAnchor.z));
              return da.CompareTo(db);
            });

            if (hasMemberHazards && ringHexes.Count > 1) {
              PrioritiseRingHexesByHazardTier(ringHexes, spacingContext);
            }

            // Scan ring per movement profile present in remaining unplaced members so Mechs can reclaim slopes skipped by Vehicles
            for (int profilePass = 0; profilePass < 2 && nextUnplaced < unplacedIndices.Count && localProbeBudget > 0; profilePass++) {
              UnitType activeProfile = (profilePass == 0) ? UnitType.Vehicle : UnitType.Mech;
              if (GetSpawnPointUnitType(spawnPoints[unplacedIndices[nextUnplaced]]) != activeProfile) continue;
              HashSet<Vector3> profileTried = (activeProfile == UnitType.Vehicle) ? triedVehicleHexes : triedMechHexes;

              for (int r = 0; r < ringHexes.Count && nextUnplaced < unplacedIndices.Count && localProbeBudget > 0; r++) {
                int memberIdx = unplacedIndices[nextUnplaced];
                GameObject sp = spawnPoints[memberIdx];
                if (GetSpawnPointUnitType(sp) != activeProfile) break;

                Vector3 hex = ringHexes[r].GetClosestHexLerpedPointOnGrid();
                int fallbackTier = (deferredFallbackTier != null) ? deferredFallbackTier[memberIdx] : 0;

                // Because ringHexes are ordered by ascending hazard tier, once we reach hexes no cleaner than
                // an already-verified formation fallback, commit the verified fallback immediately without extra probes.
                if (fallbackTier > 0) {
                  int hexTier = GetCandidateHazardTier(hex, spacingContext, isLanceAnchor: false);
                  if (hexTier >= fallbackTier) {
                    Vector3 fallbackHex = deferredFallbackPos[memberIdx];
                    if (!IsTooCloseToPlacedHexes(fallbackHex, placedPositions)) {
                      sp.transform.position = fallbackHex;
                      placedPositions.Add(fallbackHex);
                      triedVehicleHexes.Add(fallbackHex);
                      triedMechHexes.Add(fallbackHex);
                      deferredFallbackTier[memberIdx] = 0;
                      nextUnplaced++;
                      r--; // Re-evaluate this ring hex for the next unplaced member
                      continue;
                    }
                  }
                }

                if (!profileTried.Add(hex)) continue;
                if (!encounterLayerData.IsInEncounterBounds(hex)) continue;
                if (IsCandidateHardExcluded(hex, spacingContext)) continue;
                if (IsTooCloseToPlacedHexes(hex, placedPositions)) continue;
                if (IsTooCloseToReservedFallbacks(hex, deferredFallbackPos, deferredFallbackTier, ignoreIndex: memberIdx)) continue;
                if (hex.IsTooCloseToAnotherSpawn(sp)) continue;
                if (!PathFinderManager.Instance.IsCellValidDrySpawn(combatState, hex, activeProfile)) continue;

                localProbeBudget--;
                if (!PathFinderManager.Instance.IsHexValidForSpawnSession(
                  hex,
                  primaryReachTarget,
                  secondaryReachTarget,
                  ignoreSpawnGo: sp,
                  requireNonTrivialPrimary: requireNonTrivialPrimary,
                  requireNonTrivialSecondary: requireNonTrivialSecondary,
                  unitType: activeProfile)) {
                  continue;
                }

                sp.transform.position = hex;
                placedPositions.Add(hex);
                triedVehicleHexes.Add(hex);
                triedMechHexes.Add(hex);
                if (deferredFallbackTier != null) {
                  deferredFallbackTier[memberIdx] = 0;
                }
                nextUnplaced++;
              }
            }
          }

          // Commit any remaining deferred exposed members back to their already-verified formation hexes
          while (nextUnplaced < unplacedIndices.Count) {
            int memberIdx = unplacedIndices[nextUnplaced];
            if (deferredFallbackTier != null && deferredFallbackTier[memberIdx] > 0) {
              Vector3 fallbackHex = deferredFallbackPos[memberIdx];
              if (!IsTooCloseToPlacedHexes(fallbackHex, placedPositions)) {
                spawnPoints[memberIdx].transform.position = fallbackHex;
                placedPositions.Add(fallbackHex);
                deferredFallbackTier[memberIdx] = 0;
                nextUnplaced++;
                continue;
              }
            }
            break;
          }

          if (nextUnplaced < unplacedIndices.Count) {
            return false;
          }
        }

        // Keep lance root at the verified anchor so distance/edge checks and non-spawn children remain exact
        PathFinderManager.Instance.RecordPlacedLanceAnchor(lance, snappedAnchor);
        committed = true;
        return true;
      } finally {
        if (!committed) {
          lance.transform.position = savedLancePosition;
          RestoreAttemptFormation(lance);
        }
      }
    }

    private static bool IsTooCloseToReservedFallbacks(Vector3 candidate, Vector3[] fallbackPositions, int[] fallbackTiers, int ignoreIndex) {
      if (fallbackPositions == null || fallbackTiers == null) return false;
      const float minMemberSpacingSqr = 20f * 20f;
      for (int i = 0; i < fallbackTiers.Length; i++) {
        if (i == ignoreIndex || fallbackTiers[i] <= 0) continue;
        float dx = candidate.x - fallbackPositions[i].x;
        float dz = candidate.z - fallbackPositions[i].z;
        if ((dx * dx) + (dz * dz) < minMemberSpacingSqr) return true;
      }
      return false;
    }

    private static void PrioritiseRingHexesByHazardTier(List<Vector3> ringHexes, CandidateSpacingContext spacingContext) {
      List<Vector3> tier0 = new List<Vector3>(ringHexes.Count);
      List<Vector3> tier1 = new List<Vector3>(32);
      List<Vector3> tier2 = new List<Vector3>(32);
      for (int i = 0; i < ringHexes.Count; i++) {
        Vector3 hex = ringHexes[i];
        int tier = GetCandidateHazardTier(hex, spacingContext, isLanceAnchor: false);
        if (tier == 0) tier0.Add(hex);
        else if (tier == 1) tier1.Add(hex);
        else tier2.Add(hex);
      }

      int writeIdx = 0;
      for (int i = 0; i < tier0.Count; i++) ringHexes[writeIdx++] = tier0[i];
      for (int i = 0; i < tier1.Count; i++) ringHexes[writeIdx++] = tier1[i];
      for (int i = 0; i < tier2.Count; i++) ringHexes[writeIdx++] = tier2[i];
    }

    protected const float SOFT_PLAYER_CLEARANCE_DIST = 250f;
    protected const float SOFT_PLAYER_FALLBACK_CLEARANCE_DIST = 150f;
    protected const float SOFT_ANCHOR_PLAYER_CLEARANCE_DIST = 285f;
    protected const float SOFT_ANCHOR_PLAYER_FALLBACK_CLEARANCE_DIST = 180f;
    protected const float SOFT_INTER_LANCE_ANCHOR_SPACING = 96f;
    protected const float SOFT_ANCHOR_REGION_PRIMARY_MARGIN = 150f;
    protected const float SOFT_ANCHOR_REGION_SECONDARY_MARGIN = 48f;
    protected const float SOFT_MEMBER_REGION_PRIMARY_MARGIN = 120f;
    protected const float SOFT_MEMBER_REGION_SECONDARY_MARGIN = 36f;

    protected struct SoftClearanceZone {
      public Vector3 Center;
      public float AnchorPrimarySqr;
      public float AnchorSecondarySqr;
      public float MemberPrimarySqr;
      public float MemberSecondarySqr;

      public SoftClearanceZone(
        Vector3 center,
        float anchorPrimaryDist,
        float anchorSecondaryDist,
        float memberPrimaryDist,
        float memberSecondaryDist
      ) {
        Center = center;
        AnchorPrimarySqr = anchorPrimaryDist * anchorPrimaryDist;
        AnchorSecondarySqr = anchorSecondaryDist * anchorSecondaryDist;
        MemberPrimarySqr = memberPrimaryDist * memberPrimaryDist;
        MemberSecondarySqr = memberSecondaryDist * memberSecondaryDist;
      }
    }

    protected struct HardClearanceZone {
      public Vector3 Center;
      public float RadiusSqr;

      public HardClearanceZone(Vector3 center, float radius) {
        Center = center;
        RadiusSqr = radius * radius;
      }
    }

    protected sealed class CandidateSpacingContext {
      public List<Vector3> PlayerPoints { get; }
      public List<SoftClearanceZone> HazardZones { get; }
      public List<HardClearanceZone> HardExclusions { get; }
      public float HardPlayerMinDistSqr { get; }
      public List<Vector3> OtherLanceAnchors { get; }
      internal List<Vector3>[] ScratchBuckets { get; set; }
      public bool HasHardExclusions =>
        (HardExclusions != null && HardExclusions.Count > 0)
        || (HardPlayerMinDistSqr > 0f && PlayerPoints != null && PlayerPoints.Count > 0);
      public bool HasHazardPreferences =>
        (HazardZones != null && HazardZones.Count > 0)
        || (PlayerPoints != null && PlayerPoints.Count > 0);
      public bool HasPreferences =>
        HasHazardPreferences
        || (OtherLanceAnchors != null && OtherLanceAnchors.Count > 0);

      public CandidateSpacingContext(List<Vector3> playerPoints, List<Vector3> otherLanceAnchors)
        : this(playerPoints, null, otherLanceAnchors, null, 0f) { }

      public CandidateSpacingContext(
        List<Vector3> playerPoints,
        List<SoftClearanceZone> hazardZones,
        List<Vector3> otherLanceAnchors
      ) : this(playerPoints, hazardZones, otherLanceAnchors, null, 0f) { }

      public CandidateSpacingContext(
        List<Vector3> playerPoints,
        List<SoftClearanceZone> hazardZones,
        List<Vector3> otherLanceAnchors,
        List<HardClearanceZone> hardExclusions,
        float hardPlayerMinDist
      ) {
        PlayerPoints = playerPoints;
        HazardZones = hazardZones;
        OtherLanceAnchors = otherLanceAnchors;
        HardExclusions = hardExclusions;
        HardPlayerMinDistSqr = (hardPlayerMinDist > 0f) ? (hardPlayerMinDist * hardPlayerMinDist) : 0f;
      }
    }

    protected static bool IsCandidateHardExcluded(Vector3 candidate, CandidateSpacingContext context) {
      if (context == null || !context.HasHardExclusions) return false;

      if (context.HardPlayerMinDistSqr > 0f && context.PlayerPoints != null && context.PlayerPoints.Count > 0) {
        if (GetMinFlatDistSqr(candidate, context.PlayerPoints) < context.HardPlayerMinDistSqr) {
          return true;
        }
      }

      List<HardClearanceZone> hardExclusions = context.HardExclusions;
      if (hardExclusions != null) {
        for (int i = 0; i < hardExclusions.Count; i++) {
          HardClearanceZone zone = hardExclusions[i];
          float dx = candidate.x - zone.Center.x;
          float dz = candidate.z - zone.Center.z;
          if ((dx * dx) + (dz * dz) < zone.RadiusSqr) {
            return true;
          }
        }
      }

      return false;
    }

    private string GetProtectedPlayerTeamGuid() {
      GameObject playerLance = EncounterRules.SpawnerPlayerLanceGo;
      if (playerLance != null) {
        LanceSpawnerGameLogic playerSpawner = playerLance.GetComponent<LanceSpawnerGameLogic>();
        if (playerSpawner != null && !string.IsNullOrEmpty(playerSpawner.teamDefinitionGuid)) {
          return playerSpawner.teamDefinitionGuid;
        }
      }
      return EncounterRules.PLAYER_TEAM_ID;
    }

    private bool IsTeamHostileToPlayer(string teamGuid, string playerTeamGuid, CombatGameState combatState) {
      if (string.IsNullOrEmpty(teamGuid)) return false;
      if (combatState?.HostilityMatrix != null) {
        return combatState.HostilityMatrix.IsEnemy(playerTeamGuid, teamGuid);
      }

      return teamGuid == EncounterRules.TARGET_TEAM_ID
        || teamGuid == EncounterRules.TARGETS_ALLY_TEAM_ID
        || teamGuid == EncounterRules.HOSTILE_TO_ALL_TEAM_ID
        || teamGuid == EncounterRules.PLAYER_2_TEAM_ID
        || teamGuid == TeamDefinition.Player2SupportDefinitionGuid;
    }

    private bool IsTeamFriendlyToPlayer(string teamGuid, string playerTeamGuid, CombatGameState combatState) {
      if (string.IsNullOrEmpty(teamGuid)) return false;
      if (teamGuid == playerTeamGuid) return true;
      if (combatState?.HostilityMatrix != null) {
        return combatState.HostilityMatrix.IsFriendly(playerTeamGuid, teamGuid);
      }

      return teamGuid == EncounterRules.PLAYER_TEAM_ID
        || teamGuid == EncounterRules.EMPLOYER_TEAM_ID
        || teamGuid == TeamDefinition.Player1SupportDefinitionGuid
        || teamGuid == TeamDefinition.EmployersAllyTeamDefinitionGuid;
    }

    protected bool IsLanceHostileToPlayer(GameObject lance, string lanceKey) {
      if (lance == null) return false;
      GameObject playerLance = EncounterRules.SpawnerPlayerLanceGo;
      if (playerLance != null) {
        if (lance == playerLance || lance.transform.IsChildOf(playerLance.transform)) return false;
      } else if (!string.IsNullOrEmpty(lanceKey) && IsLancePlayerLance(lanceKey)) {
        return false;
      }

      LanceSpawnerGameLogic spawner = lance.GetComponent<LanceSpawnerGameLogic>();
      if (spawner == null || string.IsNullOrEmpty(spawner.teamDefinitionGuid)) return false;

      return IsTeamHostileToPlayer(spawner.teamDefinitionGuid, GetProtectedPlayerTeamGuid(), UnityGameInstance.BattleTechGame?.Combat);
    }

    protected bool IsLancePlayerOrFriendlyToPlayer(GameObject lance, string lanceKey) {
      if (lance == null) return false;
      GameObject playerLance = EncounterRules.SpawnerPlayerLanceGo;
      if (playerLance != null) {
        if (lance == playerLance || lance.transform.IsChildOf(playerLance.transform)) return true;
      } else if (!string.IsNullOrEmpty(lanceKey) && IsLancePlayerLance(lanceKey)) {
        return true;
      }

      LanceSpawnerGameLogic spawner = lance.GetComponent<LanceSpawnerGameLogic>();
      if (spawner == null || string.IsNullOrEmpty(spawner.teamDefinitionGuid)) return false;

      return IsTeamFriendlyToPlayer(spawner.teamDefinitionGuid, GetProtectedPlayerTeamGuid(), UnityGameInstance.BattleTechGame?.Combat);
    }

    protected bool IsOrientationTargetPlayerLance(GameObject orientationTarget, string orientationTargetKey) {
      GameObject playerLance = EncounterRules.SpawnerPlayerLanceGo;
      if (playerLance != null) {
        if (orientationTarget != null && (orientationTarget == playerLance || orientationTarget.transform.IsChildOf(playerLance.transform))) {
          return true;
        }
        return string.Equals(orientationTargetKey, "SpawnerPlayerLance", StringComparison.Ordinal);
      }
      if (!string.IsNullOrEmpty(orientationTargetKey) && IsLancePlayerLance(orientationTargetKey)) return true;
      return orientationTarget != null && orientationTarget.GetComponent<PlayerLanceSpawnerGameLogic>() != null;
    }

    private static bool AreTransformsRelated(GameObject a, GameObject b) {
      if (a == null || b == null) return false;
      if (a == b) return true;
      return a.transform.IsChildOf(b.transform) || b.transform.IsChildOf(a.transform);
    }

    protected CandidateSpacingContext BuildCandidateSpacingContext(
      GameObject lance,
      string lanceKey,
      GameObject orientationTarget,
      string orientationTargetKey
    ) {
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      HashSet<GameObject> targetedLances = CollectTargetedSpawnLances();
      string playerTeamGuid = GetProtectedPlayerTeamGuid();
      bool isHostile = IsLanceHostileToPlayer(lance, lanceKey);
      bool isFriendlyToPlayer = !isHostile && IsLancePlayerOrFriendlyToPlayer(lance, lanceKey);

      List<Vector3> playerPoints = null;
      List<SoftClearanceZone> hazardZones = new List<SoftClearanceZone>(16);

      // Hostile lances not targeted at the player softly avoid active player unit spawn points.
      // Preserved on CandidateSpacingContext.PlayerPoints for backwards compatibility with subclasses.
      if (isHostile && !IsOrientationTargetPlayerLance(orientationTarget, orientationTargetKey)) {
        GameObject playerLance = EncounterRules.SpawnerPlayerLanceGo;
        bool playerWaitingToMove = playerLance != null
          && targetedLances.Contains(playerLance)
          && !PathFinderManager.Instance.HasPlacedLanceAnchor(playerLance);
        if (playerLance != null && !playerWaitingToMove) {
          playerPoints = CollectInBoundsUnitPoints(playerLance, encounterLayerData, allowRootFallbackWhenNoSpawns: false);
        }
      }

      // Per-rule soft avoidance targets (e.g. FireMission avoiding Beacon 2 & Beacon 3)
      if (softAvoidTargetKeys != null && softAvoidTargetKeys.Count > 0 && this.EncounterRules?.ObjectLookup != null) {
        HashSet<RegionGameLogic> addedAvoidRegions = new HashSet<RegionGameLogic>();
        for (int i = 0; i < softAvoidTargetKeys.Count; i++) {
          if (!this.EncounterRules.ObjectLookup.TryGetValue(softAvoidTargetKeys[i], out GameObject avoidGo) || avoidGo == null) {
            continue;
          }
          if (AreTransformsRelated(avoidGo, lance) || AreTransformsRelated(avoidGo, orientationTarget)) continue;
          if (IsEffectivelyFinished(avoidGo.GetComponent<EncounterObjectGameLogic>())) continue;

          RegionGameLogic[] regions = avoidGo.GetComponentsInChildren<RegionGameLogic>(true);
          if (regions != null && regions.Length > 0) {
            for (int r = 0; r < regions.Length; r++) {
              RegionGameLogic region = regions[r];
              if (region == null || IsEffectivelyFinished(region) || !addedAvoidRegions.Add(region)) continue;
              if (AreTransformsRelated(region.gameObject, orientationTarget)) continue;
              AddRegionClearanceZone(region, hazardZones, extraAnchorPrimaryMargin: 200f, extraAnchorSecondaryMargin: 72f, extraMemberPrimaryMargin: 175f, extraMemberSecondaryMargin: 48f);
            }
          } else {
            Vector3 pos = avoidGo.transform.position;
            if (encounterLayerData == null || encounterLayerData.IsInEncounterBounds(pos)) {
              hazardZones.Add(new SoftClearanceZone(
                pos,
                SOFT_ANCHOR_PLAYER_CLEARANCE_DIST,
                SOFT_ANCHOR_PLAYER_FALLBACK_CLEARANCE_DIST,
                SOFT_PLAYER_CLEARANCE_DIST,
                SOFT_PLAYER_FALLBACK_CLEARANCE_DIST
              ));
            }
          }
        }
      }

      // Per-rule opt-in hard exclusion zones (exact radius + clearance margin on enabled regions)
      List<HardClearanceZone> hardExclusions = null;
      if (hardAvoidTargetKeys != null && hardAvoidTargetKeys.Count > 0 && this.EncounterRules?.ObjectLookup != null) {
        hardExclusions = new List<HardClearanceZone>(hardAvoidTargetKeys.Count);
        HashSet<RegionGameLogic> addedHardRegions = new HashSet<RegionGameLogic>();
        for (int i = 0; i < hardAvoidTargetKeys.Count; i++) {
          if (!this.EncounterRules.ObjectLookup.TryGetValue(hardAvoidTargetKeys[i], out GameObject avoidGo) || avoidGo == null) {
            continue;
          }
          if (AreTransformsRelated(avoidGo, lance) || AreTransformsRelated(avoidGo, orientationTarget)) continue;
          if (IsEffectivelyFinished(avoidGo.GetComponent<EncounterObjectGameLogic>())) continue;

          RegionGameLogic[] regions = avoidGo.GetComponentsInChildren<RegionGameLogic>(true);
          if (regions != null && regions.Length > 0) {
            for (int r = 0; r < regions.Length; r++) {
              RegionGameLogic region = regions[r];
              if (region == null || IsEffectivelyFinished(region) || !addedHardRegions.Add(region)) continue;
              if (AreTransformsRelated(region.gameObject, orientationTarget)) continue;
              ComputeRegionBoundingCircle(region, out Vector3 center, out float effectiveRadius);
              hardExclusions.Add(new HardClearanceZone(center, effectiveRadius + hardAvoidRegionMargin));
            }
          } else {
            Vector3 pos = avoidGo.transform.position;
            if (encounterLayerData == null || encounterLayerData.IsInEncounterBounds(pos)) {
              hardExclusions.Add(new HardClearanceZone(pos, SOFT_PLAYER_FALLBACK_CLEARANCE_DIST));
            }
          }
        }
      }

      List<Vector3> otherAnchors = new List<Vector3>(8);
      PathFinderManager.Instance.CollectSessionPlacedLanceAnchors(lance, otherAnchors);

      if (encounterLayerData != null) {
        LanceSpawnerGameLogic[] allSpawners = encounterLayerData.GetComponentsInChildren<LanceSpawnerGameLogic>(false);
        for (int i = 0; i < allSpawners.Length; i++) {
          LanceSpawnerGameLogic spawner = allSpawners[i];
          if (spawner == null) continue;
          GameObject spawnerGo = spawner.gameObject;
          if (spawnerGo == lance) continue;

          bool alreadyRecorded = PathFinderManager.Instance.HasPlacedLanceAnchor(spawnerGo);
          bool isUnplacedGenerated = spawnerGo.GetComponent<UnplacedGeneratedLanceMarker>() != null;
          bool waitingToMove = !alreadyRecorded && targetedLances.Contains(spawnerGo);

          bool isExcluded = PathFinderManager.Instance.IsLanceExcludedFromSpawnSession(spawnerGo);

          // Inter-lance spacing against stationary vanilla lances (already-placed session lances were added above)
          if (!alreadyRecorded && !isUnplacedGenerated && !waitingToMove && !isExcluded && !IsEffectivelyFinished(spawner)) {
            if (TryComputeInBoundsLanceCentroid(spawnerGo, encounterLayerData, out Vector3 centroid)) {
              otherAnchors.Add(centroid);
            }
          }

          // Player & friendly lances softly avoid hostile turrets (#383) and hostile reinforcement/stationary enemy spawners (#443)
          if (isFriendlyToPlayer
              && !(isUnplacedGenerated && !alreadyRecorded)
              && !waitingToMove
              && !isExcluded
              && !IsEffectivelyFinished(spawner)
              && !AreTransformsRelated(spawnerGo, orientationTarget)
              && IsTeamHostileToPlayer(spawner.teamDefinitionGuid, playerTeamGuid, combatState)) {
            List<Vector3> hostilePoints = CollectInBoundsUnitPoints(spawnerGo, encounterLayerData, allowRootFallbackWhenNoSpawns: false, requireUnitToSpawn: true);
            for (int u = 0; u < hostilePoints.Count; u++) {
              hazardZones.Add(new SoftClearanceZone(
                hostilePoints[u],
                SOFT_ANCHOR_PLAYER_CLEARANCE_DIST,
                SOFT_ANCHOR_PLAYER_FALLBACK_CLEARANCE_DIST,
                SOFT_PLAYER_CLEARANCE_DIST,
                SOFT_PLAYER_FALLBACK_CLEARANCE_DIST
              ));
            }
          }
        }

        // Player & friendly lances softly avoid regions that trigger hostile reinforcement spawns/activations (#443)
        if (isFriendlyToPlayer) {
          CollectHostileReinforcementTriggerRegions(encounterLayerData, combatState, playerTeamGuid, lance, orientationTarget, hazardZones);
        }
      }

      float hardPlayerMinDist = (isHostile && hardExclusions != null && playerPoints != null && playerPoints.Count > 0) ? 200f : 0f;
      return new CandidateSpacingContext(playerPoints, hazardZones, otherAnchors, hardExclusions, hardPlayerMinDist);
    }

    private static bool IsEffectivelyFinished(EncounterObjectGameLogic obj) {
      if (obj == null || obj.IsState(EncounterObjectStatus.Finished)) return true;

      Transform current = obj.transform;
      while (current != null) {
        EncounterChunkGameLogic chunk = current.GetComponent<EncounterChunkGameLogic>();
        if (chunk != null) {
          if (chunk.IsState(EncounterObjectStatus.Finished)
              || chunk.startingStatus == EncounterObjectStatus.Finished
              || chunk.startingStatus == EncounterObjectStatus.ControlledByContract) {
            return true;
          }
        }
        if (current.GetComponent<EncounterLayerData>() != null) break;
        current = current.parent;
      }

      return false;
    }

    private static bool SpawnerHasUnitsToSpawn(LanceSpawnerGameLogic spawner) {
      if (spawner == null || IsEffectivelyFinished(spawner)) return false;

      UnitSpawnPointGameLogic[] spawns = spawner.GetComponentsInChildren<UnitSpawnPointGameLogic>(false);
      for (int i = 0; i < spawns.Length; i++) {
        if (spawns[i] != null && spawns[i].HasUnitToSpawn) return true;
      }
      return false;
    }

    private static bool CanLanceMatchUnitTags(GameObject lance, TagSet requiredTags) {
      if (requiredTags == null || requiredTags.Count == 0) return true;
      if (lance == null) return false;

      LanceSpawnerGameLogic spawner = lance.GetComponent<LanceSpawnerGameLogic>();
      if (spawner != null && spawner.EncounterTags != null && spawner.EncounterTags.ContainsAll(requiredTags)) {
        return true;
      }

      UnitSpawnPointGameLogic[] spawns = lance.GetComponentsInChildren<UnitSpawnPointGameLogic>(false);
      for (int i = 0; i < spawns.Length; i++) {
        if (spawns[i] != null && spawns[i].EncounterTags != null && spawns[i].EncounterTags.ContainsAll(requiredTags)) {
          return true;
        }
      }

      return false;
    }

    private static void AddRegionClearanceZone(
      RegionGameLogic region,
      List<SoftClearanceZone> hazardZones,
      float extraAnchorPrimaryMargin,
      float extraAnchorSecondaryMargin,
      float extraMemberPrimaryMargin,
      float extraMemberSecondaryMargin
    ) {
      if (region == null) return;
      ComputeRegionBoundingCircle(region, out Vector3 center, out float effectiveRadius);

      // Retain zones even when the region centre sits outside encounter bounds, because its polygon or
      // clearance margin can still overlap playable in-bounds hexes (candidates being scored are in-bounds).
      hazardZones.Add(new SoftClearanceZone(
        center,
        effectiveRadius + extraAnchorPrimaryMargin,
        effectiveRadius + extraAnchorSecondaryMargin,
        effectiveRadius + extraMemberPrimaryMargin,
        effectiveRadius + extraMemberSecondaryMargin
      ));
    }

    private static void ComputeRegionBoundingCircle(RegionGameLogic region, out Vector3 center, out float effectiveRadius) {
      RegionPointGameLogic[] pts = region.regionPointList;
      if (pts != null && pts.Length > 0) {
        float sumX = 0f;
        float sumZ = 0f;
        int validCount = 0;
        for (int i = 0; i < pts.Length; i++) {
          if (pts[i] == null) continue;
          sumX += pts[i].Position.x;
          sumZ += pts[i].Position.z;
          validCount++;
        }
        if (validCount > 0) {
          center = new Vector3(sumX / validCount, region.transform.position.y, sumZ / validCount);
          float maxDistSqr = 0f;
          for (int i = 0; i < pts.Length; i++) {
            if (pts[i] == null) continue;
            float dx = pts[i].Position.x - center.x;
            float dz = pts[i].Position.z - center.z;
            float sqr = (dx * dx) + (dz * dz);
            if (sqr > maxDistSqr) maxDistSqr = sqr;
          }
          effectiveRadius = Mathf.Max(region.radius, Mathf.Sqrt(maxDistSqr));
          return;
        }
      }

      center = region.transform.position;
      effectiveRadius = Mathf.Max(0f, region.radius);
    }

    private void CollectHostileReinforcementTriggerRegions(
      EncounterLayerData encounterLayerData,
      CombatGameState combatState,
      string playerTeamGuid,
      GameObject lance,
      GameObject orientationTarget,
      List<SoftClearanceZone> hazardZones
    ) {
      if (encounterLayerData == null || combatState?.ItemRegistry == null) return;

      HashSet<RegionGameLogic> seenRegions = new HashSet<RegionGameLogic>();

      // 1. SmartTriggerResponse triggers on the encounter layer
      List<SmartTriggerResponse> triggers = encounterLayerData.responseGroup?.triggerList;
      if (triggers != null) {
        for (int i = 0; i < triggers.Count; i++) {
          SmartTriggerResponse trigger = triggers[i];
          if (trigger == null || (trigger.onlyTriggerOnce && trigger.triggered)) continue;
          if (!TriggerActivatesHostileLance(trigger, combatState, playerTeamGuid)) continue;

          DesignConditional rootConditional = trigger.conditionalbox?.CargoVTwo;
          if (rootConditional == null) continue;

          CollectRegionsFromConditional(rootConditional, trigger.inputMessage, lance, combatState, seenRegions, depth: 0);
        }
      }

      // 2. Vanilla AmbushChunkGameLogic chunks (e.g. stock DestroyBase bonus ambush), which subscribe
      // directly to OnRegionEntered and send TriggerSpawn without using a SmartTriggerResponse
      AmbushChunkGameLogic[] ambushChunks = encounterLayerData.GetComponentsInChildren<AmbushChunkGameLogic>(false);
      for (int i = 0; i < ambushChunks.Length; i++) {
        AmbushChunkGameLogic ambush = ambushChunks[i];
        if (ambush == null || IsEffectivelyFinished(ambush)) continue;
        if (ambush.ambushTriggerRegion == null || !ambush.ambushTriggerRegion.HasGuid) continue;
        if (ambush.ambushingSpawnGroup == null || !ambush.ambushingSpawnGroup.HasGuid) continue;
        if (!CanLanceMatchUnitTags(lance, ambush.requiredTagsOnTriggeringUnit)) continue;

        LanceSpawnerGameLogic ambushSpawner = combatState.ItemRegistry.GetItemByGUID<LanceSpawnerGameLogic>(ambush.ambushingSpawnGroupGuid);
        if (ambushSpawner == null || IsEffectivelyFinished(ambushSpawner)) continue;
        if (!IsTeamHostileToPlayer(ambushSpawner.teamDefinitionGuid, playerTeamGuid, combatState)) continue;
        if (!SpawnerHasUnitsToSpawn(ambushSpawner)) continue;

        RegionGameLogic region = combatState.ItemRegistry.GetItemByGUID<RegionGameLogic>(ambush.ambushTriggerRegionGuid);
        if (region != null) {
          seenRegions.Add(region);
        }
      }

      foreach (RegionGameLogic region in seenRegions) {
        if (region == null) continue;
        if (AreTransformsRelated(region.gameObject, orientationTarget)) continue;
        AddRegionClearanceZone(
          region,
          hazardZones,
          SOFT_ANCHOR_REGION_PRIMARY_MARGIN,
          SOFT_ANCHOR_REGION_SECONDARY_MARGIN,
          SOFT_MEMBER_REGION_PRIMARY_MARGIN,
          SOFT_MEMBER_REGION_SECONDARY_MARGIN
        );
      }
    }

    private bool TriggerActivatesHostileLance(SmartTriggerResponse trigger, CombatGameState combatState, string playerTeamGuid) {
      if (trigger.resultList != null) {
        for (int i = 0; i < trigger.resultList.Count; i++) {
          if (trigger.resultList[i] is SpawnLancesResult spawnResult) {
            if (IsLanceSpawnerRefHostile(spawnResult.lanceSpawnerOne, combatState, playerTeamGuid)
                || IsLanceSpawnerRefHostile(spawnResult.lanceSpawnerTwo, combatState, playerTeamGuid)
                || IsLanceSpawnerRefHostile(spawnResult.lanceSpawnerThree, combatState, playerTeamGuid)
                || IsLanceSpawnerRefHostile(spawnResult.lanceSpawnerFour, combatState, playerTeamGuid)
                || IsLanceSpawnerRefHostile(spawnResult.lanceSpawnerFive, combatState, playerTeamGuid)) {
              return true;
            }
          }
        }
      }

      if (trigger.transmissionList != null && trigger.transmissionList.contents != null) {
        for (int i = 0; i < trigger.transmissionList.contents.Count; i++) {
          SignalResult sig = trigger.transmissionList.contents[i];
          if (sig == null || sig.signalType != SignalType.Activate || sig.destination == null || !sig.destination.HasGuid) continue;

          EncounterObjectGameLogic dest = combatState.ItemRegistry.GetItemByGUID<EncounterObjectGameLogic>(sig.destinationGuid);
          if (dest == null || IsEffectivelyFinished(dest)) continue;

          if (dest is LanceSpawnerGameLogic directSpawner) {
            if (directSpawner.spawnUnitsOnActivation
                && IsTeamHostileToPlayer(directSpawner.teamDefinitionGuid, playerTeamGuid, combatState)
                && SpawnerHasUnitsToSpawn(directSpawner)) {
              return true;
            }
          } else if (dest is EncounterChunkGameLogic chunk) {
            if (ActivationPropagatesToHostileSpawner(chunk, combatState, playerTeamGuid, depth: 0)) {
              return true;
            }
          }
        }
      }

      return false;
    }

    private bool ActivationPropagatesToHostileSpawner(EncounterObjectGameLogic parent, CombatGameState combatState, string playerTeamGuid, int depth) {
      if (parent == null || depth > 6) return false;

      EncounterObjectGameLogic[] directChildren = EncounterObjectGameLogic.GetDirectChildArray<EncounterObjectGameLogic>(parent);
      for (int i = 0; i < directChildren.Length; i++) {
        EncounterObjectGameLogic child = directChildren[i];
        if (child == null || !child.inheritStateFromParent || IsEffectivelyFinished(child)) continue;

        if (child is LanceSpawnerGameLogic childSpawner) {
          if (childSpawner.spawnUnitsOnActivation
              && IsTeamHostileToPlayer(childSpawner.teamDefinitionGuid, playerTeamGuid, combatState)
              && SpawnerHasUnitsToSpawn(childSpawner)) {
            return true;
          }
        } else if (ActivationPropagatesToHostileSpawner(child, combatState, playerTeamGuid, depth + 1)) {
          return true;
        }
      }

      return false;
    }

    private bool IsLanceSpawnerRefHostile(LanceSpawnerRef spawnerRef, CombatGameState combatState, string playerTeamGuid) {
      if (spawnerRef == null || !spawnerRef.HasGuid) return false;
      LanceSpawnerGameLogic spawner = combatState.ItemRegistry.GetItemByGUID<LanceSpawnerGameLogic>(spawnerRef.EncounterObjectGuid);
      return spawner != null
        && !IsEffectivelyFinished(spawner)
        && IsTeamHostileToPlayer(spawner.teamDefinitionGuid, playerTeamGuid, combatState)
        && SpawnerHasUnitsToSpawn(spawner);
    }

    private static void CollectRegionsFromConditional(
      DesignConditional conditional,
      MessageCenterMessageType inputMessage,
      GameObject lance,
      CombatGameState combatState,
      HashSet<RegionGameLogic> results,
      int depth
    ) {
      if (conditional == null || depth > 4) return;

      if (conditional is RegionConditional rc) {
        // Only treat entry-compatible region triggers as drop-in hazards
        if (inputMessage != MessageCenterMessageType.OnRegionEntered) return;
        if (rc.regionMovementType == RegionMovementType.Exited) return;
        if (!CanLanceMatchUnitTags(lance, rc.actingUnitTagSet)) return;

        if (rc.exactRegion != null && rc.exactRegion.HasGuid) {
          RegionGameLogic region = combatState.ItemRegistry.GetItemByGUID<RegionGameLogic>(rc.exactRegion.EncounterObjectGuid);
          if (region != null
              && (rc.regionTagSet == null || rc.regionTagSet.Count == 0
                  || (region.EncounterTags != null && region.EncounterTags.ContainsAll(rc.regionTagSet)))) {
            results.Add(region);
          }
        } else if (rc.regionTagSet != null && rc.regionTagSet.Count > 0) {
          List<ITaggedItem> tagged = combatState.ItemRegistry.GetObjectsOfTypeWithTagSet(TaggedObjectType.Region, rc.regionTagSet);
          if (tagged != null) {
            for (int i = 0; i < tagged.Count; i++) {
              if (tagged[i] is RegionGameLogic region) results.Add(region);
            }
          }
        }
      } else if (conditional is RegionOccupyStatusConditional rosc) {
        if (rosc.regionOccupation != RegionOccupationEvaluationType.SomeOccupy
            && rosc.regionOccupation != RegionOccupationEvaluationType.AllOccupy) {
          return;
        }
        if (rosc.requiredLance != null && rosc.requiredLance.HasGuid) {
          LanceSpawnerGameLogic lanceSpawner = lance?.GetComponent<LanceSpawnerGameLogic>();
          if (lanceSpawner == null
              || !string.Equals(lanceSpawner.encounterObjectGuid, rosc.requiredLance.EncounterObjectGuid, StringComparison.Ordinal)) {
            return;
          }
        }
        if (!CanLanceMatchUnitTags(lance, rosc.requiredTagsOnUnit)) return;

        if (rosc.region != null && rosc.region.HasGuid) {
          RegionGameLogic region = combatState.ItemRegistry.GetItemByGUID<RegionGameLogic>(rosc.region.EncounterObjectGuid);
          if (region != null) results.Add(region);
        }
      } else if (conditional is GenericCompoundConditional compound && compound.conditionalList != null) {
        // Skip negated compound subtrees (None): avoiding a negated condition can satisfy the trigger
        if (compound.whichMustBeTrue == LogicEvaluation.None) return;

        for (int i = 0; i < compound.conditionalList.Length; i++) {
          DesignConditional child = compound.conditionalList[i]?.CargoVTwo;
          if (child != null) {
            CollectRegionsFromConditional(child, inputMessage, lance, combatState, results, depth + 1);
          }
        }
      }
    }

    private static int GetCandidateHazardTier(Vector3 candidate, CandidateSpacingContext context, bool isLanceAnchor) {
      if (context == null) return 0;

      int hazardTier = 0;
      List<Vector3> playerPoints = context.PlayerPoints;
      if (playerPoints != null && playerPoints.Count > 0) {
        float playerPrimaryDist = isLanceAnchor ? SOFT_ANCHOR_PLAYER_CLEARANCE_DIST : SOFT_PLAYER_CLEARANCE_DIST;
        float playerSecondaryDist = isLanceAnchor ? SOFT_ANCHOR_PLAYER_FALLBACK_CLEARANCE_DIST : SOFT_PLAYER_FALLBACK_CLEARANCE_DIST;
        float minPlayerSqr = GetMinFlatDistSqr(candidate, playerPoints);
        if (minPlayerSqr < playerSecondaryDist * playerSecondaryDist) {
          return 2;
        }
        if (minPlayerSqr < playerPrimaryDist * playerPrimaryDist) {
          hazardTier = 1;
        }
      }

      List<SoftClearanceZone> hazardZones = context.HazardZones;
      if (hazardZones != null && hazardZones.Count > 0) {
        for (int h = 0; h < hazardZones.Count; h++) {
          SoftClearanceZone zone = hazardZones[h];
          float dx = candidate.x - zone.Center.x;
          float dz = candidate.z - zone.Center.z;
          float distSqr = (dx * dx) + (dz * dz);
          float secSqr = isLanceAnchor ? zone.AnchorSecondarySqr : zone.MemberSecondarySqr;
          if (distSqr < secSqr) {
            return 2;
          }
          float primSqr = isLanceAnchor ? zone.AnchorPrimarySqr : zone.MemberPrimarySqr;
          if (distSqr < primSqr && hazardTier < 1) {
            hazardTier = 1;
          }
        }
      }

      return hazardTier;
    }

    protected static void PrioritiseCandidatesBySpacing(
      List<Vector3> candidates,
      CandidateSpacingContext context,
      bool isLanceAnchor = true,
      int count = -1
    ) {
      if (candidates == null || context == null || !context.HasPreferences) return;
      int limit = (count < 0 || count > candidates.Count) ? candidates.Count : count;
      if (limit <= 1) return;

      List<Vector3> otherAnchors = context.OtherLanceAnchors;
      bool checkHazards = context.HasHazardPreferences;
      bool checkLances = otherAnchors != null && otherAnchors.Count > 0;
      float interLanceSqr = SOFT_INTER_LANCE_ANCHOR_SPACING * SOFT_INTER_LANCE_ANCHOR_SPACING;

      List<Vector3>[] buckets = context.ScratchBuckets;
      if (buckets == null) {
        buckets = new List<Vector3>[6];
        context.ScratchBuckets = buckets;
      } else {
        for (int b = 0; b < buckets.Length; b++) {
          buckets[b]?.Clear();
        }
      }

      for (int i = 0; i < limit; i++) {
        Vector3 cand = candidates[i];
        int hazardTier = checkHazards ? GetCandidateHazardTier(cand, context, isLanceAnchor) : 0;
        int lanceTier = (checkLances && GetMinFlatDistSqr(cand, otherAnchors) < interLanceSqr) ? 1 : 0;
        int bucketIdx = (hazardTier * 2) + lanceTier;

        List<Vector3> bucket = buckets[bucketIdx];
        if (bucket == null) {
          bucket = new List<Vector3>(32);
          buckets[bucketIdx] = bucket;
        }
        bucket.Add(cand);
      }

      int writeIdx = 0;
      for (int b = 0; b < buckets.Length; b++) {
        List<Vector3> bucket = buckets[b];
        if (bucket == null) continue;
        for (int i = 0; i < bucket.Count; i++) {
          candidates[writeIdx++] = bucket[i];
        }
      }
    }

    private static float GetMinFlatDistSqr(Vector3 candidate, List<Vector3> points) {
      float minSqr = float.MaxValue;
      for (int i = 0; i < points.Count; i++) {
        float dx = candidate.x - points[i].x;
        float dz = candidate.z - points[i].z;
        float sqr = (dx * dx) + (dz * dz);
        if (sqr < minSqr) minSqr = sqr;
      }
      return minSqr;
    }

    private HashSet<GameObject> CollectTargetedSpawnLances() {
      HashSet<GameObject> targeted = new HashSet<GameObject>();
      if (this.EncounterRules == null || this.EncounterRules.EncounterLogic == null || this.EncounterRules.ObjectLookup == null) {
        return targeted;
      }

      for (int i = 0; i < this.EncounterRules.EncounterLogic.Count; i++) {
        if (this.EncounterRules.EncounterLogic[i] is SpawnLanceLogic spawnLogic) {
          string key = spawnLogic.TargetLanceKey;
          if (!string.IsNullOrEmpty(key)
              && this.EncounterRules.ObjectLookup.TryGetValue(key, out GameObject go)
              && go != null
              && spawnLogic.IsLanceEligibleToMove(go)) {
            targeted.Add(go);
          }
        }
      }
      return targeted;
    }

    private static List<Vector3> CollectInBoundsUnitPoints(
      GameObject lance,
      EncounterLayerData encounterLayerData,
      bool allowRootFallbackWhenNoSpawns,
      bool requireUnitToSpawn = false
    ) {
      List<Vector3> points = new List<Vector3>(4);
      if (lance == null) return points;

      UnitSpawnPointGameLogic[] spawns = lance.GetComponentsInChildren<UnitSpawnPointGameLogic>(false);
      for (int i = 0; i < spawns.Length; i++) {
        if (spawns[i] == null) continue;
        if (requireUnitToSpawn && !spawns[i].HasUnitToSpawn) continue;
        Vector3 pos = spawns[i].transform.position;
        if (encounterLayerData == null || encounterLayerData.IsInEncounterBounds(pos)) {
          points.Add(pos);
        }
      }

      if (points.Count == 0 && allowRootFallbackWhenNoSpawns && spawns.Length == 0) {
        Vector3 rootPos = lance.transform.position;
        if (encounterLayerData == null || encounterLayerData.IsInEncounterBounds(rootPos)) {
          points.Add(rootPos);
        }
      }
      return points;
    }

    protected static bool TryComputeInBoundsLanceCentroid(GameObject lance, EncounterLayerData encounterLayerData, out Vector3 centroid) {
      centroid = Vector3.zero;
      if (lance == null) return false;

      List<Vector3> points = CollectInBoundsUnitPoints(lance, encounterLayerData, allowRootFallbackWhenNoSpawns: true);
      if (points.Count == 0) return false;

      centroid = ComputePositionsCentroid(points);
      return true;
    }

    protected static Vector3 ComputePositionsCentroid(List<Vector3> positions) {
      if (positions == null || positions.Count == 0) return Vector3.zero;
      float sumX = 0f;
      float sumY = 0f;
      float sumZ = 0f;
      for (int i = 0; i < positions.Count; i++) {
        sumX += positions[i].x;
        sumY += positions[i].y;
        sumZ += positions[i].z;
      }
      float inv = 1f / positions.Count;
      return new Vector3(sumX * inv, sumY * inv, sumZ * inv);
    }

    protected static UnitType GetSpawnPointUnitType(GameObject spawnPointGo) {
      if (spawnPointGo == null) return UnitType.Mech;
      UnitSpawnPointGameLogic spLogic = spawnPointGo.GetComponent<UnitSpawnPointGameLogic>();
      if (spLogic != null && spLogic.unitType == UnitType.Vehicle) {
        return UnitType.Vehicle;
      }
      return UnitType.Mech;
    }

    protected static bool LanceHasVehicles(GameObject lance) {
      if (lance == null) return false;
      UnitSpawnPointGameLogic[] spawns = lance.GetComponentsInChildren<UnitSpawnPointGameLogic>(false);
      for (int i = 0; i < spawns.Length; i++) {
        if (spawns[i] != null && spawns[i].unitType == UnitType.Vehicle) {
          return true;
        }
      }
      return false;
    }

    protected static bool TryGetReachableHexesForLance(GameObject lance, Vector3 primaryReachTarget, List<Vector3> results) {
      if (LanceHasVehicles(lance)) {
        if (PathFinderManager.Instance.TryGetReachableHexes(primaryReachTarget, results, allowTargetZoneFallback: true, unitType: UnitType.Vehicle)
            && results.Count > 0) {
          return true;
        }
        // Vehicle target has zero vehicle-reachable hexes - do not burn budget probing Mech anchors that Vehicles will reject
        return false;
      }
      return PathFinderManager.Instance.TryGetReachableHexes(primaryReachTarget, results, allowTargetZoneFallback: true, unitType: UnitType.Mech);
    }

    protected static bool IsTooCloseToPlacedHexes(Vector3 candidate, List<Vector3> placed) {
      const float minDistSqr = 13f * 13f;
      for (int i = 0; i < placed.Count; i++) {
        float dx = candidate.x - placed[i].x;
        float dz = candidate.z - placed[i].z;
        if ((dx * dx) + (dz * dz) < minDistSqr) return true;
      }
      return false;
    }

    public bool IsLancePlayerLance(string lanceKey) {
      if (lanceKey.Contains("Player")) {
        return true;
      }
      return false;
    }
  }
}