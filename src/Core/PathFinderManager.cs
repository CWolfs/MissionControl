using UnityEngine;
using System;
using System.Collections.Generic;
using System.Reflection;

using BattleTech;
using BattleTech.Rendering.UrbanWarfare;

using Harmony;

using HBS.Collections;

using MissionControl.Utils;

namespace MissionControl {
  public class PathFinderManager {
    private static PathFinderManager instance;
    public static PathFinderManager Instance {
      get {
        if (instance == null) instance = new PathFinderManager();
        return instance;
      }
    }

    private static float MAX_SLOPE_FOR_PATHFINDING = 39f;
    private const float MIN_MECH_WALK_DISTANCE = 95f; // Slowest Assault mech walk distance (e.g. Atlas/Awesome)
    private const float BOUNDED_LOCAL_GRID_DISTANCE = 60f; // Covers ring-1/2 legal 24m hex steps without building a full 210m Spider grid
    private const int BOUNDED_LOCAL_GRID_MAX_BUILD_STEPS = 2000;
    private const float UNWALKABLE_STEP_COST_THRESHOLD = 99999f;
    internal static float MaxSlopeForPathfinding => MAX_SLOPE_FOR_PATHFINDING;
    internal const float MinMechWalkDistance = MIN_MECH_WALK_DISTANCE;
    internal const float UnwalkableStepCostThreshold = UNWALKABLE_STEP_COST_THRESHOLD;
    private const float MAX_TERRAIN_HEIGHT_MISMATCH = 1.0f;
    private const float BUILDING_SAMPLE_OFFSET_DIAG = 2.13f; // 1.5m X/Z building raycast offset in MapMetaDataExporter
    private const float MAX_OVERHEAD_CLEARANCE = 15f;
    private const int MAX_PHYSICS_BUFFER_SIZE = 1024;
    private static readonly FieldInfo PathNodeGridOpenField = AccessTools.Field(typeof(PathNodeGrid), "open");
    private static readonly MethodInfo AbstractActorSubscribeMessagesMethod = AccessTools.Method(typeof(AbstractActor), "SubscribeMessages");
    private static bool layersInitialised = false;
    private static int terrainLayer = -1;
    private static int obstructionLayer = -1;
    private static int noCollisionLayer = -1;
    private static int groundRaycastMask = Physics.DefaultRaycastLayers;

    public static int GroundRaycastMask {
      get {
        EnsureLayersInitialised();
        return groundRaycastMask;
      }
    }

    private static void EnsureLayersInitialised() {
      if (layersInitialised) return;
      terrainLayer = LayerMask.NameToLayer("Terrain");
      obstructionLayer = LayerMask.NameToLayer("Obstruction");
      noCollisionLayer = LayerMask.NameToLayer("NoCollision");
      groundRaycastMask = Physics.DefaultRaycastLayers;
      if (noCollisionLayer >= 0) {
        groundRaycastMask &= ~(1 << noCollisionLayer);
      }
      layersInitialised = true;
    }

    private Mech pathFinderMech;
    private bool pathFinderMechInitialised = false;
    private bool isSpawnSessionActive = false;
    private SpawnNavigationMap spawnNavMap;
    private SpawnNavigationMap vehicleSpawnNavMap;
    private Dictionary<Vector3, Vector3> vehicleTargetCache;
    private Dictionary<GameObject, Vector3> sessionPlacedLanceAnchors;
    private HashSet<GameObject> sessionExcludedLances;
    private UnitSpawnPointGameLogic[] cachedUnitSpawns;
    private EncounterLayerData cachedUnitSpawnsLayer;
    private RaycastHit[] groundRaycastHits = new RaycastHit[32];
    private Collider[] overheadOverlapBuffer = new Collider[32];
    // private Vehicle pathFinderVehicle;

    private Dictionary<string, float> estimatesOfBadPathfings = new Dictionary<string, float>();

    private PathFinderManager() {
      Init();
    }

    public void Init() {
      pathFinderMech = CreatePathFinderMech();
      pathFinderMechInitialised = false;
      spawnNavMap = null;
      vehicleSpawnNavMap = null;
      vehicleTargetCache?.Clear();
      sessionPlacedLanceAnchors?.Clear();
      // pathFinderVehicle = CreatePathFindingVehicle();
    }

    public void BeginSpawnSession() {
      isSpawnSessionActive = true;
      spawnNavMap = null;
      vehicleSpawnNavMap = null;
      vehicleTargetCache?.Clear();
      sessionPlacedLanceAnchors?.Clear();
      sessionExcludedLances?.Clear();
      cachedUnitSpawns = null;
      cachedUnitSpawnsLayer = null;
      estimatesOfBadPathfings.Clear();
    }

    public void EndSpawnSession() {
      isSpawnSessionActive = false;
      spawnNavMap = null;
      vehicleSpawnNavMap = null;
      vehicleTargetCache?.Clear();
      sessionPlacedLanceAnchors?.Clear();
      sessionExcludedLances?.Clear();
      cachedUnitSpawns = null;
      cachedUnitSpawnsLayer = null;
      Array.Clear(overheadOverlapBuffer, 0, overheadOverlapBuffer.Length);
      Array.Clear(groundRaycastHits, 0, groundRaycastHits.Length);
      Reset();
    }

    public bool IsSpawnSessionActive => isSpawnSessionActive;

    internal void RecordPlacedLanceAnchor(GameObject lance, Vector3 anchorPosition) {
      if (!isSpawnSessionActive || lance == null) return;
      if (sessionPlacedLanceAnchors == null) {
        sessionPlacedLanceAnchors = new Dictionary<GameObject, Vector3>(8);
      }
      sessionPlacedLanceAnchors[lance] = anchorPosition;
    }

    internal void RemovePlacedLanceAnchor(GameObject lance) {
      if (lance == null || sessionPlacedLanceAnchors == null) return;
      sessionPlacedLanceAnchors.Remove(lance);
    }

    internal bool HasPlacedLanceAnchor(GameObject lance) {
      return isSpawnSessionActive && lance != null && sessionPlacedLanceAnchors != null && sessionPlacedLanceAnchors.ContainsKey(lance);
    }

    internal void ExcludeLanceFromSpawnSession(GameObject lance) {
      if (lance == null) return;
      if (sessionExcludedLances == null) {
        sessionExcludedLances = new HashSet<GameObject>();
      }
      sessionExcludedLances.Add(lance);
      cachedUnitSpawns = null;
    }

    internal bool IsLanceExcludedFromSpawnSession(GameObject lance) {
      if (lance == null || sessionExcludedLances == null || sessionExcludedLances.Count == 0) return false;
      if (sessionExcludedLances.Contains(lance)) return true;

      Transform current = lance.transform.parent;
      while (current != null) {
        if (sessionExcludedLances.Contains(current.gameObject)) return true;
        if (current.GetComponent<EncounterLayerData>() != null) break;
        current = current.parent;
      }
      return false;
    }

    internal void CollectSessionPlacedLanceAnchors(GameObject excludeLance, List<Vector3> results) {
      if (results == null) return;
      results.Clear();
      if (!isSpawnSessionActive || sessionPlacedLanceAnchors == null) return;
      foreach (KeyValuePair<GameObject, Vector3> kvp in sessionPlacedLanceAnchors) {
        if (kvp.Key != null && kvp.Key != excludeLance && kvp.Key.activeInHierarchy) {
          results.Add(kvp.Value);
        }
      }
    }

    public static void InvalidateNavigationMap() {
      if (instance == null) return;
      instance.spawnNavMap = null;
      instance.vehicleSpawnNavMap = null;
      instance.vehicleTargetCache?.Clear();
    }

    internal SpawnNavigationMap GetOrCreateSpawnNavigationMap(
      CombatGameState combatState,
      EncounterLayerData encounterLayerData,
      Vector3 seedPosition,
      UnitType unitType = UnitType.Mech
    ) {
      if (!isSpawnSessionActive || combatState == null || encounterLayerData == null) return null;
      // Hex navigation map & ring-1/2 legal-destination verifier require BattleTech's hex grid mode
      if (combatState.Constants?.MoveConstants != null && !combatState.Constants.MoveConstants.ExperimentalFlag) {
        return null;
      }

      if (unitType == UnitType.Vehicle) {
        if (vehicleSpawnNavMap != null && vehicleSpawnNavMap.MatchesContext(combatState, encounterLayerData)) {
          return vehicleSpawnNavMap;
        }
        vehicleTargetCache = new Dictionary<Vector3, Vector3>();
        vehicleSpawnNavMap = SpawnNavigationMap.TryCreate(this, combatState, encounterLayerData, seedPosition, UnitType.Vehicle);
        return vehicleSpawnNavMap;
      }

      if (spawnNavMap != null && spawnNavMap.MatchesContext(combatState, encounterLayerData)) {
        return spawnNavMap;
      }
      spawnNavMap = SpawnNavigationMap.TryCreate(this, combatState, encounterLayerData, seedPosition, UnitType.Mech);
      return spawnNavMap;
    }

    internal bool TryPrepareProbeGrid(Vector3 seedPosition, out AbstractActor probeActor, out PathNodeGrid probeGrid) {
      probeActor = null;
      probeGrid = null;
      try {
        probeActor = GetPathFindingActor(UnitType.Mech);
        if (probeActor == null) return false;
        SetupPathfindingActor(seedPosition, probeActor);
        probeGrid = probeActor.Pathing?.CurrentGrid;
        return probeGrid != null;
      } catch (Exception e) {
        Main.LogDebug($"[PFM.TryPrepareProbeGrid] Failed to prepare probe grid: {e.Message}");
        return false;
      }
    }

    // Binary-compatible forwarding overload for external mods compiled against the 3-arg signature
    public bool TryGetReachableHexes(Vector3 targetPosition, List<Vector3> results, bool allowTargetZoneFallback = true) {
      return TryGetReachableHexes(targetPosition, results, allowTargetZoneFallback, UnitType.Mech);
    }

    public bool TryGetReachableHexes(Vector3 targetPosition, List<Vector3> results, bool allowTargetZoneFallback, UnitType unitType) {
      if (results == null) return false;
      results.Clear();

      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, targetPosition, unitType);
      if (navMap == null) return false;

      if (unitType == UnitType.Vehicle) {
        Vector3 vehTarget = ResolveVehicleReachabilityTarget(combatState, encounterLayerData, navMap, targetPosition, allowTargetZoneFallback);
        return navMap.TryGetReachableHexes(vehTarget, allowTargetZoneFallback, results);
      }

      return navMap.TryGetReachableHexes(targetPosition, allowTargetZoneFallback, results);
    }

    private Vector3 ResolveVehicleReachabilityTarget(
      CombatGameState combatState,
      EncounterLayerData encounterLayerData,
      SpawnNavigationMap vehicleNavMap,
      Vector3 targetPosition,
      bool allowTargetZoneFallback
    ) {
      // Exact-target requests never substitute a proxy target
      if (!allowTargetZoneFallback) return targetPosition;

      if (vehicleTargetCache != null && vehicleTargetCache.TryGetValue(targetPosition, out Vector3 cachedTarget)) {
        return cachedTarget;
      }

      // Preserve any existing valid vehicle component on targetPosition (exact, 25m zone, or outside-bounds terminal)
      List<Vector3> scratch = new List<Vector3>(128);
      if (vehicleNavMap.TryGetReachableHexes(targetPosition, allowTargetZoneFallback: true, scratch) && scratch.Count > 0) {
        if (vehicleTargetCache != null) vehicleTargetCache[targetPosition] = targetPosition;
        return targetPosition;
      }

      // Only when targetPosition has zero vehicle-reachable hexes (e.g. Mech target on a 31-39 deg hilltop >25m from <=30 deg terrain),
      // look within a tight 2-ring (48m) perimeter for the nearest vehicle-dry hex that is ALSO connected to targetPosition on the Mech graph
      // so we never jump across a cliff to the wrong side of an obstacle
      Vector3 bestCandidate = targetPosition;
      SpawnNavigationMap mechNavMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, targetPosition, UnitType.Mech);
      if (combatState?.HexGrid != null && mechNavMap != null) {
        List<Vector3> nearby = combatState.HexGrid.GetGridPointsAroundPointWithinRadius(targetPosition, 2);
        nearby.Sort((a, b) => {
          float da = ((a.x - targetPosition.x) * (a.x - targetPosition.x)) + ((a.z - targetPosition.z) * (a.z - targetPosition.z));
          float db = ((b.x - targetPosition.x) * (b.x - targetPosition.x)) + ((b.z - targetPosition.z) * (b.z - targetPosition.z));
          return da.CompareTo(db);
        });

        for (int i = 0; i < nearby.Count; i++) {
          Vector3 hex = nearby[i].GetClosestHexLerpedPointOnGrid();
          if (encounterLayerData != null && !encounterLayerData.IsInEncounterBounds(hex)) continue;
          if (!vehicleNavMap.IsHexValidDrySpawn(hex)) continue;
          if (!mechNavMap.CanReachTarget(hex, targetPosition, allowTargetZoneFallback: true, requireNonTrivialPath: false, out _)) continue;
          if (vehicleNavMap.TryGetReachableHexes(hex, allowTargetZoneFallback: false, scratch) && scratch.Count > 0) {
            bestCandidate = hex;
            break;
          }
        }
      }

      if (vehicleTargetCache != null) vehicleTargetCache[targetPosition] = bestCandidate;
      return bestCandidate;
    }

    internal bool TryCanReachTargetInSession(
      Vector3 candidatePosition,
      Vector3 targetPosition,
      bool allowTargetZoneFallback,
      bool requireNonTrivialPath,
      out bool reachable
    ) {
      reachable = false;
      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, candidatePosition);
      if (navMap == null) return false;

      reachable = navMap.CanReachTarget(candidatePosition, targetPosition, allowTargetZoneFallback, requireNonTrivialPath, out _);
      return true;
    }

    // Binary-compatible forwarding overload for external mods compiled against the 6-arg signature
    public bool IsHexValidForSpawnSession(
      Vector3 candidatePosition,
      Vector3 primaryTarget,
      Vector3? secondaryTarget = null,
      GameObject ignoreSpawnGo = null,
      bool requireNonTrivialPrimary = false,
      bool requireNonTrivialSecondary = false
    ) {
      return IsHexValidForSpawnSession(
        candidatePosition,
        primaryTarget,
        secondaryTarget,
        ignoreSpawnGo,
        requireNonTrivialPrimary,
        requireNonTrivialSecondary,
        UnitType.Mech
      );
    }

    public bool IsHexValidForSpawnSession(
      Vector3 candidatePosition,
      Vector3 primaryTarget,
      Vector3? secondaryTarget,
      GameObject ignoreSpawnGo,
      bool requireNonTrivialPrimary,
      bool requireNonTrivialSecondary,
      UnitType unitType
    ) {
      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      if (combatState == null || encounterLayerData == null) return false;
      if (!encounterLayerData.IsInEncounterBounds(candidatePosition)) return false;
      if (candidatePosition.IsTooCloseToAnotherSpawn(ignoreSpawnGo)) return false;

      if (unitType == UnitType.Vehicle) {
        SpawnNavigationMap vehNavMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, candidatePosition, UnitType.Vehicle);
        if (vehNavMap != null) {
          if (!vehNavMap.IsHexValidDrySpawn(candidatePosition)) return false;
          Vector3 vehPrimary = ResolveVehicleReachabilityTarget(combatState, encounterLayerData, vehNavMap, primaryTarget, allowTargetZoneFallback: true);
          if (!vehNavMap.CanReachTarget(candidatePosition, vehPrimary, allowTargetZoneFallback: true, requireNonTrivialPath: requireNonTrivialPrimary, out _)) {
            return false;
          }
          if (secondaryTarget.HasValue) {
            Vector3 vehSecondary = ResolveVehicleReachabilityTarget(combatState, encounterLayerData, vehNavMap, secondaryTarget.Value, allowTargetZoneFallback: true);
            if (!vehNavMap.CanReachTarget(candidatePosition, vehSecondary, allowTargetZoneFallback: true, requireNonTrivialPath: requireNonTrivialSecondary, out _)) {
              return false;
            }
          }
          if (!vehNavMap.HasAffordableVehicleExit(candidatePosition, MIN_MECH_WALK_DISTANCE)) return false;

          // Also verify via the Mech PathNodeGrid probe so any Harmony patches on PathNodeGrid (e.g. CustomUnits) are honoured
          SpawnNavigationMap mechNavMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, candidatePosition, UnitType.Mech);
          return VerifyLocalPathingForShortlistedCandidate(mechNavMap, candidatePosition, UnitType.Mech);
        }

        // Fallback when hex navigation map is unavailable: still enforce vehicle 30 deg slope limit before Mech fallback
        if (!EvaluateDrySpawnLive(combatState, candidatePosition, 30f)) return false;
      }

      SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, candidatePosition);
      if (navMap == null) {
        if (!IsSpawnValid(ignoreSpawnGo, candidatePosition, primaryTarget, UnitType.Mech, ignoreSpawnGo != null ? ignoreSpawnGo.name : "SpawnSession")) {
          return false;
        }
        if (secondaryTarget.HasValue
            && !IsSpawnValid(ignoreSpawnGo, candidatePosition, secondaryTarget.Value, UnitType.Mech, ignoreSpawnGo != null ? ignoreSpawnGo.name : "SpawnSession")) {
          return false;
        }
        return true;
      }

      if (!navMap.IsHexValidDrySpawn(candidatePosition)) return false;
      if (!navMap.CanReachTarget(candidatePosition, primaryTarget, allowTargetZoneFallback: true, requireNonTrivialPath: requireNonTrivialPrimary, out _)) {
        return false;
      }
      if (secondaryTarget.HasValue
          && !navMap.CanReachTarget(candidatePosition, secondaryTarget.Value, allowTargetZoneFallback: true, requireNonTrivialPath: requireNonTrivialSecondary, out _)) {
        return false;
      }

      // Candidate passed O(1) dry + component checks; verify bounded local PathNodeGrid walkability
      return VerifyLocalPathingForShortlistedCandidate(navMap, candidatePosition, UnitType.Mech);
    }

    public void GetSpawnNavigationStats(out int hexNodes, out int edges, out int dryEvaluations, out int components, out double floodMs) {
      if (spawnNavMap == null) {
        hexNodes = 0;
        edges = 0;
        dryEvaluations = 0;
        components = 0;
        floodMs = 0;
        return;
      }
      hexNodes = spawnNavMap.HexNodesEvaluated;
      edges = spawnNavMap.EdgesEvaluated;
      dryEvaluations = spawnNavMap.DrySpawnCacheEvaluations;
      components = spawnNavMap.ComponentsFlooded;
      floodMs = spawnNavMap.TotalFloodMs;
    }

    private bool VerifyLocalPathingForShortlistedCandidate(
      SpawnNavigationMap navMap,
      Vector3 position,
      UnitType type
    ) {
      AbstractActor pathfindingActor = GetPathFindingActor(type);
      if (pathfindingActor == null) return false;

      CombatGameState combatState = pathfindingActor.Combat ?? UnityGameInstance.BattleTechGame?.Combat;
      if (combatState == null || combatState.HexGrid == null) return false;

      // Only cache local grid walkability when no other live actors are on the map (standard SCENE_MANIPULATION deployment);
      // mid-combat reinforcement sessions bypass cache reads and writes so changing actor occupancy cannot go stale
      bool allowLocalCache = navMap != null && !HasOtherLiveActors(combatState, pathfindingActor);
      if (allowLocalCache && navMap.TryGetCachedLocalWalkable(position, out bool cachedWalkable)) {
        return cachedWalkable;
      }

      try {
        float fastBudget = GetBoundedLocalGridBudget(pathfindingActor, combatState.HexGrid);
        SetupPathfindingActor(position, pathfindingActor, fastBudget);
        PathNodeGrid pathGrid = pathfindingActor.Pathing.CurrentGrid;
        PathNode positionPathNode = pathGrid.GetValidPathNodeAt(position, fastBudget);
        if (positionPathNode == null) {
          if (allowLocalCache) navMap.SetCachedLocalWalkable(position, false);
          return false;
        }

        if (!HasValidNeighboursOnPreparedGrid(pathfindingActor, positionPathNode)) {
          if (allowLocalCache) navMap.SetCachedLocalWalkable(position, false);
          return false;
        }

        bool hasLegalDestination = TryFindReachableLegalDestinationHexOnPreparedGrid(
          combatState.HexGrid,
          pathGrid,
          position,
          fastBudget,
          out bool searchCompleted
        );

        if (!hasLegalDestination) {
          // Rare miss at fast budget (e.g. rough uphill costing 60-95 movement): confirm against full Assault budget before rejecting
          float fullAssaultBudget = Mathf.Min(pathfindingActor.MaxWalkDistance, MIN_MECH_WALK_DISTANCE);
          if (fullAssaultBudget > fastBudget + 0.5f) {
            SetupPathfindingActor(position, pathfindingActor, fullAssaultBudget);
            pathGrid = pathfindingActor.Pathing.CurrentGrid;
            hasLegalDestination = TryFindReachableLegalDestinationHexOnPreparedGrid(
              combatState.HexGrid,
              pathGrid,
              position,
              fullAssaultBudget,
              out searchCompleted
            );
          }
        }

        if (allowLocalCache && (hasLegalDestination || searchCompleted)) {
          navMap.SetCachedLocalWalkable(position, hasLegalDestination);
        }
        return hasLegalDestination;
      } catch (Exception e) {
        Main.LogDebug($"[PFM.VerifyLocalPathingForShortlistedCandidate] Caught error at '{position}': {e.Message}");
        return false;
      }
    }

    private static bool HasOtherLiveActors(CombatGameState combatState, AbstractActor probeActor) {
      List<AbstractActor> actors = combatState.AllActors;
      if (actors == null || actors.Count == 0) return false;
      for (int i = 0; i < actors.Count; i++) {
        AbstractActor actor = actors[i];
        if (actor != null && !ReferenceEquals(actor, probeActor) && !actor.IsDead) {
          return true;
        }
      }
      return false;
    }

    private static float GetBoundedLocalGridBudget(AbstractActor pathfindingActor, HexGrid hexGrid) {
      float hexWidth = (hexGrid != null && hexGrid.HexWidth > 1f) ? hexGrid.HexWidth : 24f;
      float targetBudget = Mathf.Max(BOUNDED_LOCAL_GRID_DISTANCE, hexWidth * 2.5f);
      return Mathf.Min(pathfindingActor.MaxWalkDistance, Mathf.Min(MIN_MECH_WALK_DISTANCE, targetBudget));
    }

    private static bool TryFindReachableLegalDestinationHexOnPreparedGrid(
      HexGrid hexGrid,
      PathNodeGrid pathGrid,
      Vector3 originPosition,
      float maxCost,
      out bool searchCompleted
    ) {
      HBS.Math.HexPoint3 centerHex = hexGrid.GetClosestHexPoint3OnGrid(originPosition);
      const int maxBatches = 3;

      for (int batch = 0; batch < maxBatches; batch++) {
        pathGrid.UpdateBuild(BOUNDED_LOCAL_GRID_MAX_BUILD_STEPS);

        // Ring 1 (6 immediate 24m hexes) handles almost all valid spawns on the first lookup
        for (int dir = 0; dir < 6; dir++) {
          HBS.Math.HexPoint3 ring1Hex = centerHex.Step(dir);
          Vector3 ring1Pos = hexGrid.HexPoint3ToCartesianWorld(ring1Hex);
          if (pathGrid.GetValidPathNodeAt(ring1Pos, maxCost) != null) {
            searchCompleted = true;
            return true;
          }
        }

        // Ring 2 fallback in case ring-1 hex centres are obstructed while a 12m path squeezes around them
        for (int dq = -2; dq <= 2; dq++) {
          for (int dr = -2; dr <= 2; dr++) {
            int ds = -dq - dr;
            int hexDist = (Math.Abs(dq) + Math.Abs(dr) + Math.Abs(ds)) / 2;
            if (hexDist != 2) continue;

            Vector3 ring2Pos = hexGrid.HexPoint3ToCartesianWorld(new HBS.Math.HexPoint3(centerHex.q + dq, centerHex.r + dr));
            if (pathGrid.GetValidPathNodeAt(ring2Pos, maxCost) != null) {
              searchCompleted = true;
              return true;
            }
          }
        }

        if (pathGrid.OpenCount == 0) {
          searchCompleted = true;
          return false;
        }
      }

      searchCompleted = pathGrid.OpenCount == 0;
      return false;
    }

    public static void InvalidateSpawnPointCache() {
      if (instance == null) return;
      instance.cachedUnitSpawns = null;
      instance.cachedUnitSpawnsLayer = null;
    }

    public static UnitSpawnPointGameLogic[] GetUnitSpawnPointsForOccupancyCheck(EncounterLayerData encounterLayerData) {
      if (encounterLayerData == null) return Array.Empty<UnitSpawnPointGameLogic>();
      if (instance != null && instance.isSpawnSessionActive) {
        if (instance.cachedUnitSpawns == null || instance.cachedUnitSpawnsLayer != encounterLayerData) {
          instance.cachedUnitSpawns = FilterActiveOccupancySpawns(encounterLayerData.GetComponentsInChildren<UnitSpawnPointGameLogic>(true));
          instance.cachedUnitSpawnsLayer = encounterLayerData;
        }
        return instance.cachedUnitSpawns;
      }
      return FilterActiveOccupancySpawns(encounterLayerData.GetComponentsInChildren<UnitSpawnPointGameLogic>(false));
    }

    private static UnitSpawnPointGameLogic[] FilterActiveOccupancySpawns(UnitSpawnPointGameLogic[] rawSpawns) {
      if (rawSpawns == null || rawSpawns.Length == 0) return Array.Empty<UnitSpawnPointGameLogic>();
      List<UnitSpawnPointGameLogic> eligible = new List<UnitSpawnPointGameLogic>(rawSpawns.Length);
      for (int i = 0; i < rawSpawns.Length; i++) {
        UnitSpawnPointGameLogic sp = rawSpawns[i];
        if (sp == null || IsSpawnPointContractDisabled(sp)) continue;
        eligible.Add(sp);
      }
      return eligible.ToArray();
    }

    private static bool IsSpawnPointContractDisabled(UnitSpawnPointGameLogic spawnPoint) {
      if (spawnPoint == null || spawnPoint.IsState(EncounterObjectStatus.Finished)) return true;
      if (instance != null && instance.IsLanceExcludedFromSpawnSession(spawnPoint.gameObject)) return true;

      Transform current = spawnPoint.transform;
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

    private Mech CreatePathFinderMech() {
      GameInstance game = UnityGameInstance.BattleTechGame;
      CombatGameState combatState = game.Combat;
      string spawnerId = Guid.NewGuid().ToString();
      string uniqueId = $"{spawnerId}.9999999999";

      HeraldryDef heraldryDef = null;
      combatState.DataManager.Heraldries.TryGet(HeraldryDef.HeraldyrDef_SinglePlayerSkirmishPlayer1, out heraldryDef);

      MechDef mechDef = null;
      combatState.DataManager.MechDefs.TryGet("mechdef_spider_SDR-5V", out mechDef);

      PilotDef pilotDef = null;
      combatState.DataManager.PilotDefs.TryGet("pilot_default", out pilotDef);
      Mech mech = new Mech(mechDef, pilotDef, new TagSet(), uniqueId, combatState, spawnerId, heraldryDef);
      return mech;
    }

    /*
    private Vehicle CreatePathFindingVehicle() {
      GameInstance game = UnityGameInstance.BattleTechGame;
      CombatGameState combatState = game.Combat;
      string spawnerId = Guid.NewGuid().ToString();
      string uniqueId = $"{spawnerId}.9999999998";

      HeraldryDef heraldryDef = null;
      combatState.DataManager.Heraldries.TryGet(HeraldryDef.HeraldyrDef_SinglePlayerSkirmishPlayer1, out heraldryDef);

      VehicleDef vehicleDef = null;
      combatState.DataManager.VehicleDefs.TryGet("vehicledef_DEMOLISHER", out vehicleDef);

      PilotDef pilotDef = null;
      combatState.DataManager.PilotDefs.TryGet("pilot_default", out pilotDef);
      Vehicle vehicle = new Vehicle(vehicleDef, pilotDef, new TagSet(), uniqueId, combatState, spawnerId, heraldryDef);

      return vehicle;
    }
    */

    public void RequestPathFinderMech() {
      Main.LogDebug("[PFM] Requesting path finder mech");
      if (pathFinderMech == null) Init();
      DataManager.Instance.RequestResourcesAndProcess(BattleTechResourceType.Prefab, pathFinderMech.MechDef.Chassis.PrefabIdentifier);
    }

    /*
    public void RequestPathFinderVehicle() {
      Main.LogDebug("[PFM] Requesting path finder vehicle");
      if (pathFinderVehicle == null) Init();
      DataManager.Instance.RequestResourcesAndProcess(BattleTechResourceType.Prefab, pathFinderVehicle.VehicleDef.Chassis.PrefabIdentifier);
    }
    */

    private AbstractActor GetPathFindingActor(UnitType type) {
      if (type == UnitType.Mech) {
        if (pathFinderMech == null) Init();
        return pathFinderMech;
        // } else if (type == UnitType.Vehicle) {
        //   return pathFinderVehicle;
      }

      return null;
    }

    private void RemovePathingFromManager(AbstractActor pathfindingActor) {
      if (pathfindingActor?.Pathing == null || pathfindingActor.Combat?.PathingManager == null) return;
      pathfindingActor.Combat.PathingManager.PathsToBuild.Remove(pathfindingActor.Pathing);
      pathfindingActor.Combat.PathingManager.BlockingPaths.Remove(pathfindingActor.Pathing);
    }

    private void SetupPathfindingActor(Vector3 position, AbstractActor pathfindingActor, float? maxDistanceOverride = null) {
      if (!pathFinderMechInitialised && ReferenceEquals(pathfindingActor, pathFinderMech)) {
        pathfindingActor.Init(position, 0, false);
        pathFinderMechInitialised = true;
        UnsubscribePathfinders();
      } else {
        pathfindingActor.CurrentPosition = position;
      }

      if (pathfindingActor.GameRep == null) {
        pathfindingActor.InitGameRep(null);
      } else {
        pathfindingActor.GameRep.transform.position = position;
      }

      pathfindingActor.Pathing.SetWalking();
      float gridMaxDistance = maxDistanceOverride.HasValue
        ? Mathf.Min(pathfindingActor.MaxWalkDistance, maxDistanceOverride.Value)
        : pathfindingActor.MaxWalkDistance;
      pathfindingActor.Pathing.CurrentGrid.ResetPathGrid(
        position,
        0f,
        pathfindingActor.PathingCaps,
        gridMaxDistance,
        MoveType.Walking
      );
      RemovePathingFromManager(pathfindingActor);
    }

    public bool IsSpawnValid(GameObject spawnGo, Vector3 position, Vector3 validityPosition, UnitType type, string identifier) {
      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      if (combatState == null || combatState.MapMetaData == null || combatState.HexGrid == null || encounterLayerData == null) {
        return false;
      }
      MapTerrainDataCell cellData = combatState.MapMetaData.GetCellAt(position);
      if (cellData == null) return false;

      Main.LogDebug($"");
      Main.LogDebug($"-------- [PFM.IsSpawnValid] [{identifier}] --------");

      if (position.IsTooCloseToAnotherSpawn(spawnGo)) {
        Main.LogDebug($"[PFM] Position '{position}' is too close to another spawn point. Not a valid location.");
        return false;
      }

      if (!encounterLayerData.IsInEncounterBounds(position)) return false;

      if (type == UnitType.Mech) {
        SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, position);
        if (navMap != null) {
          if (!navMap.IsHexValidDrySpawn(position)) {
            Reset();
            return false;
          }
          if (!navMap.CanReachTarget(position, validityPosition, allowTargetZoneFallback: true, requireNonTrivialPath: true, out bool targetUnreachable)) {
            if (targetUnreachable) {
              WasABadPathfindTest(validityPosition);
            } else {
              Reset();
            }
            return false;
          }

          // O(1) connected-component shortlist passed; verify bounded local PathNodeGrid walkability for the probe actor
          bool localOk = VerifyLocalPathingForShortlistedCandidate(navMap, position, type);
          Reset();
          return localOk;
        }
      }

      float nonSessionMaxSlope = (type == UnitType.Vehicle) ? 30f : MAX_SLOPE_FOR_PATHFINDING;
      if (!EvaluateDrySpawnLive(combatState, position, nonSessionMaxSlope)) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Spawn point at '{position}' failed dry-spawn / surface validation. Not a valid spawn");
        return false;
      }

      float pathFindingZoneRadius = 25f;
      AbstractActor pathfindingActor = null;
      PathNode positionPathNode = null;
      try {
        pathfindingActor = GetPathFindingActor(type);
        if (pathfindingActor == null) return false;
        SetupPathfindingActor(position, pathfindingActor);
        PathNodeGrid pathfinderPathGrid = pathfindingActor.Pathing.CurrentGrid;
        positionPathNode = pathfinderPathGrid.GetValidPathNodeAt(position, pathfindingActor.Pathing.MaxCost);
        if (positionPathNode == null) {
          Reset();
          return false;
        }
      } catch (Exception e) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Caught error in 'pathfinderPathGrid.GetValidPathNodeAt' chunk. Flagging as invalid spawn. Select a new spawn point. {e.Message}, {e.StackTrace}");
        WasABadPathfindTest(validityPosition);
        CleanupStandaloneReps();
        return false;
      }

      if (positionPathNode == null) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] PositionPathNode not set from 'pathfinderPathGrid.GetValidPathNodeAt'. No valid path found so not a valid spawn.");
        WasABadPathfindTest(validityPosition);
        CleanupStandaloneReps();
        return false;
      }

      List<Vector3> path = null;
      bool targetIsWalkableHex = IsCellValidDrySpawn(combatState, validityPosition);
      float effectiveTargetRadius = targetIsWalkableHex ? 0f : pathFindingZoneRadius;
      HBS.Math.HexPoint3 goalHex = combatState.HexGrid.GetClosestHexPoint3OnGrid(validityPosition);
      bool reachedExactGoal = false;
      try {
        pathfindingActor.Pathing.SetWalking();
        DynamicLongRangePathfinder.PointWithCost pointWithCost = new DynamicLongRangePathfinder.PointWithCost(combatState.HexGrid.GetClosestHexPoint3OnGrid(positionPathNode.Position), 0, (validityPosition - positionPathNode.Position).magnitude);
        List<DynamicLongRangePathfinder.PointWithCost> rawPath = DynamicLongRangePathfinder.FindPath(
          new List<DynamicLongRangePathfinder.PointWithCost>() { pointWithCost },
          goalHex,
          pathfindingActor,
          MoveType.Walking,
          effectiveTargetRadius,
          actorAware: false
        );
        if (rawPath != null && rawPath.Count > 0) {
          reachedExactGoal = rawPath[rawPath.Count - 1].point.Equals(goalHex);
          path = rawPath.ConvertAll(p => combatState.HexGrid.HexPoint3ToCartesianWorld(p.point));
        }
      } catch (Exception e) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Caught error in 'DynamicLongRangePathfinder' chunk. Flagging as invalid spawn. Select a new spawn point. {e.Message}, {e.StackTrace}");
        WasABadPathfindTest(validityPosition);
        CleanupStandaloneReps();
        return false;
      }

      if (path == null) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Path not set from DynamicLongRangePathfinder so not a valid spawn.");
        WasABadPathfindTest(validityPosition);
        CleanupStandaloneReps();
        return false;
      }

      Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Path count is: '{path.Count}', Current position is: '{position}'");

      // GUARD: Against deep water, impassables, out-of-bounds waypoints, and unwalkable cliffs that DynamicLongRangePathfinder walks over
      if (HasPathImpassableOrDeepWaterTiles(combatState, pathfindingActor.Pathing.CurrentGrid, path, validityPosition)) {
        Reset();
        return false;
      }

      bool endpointMatchesGoal = targetIsWalkableHex
        ? reachedExactGoal
        : (path[path.Count - 1].DistanceFlat(validityPosition) <= pathFindingZoneRadius);

      if (path != null && path.Count > 1 && endpointMatchesGoal) {
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Path count is: '{path.Count}', Current position is: '{position}'");
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Last point is '{path[path.Count - 1]}', Validity position is '{validityPosition}'");
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Distance from last path to valdity position is: '{(path[path.Count - 1].DistanceFlat(validityPosition))}' and is it within zone radius? '{(path[path.Count - 1].DistanceFlat(validityPosition) <= pathFindingZoneRadius)}'");
        Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Has valid long range path finding");
        if (HasValidNeighboursOnPreparedGrid(pathfindingActor, positionPathNode)) {
          Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Has at least two valid neighbours");

          if (HasValidLocalPathfindingOnPreparedGrid(pathfindingActor, validityPosition)) {
            Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Has a valid path");
            Reset();
            Main.LogDebug($"-------- END [PFM.IsSpawnValid] [{identifier}] END --------");
            Main.LogDebug($"");
            return true;
          } else {
            Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Does NOT have a valid path");
          }
        } else {
          Main.LogDebug($"[PFM.IsSpawnValid] [{identifier}] Does not have two valid neighbours");
        }
      }

      Main.LogDebug($"-------- END [PFM.IsSpawnValid] [{identifier}] END --------");
      Main.LogDebug($"");
      Reset();
      return false;
    }

    private bool HasPathImpassableOrDeepWaterTiles(CombatGameState combatState, PathNodeGrid pathGrid, List<Vector3> path, Vector3 validityPosition) {
      if (path == null || path.Count == 0) return true;

      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      bool targetInBounds = encounterLayerData != null && encounterLayerData.IsInEncounterBounds(validityPosition);
      float maxSteepness = (pathGrid != null && pathGrid.Capabilities != null)
        ? Mathf.Min(MAX_SLOPE_FOR_PATHFINDING, pathGrid.Capabilities.MaxSteepness)
        : MAX_SLOPE_FOR_PATHFINDING;
      float maxGrade = (pathGrid != null && pathGrid.Capabilities != null)
        ? pathGrid.Capabilities.MaxGrade
        : 0.8f;

      MapTerrainDataCell prevCell = null;
      Vector3 prevPosWithHeight = Vector3.zero;

      for (int i = 0; i < path.Count; i++) {
        Vector3 position = path[i];
        if (encounterLayerData != null && !encounterLayerData.IsInEncounterBounds(position)) {
          if (i < path.Count - 1 || targetInBounds) {
            Main.LogDebug($"[PFM.HasPathImpassableOrDeepWaterTiles] Path tile '{position}' is outside encounter bounds");
            return true;
          }
        }

        MapTerrainDataCell cellData = combatState.MapMetaData.GetCellAt(position);
        if (cellData == null) return true;

        if (IsCellImpassableOrDeepWater(combatState, cellData, allowTraversableStructureOverWater: true)) {
          Main.LogDebug("[PFM.HasPathImpassableOrDeepWaterTiles] Path has impassable or deep water tiles in it");
          return true;
        }

        bool isTraversableStructure = IsTraversableStructureCell(combatState, cellData);
        if (!isTraversableStructure && cellData.cachedSteepness > maxSteepness) {
          Main.LogDebug($"[PFM.HasPathImpassableOrDeepWaterTiles] Path tile steepness '{cellData.cachedSteepness}' exceeds walkable limit '{maxSteepness}'");
          return true;
        }

        Vector3 posWithHeight = new Vector3(position.x, cellData.cachedHeight, position.z);
        if (i > 0 && prevCell != null) {
          float flatDist = prevPosWithHeight.DistanceFlat(posWithHeight);
          if (flatDist > 0.01f) {
            float realGrade = Mathf.Abs(posWithHeight.y - prevPosWithHeight.y) / flatDist;
            if (realGrade > maxGrade) {
              Main.LogDebug($"[PFM.HasPathImpassableOrDeepWaterTiles] Path step grade '{realGrade}' exceeds MaxGrade '{maxGrade}' (cliff/drop-off)");
              return true;
            }

            if (HasImpassableInterveningCells(combatState, prevPosWithHeight, posWithHeight, maxSteepness)) {
              Main.LogDebug("[PFM.HasPathImpassableOrDeepWaterTiles] Intervening cells between waypoints contain impassable, deep water, or overly steep terrain");
              return true;
            }

            if (pathGrid != null) {
              if (!isTraversableStructure) {
                // GetTerrainModifiedCost already calls FindBlockerReciprocal and returns 99999.9f for blocked/impassable edges
                float stepCost = pathGrid.GetTerrainModifiedCost(prevPosWithHeight, posWithHeight);
                if (stepCost >= UNWALKABLE_STEP_COST_THRESHOLD) {
                  Main.LogDebug($"[PFM.HasPathImpassableOrDeepWaterTiles] Path step terrain cost '{stepCost}' is unwalkable");
                  return true;
                }
              } else if (pathGrid.FindBlockerReciprocal(prevPosWithHeight, posWithHeight)) {
                Main.LogDebug("[PFM.HasPathImpassableOrDeepWaterTiles] Path step on structure has a reciprocal terrain blocker");
                return true;
              }
            }
          }
        }

        prevCell = cellData;
        prevPosWithHeight = posWithHeight;
      }

      return false;
    }

    internal bool HasImpassableInterveningCells(CombatGameState combatState, Vector3 fromPos, Vector3 toPos, float maxSteepness) {
      MapMetaData mapMetaData = combatState.MapMetaData;
      Point fromIdx = mapMetaData.GetIndex(fromPos);
      Point toIdx = mapMetaData.GetIndex(toPos);
      if (!mapMetaData.IsWithinBounds(fromIdx) || !mapMetaData.IsWithinBounds(toIdx)) return true;

      List<Point> lineCells = BresenhamLineUtil.BresenhamLine(fromIdx, toIdx);
      for (int j = 1; j < lineCells.Count - 1; j++) {
        Point cellIdx = lineCells[j];
        if (!mapMetaData.IsWithinBounds(cellIdx)) return true;
        MapTerrainDataCell stepCell = mapMetaData.GetCellAt(cellIdx);
        if (stepCell == null) return true;
        if (IsCellImpassableOrDeepWater(combatState, stepCell, allowTraversableStructureOverWater: true)) return true;
        if (!IsTraversableStructureCell(combatState, stepCell) && stepCell.cachedSteepness > maxSteepness) return true;
      }
      return false;
    }

    internal bool IsTraversableStructureCell(CombatGameState combatState, MapTerrainDataCell cellData) {
      bool hasBuilding = cellData.MapEncounterLayerDataCell != null && cellData.MapEncounterLayerDataCell.HasBuilding;
      if (!hasBuilding) return false;

      BuildingRaycastHit topmostBuilding = cellData.MapEncounterLayerDataCell.GetTopmostBuilding();
      if (topmostBuilding == null) return false;

      ObstructionGameLogic obstruction = topmostBuilding.obstructionGameLogic;
      if (obstruction == null && combatState?.ItemRegistry != null && !string.IsNullOrEmpty(topmostBuilding.buildingGuid)) {
        obstruction = combatState.ItemRegistry.GetItemByGUID<ObstructionGameLogic>(topmostBuilding.buildingGuid);
      }
      if (obstruction == null) return false;

      return IsTraversableStructureOverWater(obstruction, obstruction.TerrainMask);
    }

    public static bool IsValidGroundCollider(Collider hitCollider, out bool isTerrainHit) {
      isTerrainHit = false;
      if (hitCollider == null) return false;

      EnsureLayersInitialised();

      int layer = hitCollider.gameObject.layer;
      if (noCollisionLayer >= 0 && layer == noCollisionLayer) return false;

      if (hitCollider.GetComponentInParent<PilotableActorRepresentation>() != null) return false;

      DestructibleObject destructible = hitCollider.GetComponentInParent<DestructibleObject>();
      if (destructible != null && destructible.isFlimsy) return false;

      if (hitCollider.GetComponentInParent<DestructibleUrbanFlimsy>() != null) return false;
      if (IsUnderFlimsyGroup(hitCollider.transform)) return false;

      isTerrainHit = hitCollider.GetComponentInParent<Terrain>() != null || (terrainLayer >= 0 && layer == terrainLayer);
      if (isTerrainHit) return true;

      if (hitCollider.GetComponentInParent<ObstructionGameLogic>() != null) return true;

      return obstructionLayer >= 0 && layer == obstructionLayer;
    }

    private static bool IsUnderFlimsyGroup(Transform transform) {
      Transform current = transform;
      while (current != null) {
        if (string.Equals(current.name, "_flimsy", StringComparison.Ordinal)) return true;
        current = current.parent;
      }
      return false;
    }

    private struct SupportingGroundHit {
      public bool HasHit;
      public float Height;
      public bool IsTerrainHit;
      public Collider Collider;
      public ObstructionGameLogic Obstruction;
      public bool HasCloseUnderlyingRealBuilding;
    }

    private static bool IsSafeRealBuilding(ObstructionGameLogic obs) {
      return obs != null && !string.IsNullOrEmpty(obs.buildingDefId) && obs.IsRealBuilding;
    }

    private static bool IsKnownWalkableDeckDef(string buildingDefId) {
      if (string.IsNullOrEmpty(buildingDefId)) return false;
      return buildingDefId == ObstructionGameLogic.buildingdef_Road
        || buildingDefId == ObstructionGameLogic.buildingDef_SolidGroundPlate
        || buildingDefId == ObstructionGameLogic.buildingDef_SolidFoundation
        || buildingDefId == ObstructionGameLogic.buildingdef_SolidIce;
    }

    private static bool IsSolidDesignMaskDef(string buildingDefId) {
      return !string.IsNullOrEmpty(buildingDefId)
        && buildingDefId.StartsWith(ObstructionGameLogic.buildingDef_SolidDesignMask, StringComparison.OrdinalIgnoreCase);
    }

    private static ObstructionGameLogic ResolveBuildingHitObstruction(CombatGameState combatState, BuildingRaycastHit hit) {
      if (hit == null) return null;
      if (hit.obstructionGameLogic != null) return hit.obstructionGameLogic;
      if (combatState?.ItemRegistry != null && !string.IsNullOrEmpty(hit.buildingGuid)) {
        return combatState.ItemRegistry.GetItemByGUID<ObstructionGameLogic>(hit.buildingGuid);
      }
      return null;
    }

    private static int GetSupportClassificationPriority(bool isTerrainHit, ObstructionGameLogic obs) {
      if (obs != null) {
        if (obs.isBridge) return 3;
        if (IsSafeRealBuilding(obs)) return 4;
        if (IsKnownWalkableDeckDef(obs.buildingDefId)) return 2;
        if (IsSolidDesignMaskDef(obs.buildingDefId)) return 0;
        return 1;
      }
      return isTerrainHit ? 2 : 1;
    }

    private bool IsUnsupportedBuildingSurface(
      CombatGameState combatState,
      MapTerrainDataCell cellData,
      SupportingGroundHit supportHit,
      out bool isPositivelyWalkableSurface
    ) {
      isPositivelyWalkableSurface = false;
      ObstructionGameLogic colliderObs = supportHit.Obstruction;

      // Explicit ObstructionGameLogic ownership takes precedence over layer-only terrain classification
      if (colliderObs == null && supportHit.IsTerrainHit) {
        isPositivelyWalkableSurface = true;
        return false;
      }

      bool needsStackResolution = true;
      if (colliderObs != null) {
        if (colliderObs.isBridge) {
          isPositivelyWalkableSurface = true;
          return false;
        }
        if (IsSafeRealBuilding(colliderObs)) {
          return true;
        }
        if (IsKnownWalkableDeckDef(colliderObs.buildingDefId)) {
          isPositivelyWalkableSurface = true;
          needsStackResolution = false;
        } else {
          // SolidDesignMask overlay or unresolved SolidObstruction: reject if a real building collider sits immediately underneath at this exact X/Z
          if (supportHit.HasCloseUnderlyingRealBuilding) {
            return true;
          }
          needsStackResolution = true;
        }
      } else if (supportHit.HasCloseUnderlyingRealBuilding) {
        return true;
      }

      MapEncounterLayerDataCell encounterCell = cellData.MapEncounterLayerDataCell;
      if (needsStackResolution && encounterCell != null && encounterCell.HasBuilding && encounterCell.buildingList != null) {
        // Walk topmost-first over enabled building hits matching the selected support elevation
        // (skipping SolidDesignMask overlays so a decal painted on a roof resolves the real building underneath)
        List<BuildingRaycastHit> list = encounterCell.buildingList;
        for (int i = list.Count - 1; i >= 0; i--) {
          BuildingRaycastHit hit = list[i];
          if (hit == null || !hit.enabled) continue;

          float delta = hit.buildingHeight - supportHit.Height;
          if (delta < -2.0f || delta > 3.5f) continue;

          ObstructionGameLogic obs = ResolveBuildingHitObstruction(combatState, hit);
          if (obs == null) continue;
          if (IsSolidDesignMaskDef(obs.buildingDefId)) continue;

          if (obs.isBridge) {
            isPositivelyWalkableSurface = true;
            return false;
          }
          if (IsSafeRealBuilding(obs)) {
            return true;
          }
          if (IsKnownWalkableDeckDef(obs.buildingDefId)) {
            isPositivelyWalkableSurface = true;
            return false;
          }
        }
      }

      return false;
    }

    private bool HasTerrainHeightMismatch(CombatGameState combatState, MapTerrainDataCell cellData, Vector3 position) {
      float mapMetaHeight = combatState.MapMetaData.GetLerpedHeightAt(position);
      bool hasBuilding = cellData.MapEncounterLayerDataCell != null && cellData.MapEncounterLayerDataCell.HasBuilding;
      float maxMismatch = MAX_TERRAIN_HEIGHT_MISMATCH + (hasBuilding
        ? BUILDING_SAMPLE_OFFSET_DIAG * Mathf.Tan(Mathf.Clamp(cellData.cachedSteepness, 0f, MAX_SLOPE_FOR_PATHFINDING) * Mathf.Deg2Rad)
        : 0f);

      SupportingGroundHit supportHit = GetSupportingGroundHit(position, mapMetaHeight);
      if (!supportHit.HasHit) {
        Main.LogDebug($"[PFM.HasTerrainHeightMismatch] No supporting ground collider found for MapMetaData height '{mapMetaHeight}' at '{position}'. Rejecting spawn.");
        return true;
      }

      float heightDelta = Mathf.Abs(supportHit.Height - mapMetaHeight);
      if (heightDelta > maxMismatch) {
        Main.LogDebug($"[PFM.HasTerrainHeightMismatch] Live ground height '{supportHit.Height}' differs from MapMetaData height '{mapMetaHeight}' by '{heightDelta}' (> {maxMismatch}) at '{position}'. Rejecting spawn.");
        return true;
      }

      if (IsUnsupportedBuildingSurface(combatState, cellData, supportHit, out bool isPositivelyWalkableSurface)) {
        Main.LogDebug($"[PFM.HasTerrainHeightMismatch] Supporting surface at '{position}' (y={supportHit.Height}) is an intact real building rooftop. Rejecting spawn.");
        return true;
      }

      // Keep the +50m elevation cap as a safety net for unlabelled/ambiguous colliders (e.g. SolidObstruction),
      // while allowing positively identified walkable decks (terrain, bridges, urban streets/ground plates/foundations)
      if (!isPositivelyWalkableSurface && cellData.cachedHeight > (cellData.terrainHeight + 50f)) {
        Main.LogDebug($"[PFM.HasTerrainHeightMismatch] Unresolved elevated surface '{cellData.cachedHeight}' exceeds terrain '{cellData.terrainHeight}' by > 50m at '{position}'. Rejecting spawn.");
        return true;
      }

      if (HasOverheadObstructionOverlap(position, supportHit.Height)) {
        Main.LogDebug($"[PFM.HasTerrainHeightMismatch] Solid obstruction overlaps unit clearance above '{supportHit.Height}' at '{position}'. Rejecting spawn.");
        return true;
      }

      return false;
    }

    private SupportingGroundHit GetSupportingGroundHit(Vector3 position, float referenceHeight) {
      float rayOriginY = referenceHeight + SnapToTerrain.terrainDistance;
      Vector3 rayOrigin = new Vector3(position.x, rayOriginY, position.z);
      float rayDistance = SnapToTerrain.terrainDistance * 2f;

      int hitCount;
      while (true) {
        hitCount = Physics.RaycastNonAlloc(rayOrigin, Vector3.down, groundRaycastHits, rayDistance, GroundRaycastMask, QueryTriggerInteraction.Ignore);
        if (hitCount < groundRaycastHits.Length || groundRaycastHits.Length >= MAX_PHYSICS_BUFFER_SIZE) {
          break;
        }
        groundRaycastHits = new RaycastHit[Math.Min(groundRaycastHits.Length * 2, MAX_PHYSICS_BUFFER_SIZE)];
      }

      RaycastHit[] hits = groundRaycastHits;
      if (hitCount >= groundRaycastHits.Length) {
        hits = Physics.RaycastAll(rayOrigin, Vector3.down, rayDistance, GroundRaycastMask, QueryTriggerInteraction.Ignore);
        hitCount = hits.Length;
      }

      // Order-independent selection: track absolute highest qualifying surface, highest real building, and highest verified deck separately
      SupportingGroundHit highestOverall = default;
      int highestOverallPriority = -1;
      SupportingGroundHit highestRealBuilding = default;
      float highestVerifiedDeckY = float.MinValue;

      for (int i = 0; i < hitCount; i++) {
        Collider hitCollider = hits[i].collider;
        if (!IsValidGroundCollider(hitCollider, out bool isTerrainHit)) continue;

        ObstructionGameLogic obs = hitCollider.GetComponentInParent<ObstructionGameLogic>();
        bool genuineTerrain = isTerrainHit && obs == null;
        if (!genuineTerrain
            && hits[i].point.y > referenceHeight + MAX_OVERHEAD_CLEARANCE
            && HasOpenClearanceBelow(hitCollider, position, referenceHeight, hits[i].point.y)) {
          continue;
        }

        float hitY = hits[i].point.y;
        int priority = GetSupportClassificationPriority(genuineTerrain, obs);

        if (!highestOverall.HasHit
            || hitY > highestOverall.Height + 0.001f
            || (Mathf.Abs(hitY - highestOverall.Height) <= 0.001f && priority > highestOverallPriority)) {
          highestOverall.HasHit = true;
          highestOverall.Height = hitY;
          highestOverall.IsTerrainHit = genuineTerrain;
          highestOverall.Collider = hitCollider;
          highestOverall.Obstruction = obs;
          highestOverallPriority = priority;
        }

        if (obs != null && !obs.isBridge && IsSafeRealBuilding(obs)) {
          if (!highestRealBuilding.HasHit || hitY > highestRealBuilding.Height) {
            highestRealBuilding.HasHit = true;
            highestRealBuilding.Height = hitY;
            highestRealBuilding.IsTerrainHit = false;
            highestRealBuilding.Collider = hitCollider;
            highestRealBuilding.Obstruction = obs;
          }
        } else if (genuineTerrain || (obs != null && (obs.isBridge || IsKnownWalkableDeckDef(obs.buildingDefId)))) {
          if (hitY > highestVerifiedDeckY) {
            highestVerifiedDeckY = hitY;
          }
        }
      }

      if (!highestOverall.HasHit) return default;

      // Deterministic 5 cm tie-break against the absolute highest elevation (never order-dependent)
      if (highestRealBuilding.HasHit && highestRealBuilding.Height >= highestOverall.Height - 0.05f) {
        return highestRealBuilding;
      }

      // Record if a real building sits immediately below an overlay/ambiguous cap with no verified walkable deck between them
      if (highestRealBuilding.HasHit
          && highestRealBuilding.Height >= highestOverall.Height - 1.5f
          && highestRealBuilding.Height > highestVerifiedDeckY + 0.05f) {
        highestOverall.HasCloseUnderlyingRealBuilding = true;
      }

      return highestOverall;
    }

    private bool HasOpenClearanceBelow(Collider roofCollider, Vector3 position, float referenceHeight, float roofY) {
      float startY = referenceHeight + 0.5f;
      float distance = roofY - startY;
      if (distance <= MAX_OVERHEAD_CLEARANCE) return false;

      Ray upRay = new Ray(new Vector3(position.x, startY, position.z), Vector3.up);
      if (roofCollider.Raycast(upRay, out RaycastHit undersideHit, distance)) {
        return undersideHit.point.y >= referenceHeight + MAX_OVERHEAD_CLEARANCE;
      }

      return false;
    }

    private bool HasOverheadObstructionOverlap(Vector3 position, float groundHeight) {
      const float capsuleRadius = 1.5f;
      Vector3 bottom = new Vector3(position.x, groundHeight + 3.0f, position.z);
      Vector3 top = new Vector3(position.x, groundHeight + MAX_OVERHEAD_CLEARANCE - capsuleRadius, position.z);

      int overlapCount;
      while (true) {
        overlapCount = Physics.OverlapCapsuleNonAlloc(bottom, top, capsuleRadius, overheadOverlapBuffer, GroundRaycastMask, QueryTriggerInteraction.Ignore);
        if (overlapCount < overheadOverlapBuffer.Length || overheadOverlapBuffer.Length >= MAX_PHYSICS_BUFFER_SIZE) {
          break;
        }
        overheadOverlapBuffer = new Collider[Math.Min(overheadOverlapBuffer.Length * 2, MAX_PHYSICS_BUFFER_SIZE)];
      }

      Collider[] overlaps = overheadOverlapBuffer;
      if (overlapCount >= overheadOverlapBuffer.Length) {
        overlaps = Physics.OverlapCapsule(bottom, top, capsuleRadius, GroundRaycastMask, QueryTriggerInteraction.Ignore);
        overlapCount = overlaps.Length;
      }

      for (int i = 0; i < overlapCount; i++) {
        if (!IsValidGroundCollider(overlaps[i], out bool isTerrainHit)) continue;
        if (isTerrainHit) continue;
        return true;
      }

      return false;
    }

    // Binary-compatible forwarding overload for external mods compiled against the 2-arg signature
    public bool IsCellValidDrySpawn(CombatGameState combatState, Vector3 position) {
      return IsCellValidDrySpawn(combatState, position, UnitType.Mech);
    }

    public bool IsCellValidDrySpawn(CombatGameState combatState, Vector3 position, UnitType unitType) {
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, position, unitType);
      if (navMap != null) {
        return navMap.IsHexValidDrySpawn(position);
      }
      float maxSlope = (unitType == UnitType.Vehicle) ? 30f : MAX_SLOPE_FOR_PATHFINDING;
      return EvaluateDrySpawnLive(combatState, position, maxSlope);
    }

    internal bool EvaluateDrySpawnLive(CombatGameState combatState, Vector3 position, float? maxSlopeOverride = null) {
      if (combatState?.MapMetaData == null) return false;
      MapTerrainDataCell cellData = combatState.MapMetaData.GetCellAt(position);
      if (cellData == null) return false;
      float maxSlope = maxSlopeOverride ?? MAX_SLOPE_FOR_PATHFINDING;
      if (cellData.cachedSteepness > maxSlope) return false;
      if (IsCellImpassableOrDeepWater(combatState, cellData, allowTraversableStructureOverWater: false)) return false;
      if (HasTerrainHeightMismatch(combatState, cellData, position)) return false;
      return true;
    }

    public bool HasValidPathNodeAndNeighbours(CombatGameState combatState, Vector3 position, UnitType type) {
      if (type == UnitType.Mech) {
        EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
        SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, position);
        if (navMap != null) {
          if (!navMap.IsHexValidDrySpawn(position)) return false;
          bool ok = VerifyLocalPathingForShortlistedCandidate(navMap, position, type);
          Reset();
          return ok;
        }
      }

      if (!IsCellValidDrySpawn(combatState, position)) return false;

      AbstractActor pathfindingActor = GetPathFindingActor(type);
      if (pathfindingActor == null) return false;

      try {
        SetupPathfindingActor(position, pathfindingActor);
        PathNodeGrid pathfinderPathGrid = pathfindingActor.Pathing.CurrentGrid;
        PathNode positionPathNode = pathfinderPathGrid.GetValidPathNodeAt(position, pathfindingActor.Pathing.MaxCost);
        if (positionPathNode == null) {
          Reset();
          return false;
        }
        bool hasNeighbours = HasValidNeighboursOnPreparedGrid(pathfindingActor, positionPathNode);
        Reset();
        return hasNeighbours;
      } catch (Exception e) {
        Main.LogDebug($"[PFM.HasValidPathNodeAndNeighbours] Caught error at '{position}': {e.Message}");
        Reset();
        return false;
      }
    }

    private bool HasValidLocalWalkingRouteOnPreparedGrid(CombatGameState combatState, AbstractActor pathfindingActor, Vector3 toPos) {
      PathNodeGrid pathGrid = pathfindingActor.Pathing.CurrentGrid;
      // Continue expanding only the walking grid rather than sprinting/backwards grids
      pathGrid.UpdateBuild(10000);
      float maxStepCost = Mathf.Min(pathfindingActor.MaxWalkDistance, MIN_MECH_WALK_DISTANCE);
      PathNode targetNode = pathGrid.GetValidPathNodeAt(toPos, maxStepCost);
      if (targetNode == null) return false;

      List<Vector3> walkedRoute = new List<Vector3>();
      for (PathNode node = targetNode; node != null; node = node.Parent) {
        walkedRoute.Add(node.Position);
        if (walkedRoute.Count > 64) break;
      }
      walkedRoute.Reverse();
      if (walkedRoute.Count == 0) return false;

      return !HasPathImpassableOrDeepWaterTiles(combatState, pathGrid, walkedRoute, toPos);
    }

    public bool IsAdjacentReachableSpawn(CombatGameState combatState, GameObject spawnGo, Vector3 position, Vector3 targetPosition, UnitType type) {
      if (combatState == null) return false;
      EncounterLayerData encounterLayerData = MissionControl.Instance.EncounterLayerData;
      if (encounterLayerData != null && !encounterLayerData.IsInEncounterBounds(position)) return false;
      if (position.IsTooCloseToAnotherSpawn(spawnGo)) return false;

      if (type == UnitType.Mech) {
        SpawnNavigationMap navMap = GetOrCreateSpawnNavigationMap(combatState, encounterLayerData, position);
        if (navMap != null) {
          if (!navMap.IsHexValidDrySpawn(position)) {
            Reset();
            return false;
          }
          // Adjacent check requires exact-goal reachability (not a 25m zone around an impassable target)
          if (!navMap.CanReachTarget(position, targetPosition, allowTargetZoneFallback: false, requireNonTrivialPath: false, out _)) {
            Reset();
            return false;
          }

          AbstractActor localActor = GetPathFindingActor(type);
          if (localActor == null) {
            Reset();
            return false;
          }

          try {
            float adjacentBudget = Mathf.Min(localActor.MaxWalkDistance, MIN_MECH_WALK_DISTANCE);
            SetupPathfindingActor(position, localActor, adjacentBudget);
            PathNodeGrid localGrid = localActor.Pathing.CurrentGrid;
            PathNode startNode = localGrid.GetValidPathNodeAt(position, adjacentBudget);
            if (startNode == null || !HasValidNeighboursOnPreparedGrid(localActor, startNode)) {
              Reset();
              return false;
            }

            // Local walking route verifies exact-goal local walkability; component match already guarantees
            // a valid long-range walking route if a longer detour is needed around an obstacle
            bool localRouteValid = HasValidLocalWalkingRouteOnPreparedGrid(combatState, localActor, targetPosition);
            if (!localRouteValid) {
              localRouteValid = navMap.CanReachTarget(position, targetPosition, allowTargetZoneFallback: false, requireNonTrivialPath: true, out _);
            }
            Reset();
            return localRouteValid;
          } catch (Exception e) {
            Main.LogDebug($"[PFM.IsAdjacentReachableSpawn] Caught error during local verify at '{position}': {e.Message}");
            Reset();
            return false;
          }
        }
      }

      if (!IsCellValidDrySpawn(combatState, position)) return false;

      AbstractActor pathfindingActor = GetPathFindingActor(type);
      if (pathfindingActor == null) return false;

      try {
        SetupPathfindingActor(position, pathfindingActor);
        PathNodeGrid pathGrid = pathfindingActor.Pathing.CurrentGrid;
        PathNode positionPathNode = pathGrid.GetValidPathNodeAt(position, pathfindingActor.Pathing.MaxCost);
        if (positionPathNode == null || !HasValidNeighboursOnPreparedGrid(pathfindingActor, positionPathNode)) {
          Reset();
          return false;
        }

        bool localRouteValid = HasValidLocalWalkingRouteOnPreparedGrid(combatState, pathfindingActor, targetPosition);
        if (!localRouteValid) {
          // If the local grid rejected targetPosition (e.g. occupied by a live actor or longer detour), try exact-goal long-range FindPath
          DynamicLongRangePathfinder.PointWithCost startPwc = new DynamicLongRangePathfinder.PointWithCost(
            combatState.HexGrid.GetClosestHexPoint3OnGrid(positionPathNode.Position),
            0,
            (targetPosition - positionPathNode.Position).magnitude
          );
          HBS.Math.HexPoint3 goalHex = combatState.HexGrid.GetClosestHexPoint3OnGrid(targetPosition);
          List<DynamicLongRangePathfinder.PointWithCost> rawPath = DynamicLongRangePathfinder.FindPath(
            new List<DynamicLongRangePathfinder.PointWithCost>() { startPwc },
            goalHex,
            pathfindingActor,
            MoveType.Walking,
            0f,
            actorAware: false
          );
          if (rawPath != null && rawPath.Count > 1 && rawPath[rawPath.Count - 1].point.Equals(goalHex)) {
            List<Vector3> fallbackPath = rawPath.ConvertAll(p => combatState.HexGrid.HexPoint3ToCartesianWorld(p.point));
            localRouteValid = !HasPathImpassableOrDeepWaterTiles(combatState, pathfindingActor.Pathing.CurrentGrid, fallbackPath, targetPosition);
          }
        }
        Reset();
        return localRouteValid;
      } catch (Exception e) {
        Main.LogDebug($"[PFM.IsAdjacentReachableSpawn] Caught error at '{position}': {e.Message}");
        Reset();
        return false;
      }
    }

    internal bool IsCellImpassableOrDeepWater(CombatGameState combatState, MapTerrainDataCell cellData, bool allowTraversableStructureOverWater) {
      TerrainMaskFlags terrainMask = cellData.terrainMask;
      bool hasBuilding = cellData.MapEncounterLayerDataCell != null && cellData.MapEncounterLayerDataCell.HasBuilding;
      BuildingRaycastHit topmostBuilding = hasBuilding ? cellData.MapEncounterLayerDataCell.GetTopmostBuilding() : null;

      ObstructionGameLogic obstruction = null;
      TerrainMaskFlags buildingMask = TerrainMaskFlags.None;
      if (topmostBuilding != null) {
        obstruction = topmostBuilding.obstructionGameLogic;
        if (obstruction == null && combatState?.ItemRegistry != null && !string.IsNullOrEmpty(topmostBuilding.buildingGuid)) {
          obstruction = combatState.ItemRegistry.GetItemByGUID<ObstructionGameLogic>(topmostBuilding.buildingGuid);
        }
        buildingMask = (obstruction != null) ? obstruction.TerrainMask : topmostBuilding.BuildingTerrainMask;
      }

      bool hasTraversableStructureOverWater = allowTraversableStructureOverWater
        && obstruction != null
        && IsTraversableStructureOverWater(obstruction, buildingMask);

      bool isImpassableOrDeepWater = SplatMapInfo.IsImpassable(terrainMask)
        || SplatMapInfo.IsImpassable(buildingMask)
        || SplatMapInfo.IsMapBoundary(terrainMask)
        || (SplatMapInfo.IsDeepWater(terrainMask) && !hasTraversableStructureOverWater)
        || SplatMapInfo.IsDeepWater(buildingMask);

      if (isImpassableOrDeepWater) {
        Main.LogDebug("[PFM.IsCellImpassableOrDeepWater] Tile is impassable, map boundary, or deep water");
        return true;
      }
      return false;
    }

    private bool IsTraversableStructureOverWater(ObstructionGameLogic obstruction, TerrainMaskFlags buildingMask) {
      if (SplatMapInfo.IsImpassable(buildingMask) || SplatMapInfo.IsDeepWater(buildingMask)) return false;
      if (obstruction.isBridge) return true;
      if (obstruction.buildingDefId == ObstructionGameLogic.buildingDef_SolidObstruction) return false;
      return !obstruction.IsRealBuilding;
    }

    private bool HasValidNeighboursOnPreparedGrid(AbstractActor pathfindingActor, PathNode positionNode) {
      int count = 0;
      PathNodeGrid currentGrid = pathfindingActor.Pathing.CurrentGrid;
      currentGrid.UpdateBuild(1);
      List<PathNode> neighbours = PathNodeGridOpenField?.GetValue(currentGrid) as List<PathNode>;
      if (neighbours == null) return false;

      float maxNeighbourStepCost = Mathf.Min(pathfindingActor.MaxWalkDistance, MIN_MECH_WALK_DISTANCE);
      for (int i = 0; i < neighbours.Count; i++) {
        PathNode neighbourNode = neighbours[i];
        float cost = currentGrid.GetTerrainModifiedCost(positionNode, neighbourNode, maxNeighbourStepCost);
        Main.LogDebug($"[PFM.HasValidNeighbours] Cost of neighbour is {cost} with max pathfinder cost being {maxNeighbourStepCost}");
        if (cost < maxNeighbourStepCost) count++;
        if (count >= 2) return true;
      }
      return false;
    }

    private bool HasValidLocalPathfindingOnPreparedGrid(AbstractActor pathfindingActor, Vector3 validityPosition) {
      // Expand only the walking grid (UpdateFreePath queries CurrentGrid which is WalkingGrid)
      pathfindingActor.Pathing.CurrentGrid.UpdateBuild(10000);
      pathfindingActor.Pathing.UpdateFreePath(validityPosition, validityPosition, false, false);
      return pathfindingActor.Pathing.HasPath;
    }

    public bool HasValidNeighbours(PathNode positionNode, Vector3 validityPosition, UnitType type) {
      AbstractActor pathfindingActor = GetPathFindingActor(type);
      if (pathfindingActor == null || positionNode == null) return false;

      SetupPathfindingActor(positionNode.Position, pathfindingActor);
      PathNode startNode = pathfindingActor.Pathing.CurrentGrid.StartNode ?? positionNode;
      if (startNode != positionNode) {
        PathNodeGridOpenField?.SetValue(pathfindingActor.Pathing.CurrentGrid, new List<PathNode>() { positionNode });
        startNode = positionNode;
      }
      return HasValidNeighboursOnPreparedGrid(pathfindingActor, startNode);
    }

    public bool HasValidLocalPathfinding(PathNode positionNode, Vector3 validityPosition, UnitType type) {
      AbstractActor pathfindingActor = GetPathFindingActor(type);
      if (pathfindingActor == null || positionNode == null) return false;

      SetupPathfindingActor(positionNode.Position, pathfindingActor);
      if (pathfindingActor.Pathing.CurrentGrid.StartNode != positionNode) {
        PathNodeGridOpenField?.SetValue(pathfindingActor.Pathing.CurrentGrid, new List<PathNode>() { positionNode });
      }
      return HasValidLocalPathfindingOnPreparedGrid(pathfindingActor, validityPosition);
    }

    public void WasABadPathfindTest(Vector3 pathfindTarget) {
      string key = pathfindTarget.ToString();
      if (!estimatesOfBadPathfings.ContainsKey(key)) {
        estimatesOfBadPathfings.Add(key, 0);
      }

      estimatesOfBadPathfings[key] = estimatesOfBadPathfings[key] + 0.3f;
    }

    public bool IsProbablyABadPathfindTest(Vector3 pathfindTarget) {
      string key = pathfindTarget.ToString();
      if (!estimatesOfBadPathfings.TryGetValue(key, out float estimate)) {
        return false;
      }

      return estimate >= 1f;
    }

    public void Reset() {
      estimatesOfBadPathfings.Clear();
      if (isSpawnSessionActive) {
        // Keep the single dummy actor alive across the SCENE_MANIPULATION session
        return;
      }

      DestroyPathfinderReps();
    }

    public void FullReset() {
      isSpawnSessionActive = false;
      spawnNavMap = null;
      vehicleSpawnNavMap = null;
      vehicleTargetCache?.Clear();
      sessionPlacedLanceAnchors?.Clear();
      sessionExcludedLances?.Clear();
      cachedUnitSpawns = null;
      cachedUnitSpawnsLayer = null;
      estimatesOfBadPathfings.Clear();
      Array.Clear(overheadOverlapBuffer, 0, overheadOverlapBuffer.Length);
      Array.Clear(groundRaycastHits, 0, groundRaycastHits.Length);
      try {
        DestroyPathfinderReps();
      } catch (Exception e) {
        Main.LogDebugWarning($"[PFM.FullReset] Ignored error while cleaning up previous pathfinder rep: {e.Message}");
      } finally {
        pathFinderMech = null;
        pathFinderMechInitialised = false;
        // pathFinderVehicle = null;
      }
    }

    private void CleanupStandaloneReps() {
      if (!isSpawnSessionActive) {
        DestroyPathfinderReps();
      }
    }

    private void DestroyPathfinderReps() {
      UnsubscribePathfinders();
      RemovePathingFromManager(pathFinderMech);

      if (pathFinderMech != null && pathFinderMech.GameRep != null) {
        GameObject pathFinderGo = pathFinderMech.GameRep.gameObject;
        GameObject blipUnknownGo = pathFinderMech.GameRep.BlipObjectUnknown != null ? pathFinderMech.GameRep.BlipObjectUnknown.gameObject : null;
        GameObject blipIdentified = pathFinderMech.GameRep.BlipObjectIdentified != null ? pathFinderMech.GameRep.BlipObjectIdentified.gameObject : null;
        if (pathFinderGo) GameObject.Destroy(pathFinderGo);
        if (blipUnknownGo) GameObject.Destroy(blipUnknownGo);
        if (blipIdentified) GameObject.Destroy(blipIdentified);
      }
    }

    private void UnsubscribePathfinders() {
      // Combat.MessageCenter dereferences Combat.BattleTechGame, which vanilla nulls on combat teardown
      if (pathFinderMech != null && pathFinderMech.Combat != null && pathFinderMech.Combat.BattleTechGame != null) {
        AbstractActorSubscribeMessagesMethod?.Invoke(pathFinderMech, new object[] { false });
      }
      /// if (pathFinderVehicle != null && pathFinderVehicle.Combat != null && pathFinderVehicle.Combat.BattleTechGame != null) AbstractActorSubscribeMessagesMethod?.Invoke(pathFinderVehicle, new object[] { false });
    }
  }
}