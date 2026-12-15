using System;
using System.Collections.Generic;

using UnityEngine;

using BattleTech;

using HBS.Util;

using MissionControl.Data;
using MissionControl.SaveSupport;

namespace MissionControl.EncounterNodes.CombatStates {
  public class CarryOverLanceStateGameLogic : EncounterObjectGameLogic {
    // Scoped actor GUIDs currently inside UnitSpawnPointGameLogic.initializeActor for the local player team.
    // Needed because vanilla calls actor.Init() -> InitStats() and actor.InitGameRep() BEFORE team.AddUnit(actor).
    private static readonly HashSet<string> spawningLocalPlayerActorGuids = new HashSet<string>(StringComparer.Ordinal);

    // Scoped actor GUIDs currently inside Mech.InitGameRep() for a carried-over mech so CollapseLocation
    // forces loading=true (CollapseSwap) only during initial representation setup, never during live combat.
    private static readonly HashSet<string> initGameRepCarryOverGuids = new HashSet<string>(StringComparer.Ordinal);

    [SerializeField]
    public bool KeepArmour { get; set; } = true;

    [SerializeField]
    public bool KeepStructureAndLimbs { get; set; } = true;

    [SerializeField]
    public bool KeepComponentDamage { get; set; } = true;

    [SerializeField]
    public bool KeepAmmo { get; set; } = true;

    [SerializeField]
    public bool KeepHeat { get; set; } = false;

    [SerializeField]
    public bool KeepPilotInjuries { get; set; } = true;

    [SerializeField]
    public bool OnlyIfSameDay { get; set; } = true;

    private bool snapshotLoaded = false;
    private LastLanceSnapshot cachedSnapshot = null;
    private readonly HashSet<int> matchedSnapshotIndices = new HashSet<int>();
    private readonly HashSet<string> carriedOverMechGuids = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> modifiedComponentKeys = new HashSet<string>(StringComparer.Ordinal);

    public override TaggedObjectType Type {
      get {
        return (TaggedObjectType)MCTaggedObjectType.CarryOverLanceState;
      }
    }

    public static void ResetTransientTracking() {
      spawningLocalPlayerActorGuids.Clear();
      initGameRepCarryOverGuids.Clear();
    }

    public static void BeginLocalPlayerActorInit(string actorGuid) {
      if (!string.IsNullOrEmpty(actorGuid)) {
        spawningLocalPlayerActorGuids.Add(actorGuid);
      }
    }

    public static void EndLocalPlayerActorInit(string actorGuid) {
      if (!string.IsNullOrEmpty(actorGuid)) {
        spawningLocalPlayerActorGuids.Remove(actorGuid);
      }
    }

    public static void BeginCarryOverInitGameRep(string actorGuid) {
      if (!string.IsNullOrEmpty(actorGuid)) {
        initGameRepCarryOverGuids.Add(actorGuid);
      }
    }

    public static void EndCarryOverInitGameRep(string actorGuid) {
      if (!string.IsNullOrEmpty(actorGuid)) {
        initGameRepCarryOverGuids.Remove(actorGuid);
      }
    }

    public static bool IsInInitGameRepForMech(Mech mech) {
      return mech != null && !string.IsNullOrEmpty(mech.GUID) && initGameRepCarryOverGuids.Contains(mech.GUID);
    }

    public override void OnEnterActive() {
      base.OnEnterActive();
      Main.LogDebug("[CarryOverLanceStateGameLogic.OnEnterActive] Activating");
      MissionControl.Instance.ActiveCarryOverLanceState = this;
    }

    public bool IsMechCarriedOver(Mech mech) {
      return mech != null && !string.IsNullOrEmpty(mech.GUID) && carriedOverMechGuids.Contains(mech.GUID);
    }

    public bool WasComponentModifiedByCarryOver(MechComponent comp) {
      if (comp?.parent == null || string.IsNullOrEmpty(comp.parent.GUID)) return false;
      return modifiedComponentKeys.Contains(GetComponentKey(comp));
    }

    private static string GetComponentKey(MechComponent comp) {
      return $"{comp.parent.GUID}:{comp.uid}:{comp.defId}:{comp.Location}";
    }

    public LastLanceSnapshot TryGetSnapshot(CombatGameState combat) {
      if (combat == null || combat.IsLoadingFromSave) return null;

      if (!snapshotLoaded) {
        snapshotLoaded = true;
        SimGameState simGame = UnityGameInstance.BattleTechGame?.Simulation;
        if (simGame == null) {
          Main.LogDebug("[CarryOverLanceStateGameLogic] No active SimGameState; skipping lance state carryover.");
          return null;
        }

        LastLanceSnapshot loaded = LastLancePersistence.Load(simGame);
        if (loaded == null || loaded.Mechs == null || loaded.Mechs.Count == 0) {
          Main.LogDebug("[CarryOverLanceStateGameLogic] No stored last-lance snapshot found.");
          return null;
        }

        if (OnlyIfSameDay && loaded.SimGameDay != simGame.DaysPassed) {
          Main.Logger.Log($"[CarryOverLanceStateGameLogic] Skipping snapshot from day {loaded.SimGameDay} (current day is {simGame.DaysPassed}, OnlyIfSameDay=true).");
          return null;
        }

        string currentContractKey = LastLancePersistence.GetContractKey(combat.ActiveContract);
        if (!string.IsNullOrEmpty(currentContractKey) && string.Equals(loaded.SourceContractId, currentContractKey, StringComparison.Ordinal)) {
          Main.Logger.Log($"[CarryOverLanceStateGameLogic] Skipping self-referential snapshot from previous attempt at '{currentContractKey}'.");
          return null;
        }

        cachedSnapshot = loaded;
        Main.Logger.Log($"[CarryOverLanceStateGameLogic] Loaded snapshot from '{loaded.SourceContractId}' (day {loaded.SimGameDay}, {loaded.Mechs.Count} mech(s)).");
      }

      return cachedSnapshot;
    }

    public void ApplyStatsToMech(Mech mech) {
      if (mech == null || mech.Combat == null || mech.Combat.IsLoadingFromSave) return;
      if (!IsLocalPlayerMech(mech)) return;

      LastLanceSnapshot snapshot = TryGetSnapshot(mech.Combat);
      if (snapshot == null) return;

      // Mark this contract as having consumed any pending consecutive-drop tag in saved SimGame state.
      SimGameState simGame = UnityGameInstance.BattleTechGame?.Simulation;
      if (simGame != null && LastLancePersistence.HasConsecutiveDropTag(simGame) && mech.Combat.ActiveContract != null) {
        LastLancePersistence.SetConsumedConsecutiveContractId(simGame, LastLancePersistence.GetContractKey(mech.Combat.ActiveContract));
      }

      // Match pilot injuries independently by PilotId so swapping a pilot into another chassis
      // never transfers the previous pilot's wounds onto the new pilot.
      ApplyPilotInjuries(mech, snapshot);

      MechCarryOverState mechState = MatchChassisSnapshotEntry(snapshot, mech);
      if (mechState == null) {
        Main.LogDebug($"[CarryOverLanceStateGameLogic] No chassis snapshot match for player mech '{mech.DisplayName}' (GUID '{mech.MechDef?.GUID}').");
        return;
      }

      if (mechState.IsMechDestroyed) {
        Main.Logger.LogWarning($"[CarryOverLanceStateGameLogic] Snapshot entry for '{mech.DisplayName}' was marked destroyed; skipping chassis carryover to avoid spawning a dead unit.");
        return;
      }

      Main.Logger.Log($"[CarryOverLanceStateGameLogic] Applying carried-over state to '{mech.DisplayName}' (Armour={KeepArmour}, StructureAndLimbs={KeepStructureAndLimbs}, Components={KeepComponentDamage}, Ammo={KeepAmmo}, Heat={KeepHeat}, PilotInjuries={KeepPilotInjuries}).");

      try {
        HashSet<ChassisLocations> destroyedLocations = new HashSet<ChassisLocations>();
        ApplyLocations(mech, mechState, destroyedLocations);
        ApplyDestroyedLocationPenalties(mech, destroyedLocations);
        ApplyComponentsAndAmmo(mech, mechState, destroyedLocations);
        ApplyHeat(mech, mechState);

        carriedOverMechGuids.Add(mech.GUID);
      } catch (Exception e) {
        Main.Logger.LogError($"[CarryOverLanceStateGameLogic] Failed to apply carried-over state to '{mech.DisplayName}': {e}");
      }
    }

    public void ApplyStatsToVehicle(Vehicle vehicle) {
      if (vehicle == null || vehicle.Combat == null || vehicle.Combat.IsLoadingFromSave) return;
      if (!IsLocalPlayerActor(vehicle)) return;

      LastLanceSnapshot snapshot = TryGetSnapshot(vehicle.Combat);
      if (snapshot == null) return;

      ApplyPilotInjuriesForActor(vehicle, snapshot);

      MechCarryOverState vehState = MatchVehicleSnapshotEntry(snapshot, vehicle);
      if (vehState == null || vehState.IsMechDestroyed) return;

      Main.Logger.Log($"[CarryOverLanceStateGameLogic] Applying carried-over state to vehicle '{vehicle.DisplayName}'.");

      try {
        if (vehState.VehicleLocations != null) {
          for (int i = 0; i < vehState.VehicleLocations.Count; i++) {
            VehicleLocationCarryOverState savedLoc = vehState.VehicleLocations[i];
            string armorStat = vehicle.GetStringForArmorLocation(savedLoc.Location);
            string structStat = vehicle.GetStringForStructureLocation(savedLoc.Location);
            string dmgStat = vehicle.GetStringForStructureDamageLevel(savedLoc.Location);

            if (KeepStructureAndLimbs && vehicle.StatCollection.ContainsStatistic(structStat)) {
              float maxS = vehicle.StatCollection.GetValue<float>(structStat);
              float targetS = Mathf.Clamp(savedLoc.CurrentStructure, 1f, Mathf.Max(1f, maxS));
              vehicle.StatCollection.Set<float>(structStat, targetS);
              if (vehicle.StatCollection.ContainsStatistic(dmgStat)) {
                vehicle.StatCollection.Set<LocationDamageLevel>(dmgStat, savedLoc.DamageLevel == LocationDamageLevel.Destroyed ? LocationDamageLevel.NonFunctional : savedLoc.DamageLevel);
              }
            }

            if (KeepArmour && vehicle.StatCollection.ContainsStatistic(armorStat)) {
              float maxA = vehicle.StatCollection.GetValue<float>(armorStat);
              vehicle.StatCollection.Set<float>(armorStat, Mathf.Clamp(savedLoc.CurrentArmor, 0f, Mathf.Max(0f, maxA)));
            }
          }
        }

        if (vehicle.allComponents != null && vehState.Components != null) {
          HashSet<int> usedIndices = new HashSet<int>();
          bool changed = false;
          for (int i = 0; i < vehicle.allComponents.Count; i++) {
            MechComponent comp = vehicle.allComponents[i];
            if (comp == null) continue;
            ComponentCarryOverState savedComp = MatchComponentState(vehState.Components, i, comp, (ChassisLocations)comp.Location, usedIndices);
            if (savedComp == null) continue;

            if (KeepComponentDamage && savedComp.DamageLevel != comp.DamageLevel) {
              comp.StatCollection.Set<ComponentDamageLevel>("DamageLevel", savedComp.DamageLevel);
              if (savedComp.DamageLevel >= ComponentDamageLevel.Penalized) {
                comp.CancelCreatedEffects(performAuraRefresh: false);
              }
              changed = true;
            }

            if (KeepAmmo && savedComp.IsAmmoBox && comp is AmmunitionBox ammoBox && ammoBox.StatCollection.ContainsStatistic("CurrentAmmo")) {
              int capacity = Math.Max(ammoBox.AmmoCapacity, ammoBox.StatCollection.GetValue<int>("CurrentAmmo"));
              ammoBox.StatCollection.Set<int>("CurrentAmmo", Mathf.Clamp(savedComp.CurrentAmmo, 0, capacity));
              changed = true;
            }
          }
          if (changed) {
            vehicle.CalcAndSetAlphaStrikesRemaining();
          }
        }
      } catch (Exception e) {
        Main.Logger.LogError($"[CarryOverLanceStateGameLogic] Failed to apply carried-over state to vehicle '{vehicle.DisplayName}': {e}");
      }
    }

    private void ApplyPilotInjuriesForActor(AbstractActor actor, LastLanceSnapshot snapshot) {
      Pilot pilot = actor?.GetPilot();
      if (pilot == null || !pilot.StatCollection.ContainsStatistic("Injuries")) return;

      string pilotId = pilot.pilotDef?.Description?.Id;
      if (string.IsNullOrEmpty(pilotId)) return;

      for (int i = 0; i < snapshot.Mechs.Count; i++) {
        MechCarryOverState candidate = snapshot.Mechs[i];
        if (candidate != null && string.Equals(candidate.PilotId, pilotId, StringComparison.Ordinal)) {
          int currentInjuries = pilot.Injuries;
          if (KeepPilotInjuries) {
            int maxNonLethal = Math.Max(0, pilot.Health - 1);
            int targetInjuries = Mathf.Clamp(candidate.PilotInjuries, 0, maxNonLethal);
            if (targetInjuries != currentInjuries) pilot.StatCollection.Set<int>("Injuries", targetInjuries);
          } else if (currentInjuries != 0) {
            pilot.StatCollection.Set<int>("Injuries", 0);
          }
          return;
        }
      }
    }

    private MechCarryOverState MatchVehicleSnapshotEntry(LastLanceSnapshot snapshot, Vehicle vehicle) {
      string vehGuid = vehicle.VehicleDef?.GUID;
      if (!string.IsNullOrEmpty(vehGuid)) {
        for (int i = 0; i < snapshot.Mechs.Count; i++) {
          if (matchedSnapshotIndices.Contains(i)) continue;
          if (snapshot.Mechs[i].UnitType == UnitType.Vehicle && string.Equals(snapshot.Mechs[i].MechGuid, vehGuid, StringComparison.Ordinal)) {
            matchedSnapshotIndices.Add(i);
            return snapshot.Mechs[i];
          }
        }
        return null;
      }

      string defId = vehicle.VehicleDef?.Description?.Id;
      string pilotId = vehicle.pilot?.pilotDef?.Description?.Id;
      if (!string.IsNullOrEmpty(defId)) {
        for (int i = 0; i < snapshot.Mechs.Count; i++) {
          if (matchedSnapshotIndices.Contains(i)) continue;
          MechCarryOverState candidate = snapshot.Mechs[i];
          if (candidate.UnitType == UnitType.Vehicle
            && string.Equals(candidate.MechDefId, defId, StringComparison.Ordinal)
            && string.Equals(candidate.PilotId, pilotId, StringComparison.Ordinal)) {
            matchedSnapshotIndices.Add(i);
            return candidate;
          }
        }
      }
      return null;
    }

    private static bool IsLocalPlayerActor(AbstractActor actor) {
      if (actor == null) return false;
      if (!string.IsNullOrEmpty(actor.GUID) && spawningLocalPlayerActorGuids.Contains(actor.GUID)) return true;
      if (actor.Combat?.LocalPlayerTeam == null) return false;
      return actor.TeamId == actor.Combat.LocalPlayerTeam.GUID || (actor.team != null && actor.team.LocalPlayerControlsTeam);
    }

    public void ApplyVisualsOnInitGameRep(Mech mech) {
      if (mech == null || mech.GameRep == null || mech.Combat == null || mech.Combat.IsLoadingFromSave) return;
      if (!IsMechCarriedOver(mech)) return;

      ReconcileAllDestructibles(mech);
      EnforceDestroyedAttachmentsHidden(mech);
      mech.GameRep.UpdateLegDamageAnimFlags(mech.LeftLegDamageLevel, mech.RightLegDamageLevel);
      if (KeepHeat && mech.CurrentHeat > 0) {
        mech.GameRep.UpdateHeatSetting();
      }
      if (mech.GameRep.propertyBlock != null && mech.GameRep.edgeHighlight != null) {
        mech.GameRep.RefreshEdgeCache();
      }
      mech.GameRep.needsToRefreshCombinedMesh = true;
    }

    public static void ReconcileAllDestructibles(Mech mech) {
      MechRepresentation gameRep = mech?.GameRep;
      if (gameRep == null) return;

      for (int i = 0; i < LastLancePersistence.SingleLocations.Length; i++) {
        ChassisLocations loc = LastLancePersistence.SingleLocations[i];
        // Skip locations with 0 max structure (e.g. BTA/RT CustomUnits vehicles or Battle Armor).
        if (mech.GetMaxStructure(loc) <= 0f) continue;

        bool isDestroyed = mech.GetLocationDamageLevel(loc) == LocationDamageLevel.Destroyed || mech.GetCurrentStructure(loc) <= 0f;
        MechDestructibleObject dest = gameRep.GetDestructibleObject((int)loc);
        if (dest != null) {
          if (dest.destroyedRigidbodies == null) {
            dest.GatherRigidbodies();
          }
          dest.CollapseSwap(isDestroyed: isDestroyed);
        }

        if (isDestroyed) {
          gameRep.StopAllPersistentVFXAttachedToLocation((int)loc);
        }
      }

      gameRep.needsToRefreshCombinedMesh = true;
    }

    public static void ReconcileSingleDestructibleAfterStart(MechDestructibleObject dest) {
      if (dest == null) return;

      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver == null) return;

      MechRepresentation gameRep = dest.GetComponentInParent<MechRepresentation>();
      if (gameRep == null || gameRep.parentMech == null) return;

      Mech mech = gameRep.parentMech;
      if (!carryOver.IsMechCarriedOver(mech)) return;

      for (int i = 0; i < LastLancePersistence.SingleLocations.Length; i++) {
        ChassisLocations loc = LastLancePersistence.SingleLocations[i];
        if (gameRep.GetDestructibleObject((int)loc) == dest) {
          if (mech.GetMaxStructure(loc) <= 0f) return;
          bool isDestroyed = mech.GetLocationDamageLevel(loc) == LocationDamageLevel.Destroyed || mech.GetCurrentStructure(loc) <= 0f;
          if (isDestroyed) {
            dest.CollapseSwap(isDestroyed: true);
            gameRep.StopAllPersistentVFXAttachedToLocation((int)loc);
            if (gameRep.propertyBlock != null && gameRep.edgeHighlight != null) {
              gameRep.RefreshEdgeCache();
            }
            gameRep.needsToRefreshCombinedMesh = true;
          }
          return;
        }
      }
    }

    public static void EnforceDestroyedAttachmentsHidden(Mech mech) {
      MechRepresentation gameRep = mech?.GameRep;
      if (gameRep == null) return;

      HashSet<int> destroyedLocInts = GetDestroyedLocationInts(mech);
      if (destroyedLocInts.Count == 0) return;

      // 1. Weapons, weapon mounting points, and CreateBlankPrefabs hardpoint blanks across ALL destroyed locations
      //    (vanilla OnPlayerVisibilityChanged only guards LeftArm & RightArm).
      if (gameRep.weaponReps != null) {
        for (int i = 0; i < gameRep.weaponReps.Count; i++) {
          WeaponRepresentation weaponRep = gameRep.weaponReps[i];
          if (weaponRep != null && destroyedLocInts.Contains(weaponRep.mountedLocation)) {
            HideComponentRepresentation(weaponRep);
          }
        }
      }

      // 2. Misc/support component representations mapped from live mech.allComponents (handles generic
      //    ComponentRepresentations whose reverse mechComponent link is null in vanilla).
      if (mech.allComponents != null) {
        for (int i = 0; i < mech.allComponents.Count; i++) {
          MechComponent comp = mech.allComponents[i];
          if (comp == null || comp.componentRep == null) continue;

          int compLoc = comp.mechComponentRef != null ? (int)comp.mechComponentRef.MountedLocation : comp.Location;
          if (destroyedLocInts.Contains(compLoc)) {
            HideComponentRepresentation(comp.componentRep);
          }
        }
      }

      if (gameRep.miscComponentReps != null) {
        for (int i = 0; i < gameRep.miscComponentReps.Count; i++) {
          ComponentRepresentation compRep = gameRep.miscComponentReps[i];
          if (compRep == null) continue;
          if (compRep.mechComponent != null && destroyedLocInts.Contains(compRep.mechComponent.Location)) {
            HideComponentRepresentation(compRep);
          } else if (compRep is WeaponRepresentation supportWeaponRep && destroyedLocInts.Contains(supportWeaponRep.mountedLocation)) {
            HideComponentRepresentation(supportWeaponRep);
          }
        }
      }

      // 3. Headlights parented under destroyed locations' VFX transforms.
      EnforceDestroyedHeadlightsHidden(mech);

      // 4. Jumpjet representations parented under destroyed legs / torso.
      if (gameRep.jumpjetReps != null) {
        for (int i = 0; i < gameRep.jumpjetReps.Count; i++) {
          JumpjetRepresentation jjRep = gameRep.jumpjetReps[i];
          if (jjRep != null && IsJumpjetOnDestroyedLocation(gameRep, jjRep, destroyedLocInts)) {
            jjRep.OnPlayerVisibilityChanged(VisibilityLevel.None);
          }
        }
      }
    }

    public static void EnforceDestroyedHeadlightsHidden(Mech mech) {
      MechRepresentation gameRep = mech?.GameRep;
      if (gameRep == null || gameRep.headlightReps == null) return;

      HashSet<int> destroyedLocInts = GetDestroyedLocationInts(mech);
      if (destroyedLocInts.Count == 0) return;

      for (int i = 0; i < gameRep.headlightReps.Count; i++) {
        GameObject headlight = gameRep.headlightReps[i];
        if (headlight == null) continue;
        Transform parent = headlight.transform.parent;
        if (parent == null) continue;

        bool hideHeadlight =
          (parent == gameRep.vfxHeadTransform && destroyedLocInts.Contains((int)ChassisLocations.Head)) ||
          (parent == gameRep.vfxLeftShoulderTransform && destroyedLocInts.Contains((int)ChassisLocations.LeftTorso)) ||
          (parent == gameRep.vfxRightShoulderTransform && destroyedLocInts.Contains((int)ChassisLocations.RightTorso)) ||
          (parent == gameRep.vfxLeftLegTransform && destroyedLocInts.Contains((int)ChassisLocations.LeftLeg)) ||
          (parent == gameRep.vfxRightLegTransform && destroyedLocInts.Contains((int)ChassisLocations.RightLeg));

        if (hideHeadlight) {
          headlight.SetActive(false);
        }
      }
    }

    public static bool IsJumpjetOnDestroyedLocation(JumpjetRepresentation jjRep) {
      if (jjRep == null) return false;
      Mech mech = jjRep.parentCombatant as Mech;
      if (mech?.GameRep == null) return false;

      HashSet<int> destroyedLocInts = GetDestroyedLocationInts(mech);
      if (destroyedLocInts.Count == 0) return false;
      return IsJumpjetOnDestroyedLocation(mech.GameRep, jjRep, destroyedLocInts);
    }

    private static bool IsJumpjetOnDestroyedLocation(MechRepresentation gameRep, JumpjetRepresentation jjRep, HashSet<int> destroyedLocInts) {
      Transform parent = jjRep.transform.parent;
      if (parent == null) return false;
      if (parent == gameRep.LeftLegAttach && destroyedLocInts.Contains((int)ChassisLocations.LeftLeg)) return true;
      if (parent == gameRep.RightLegAttach && destroyedLocInts.Contains((int)ChassisLocations.RightLeg)) return true;
      if (parent == gameRep.TorsoAttach && destroyedLocInts.Contains((int)ChassisLocations.CenterTorso)) return true;
      return false;
    }

    private static HashSet<int> GetDestroyedLocationInts(Mech mech) {
      HashSet<int> destroyed = new HashSet<int>();
      for (int i = 0; i < LastLancePersistence.SingleLocations.Length; i++) {
        ChassisLocations loc = LastLancePersistence.SingleLocations[i];
        if (mech.GetMaxStructure(loc) <= 0f) continue;
        if (mech.GetLocationDamageLevel(loc) == LocationDamageLevel.Destroyed || mech.GetCurrentStructure(loc) <= 0f) {
          destroyed.Add((int)loc);
        }
      }
      return destroyed;
    }

    private void ApplyLocations(Mech mech, MechCarryOverState mechState, HashSet<ChassisLocations> destroyedLocations) {
      float fullChassisStructureSum = 0f;
      Dictionary<ChassisLocations, LocationCarryOverState> locLookup = new Dictionary<ChassisLocations, LocationCarryOverState>();
      if (mechState.Locations != null) {
        for (int i = 0; i < mechState.Locations.Count; i++) {
          locLookup[mechState.Locations[i].Location] = mechState.Locations[i];
        }
      }

      bool hasBothLegs = mech.GetMaxStructure(ChassisLocations.LeftLeg) > 0f && mech.GetMaxStructure(ChassisLocations.RightLeg) > 0f;
      bool leftLegDestroyed = hasBothLegs
        && locLookup.TryGetValue(ChassisLocations.LeftLeg, out LocationCarryOverState ll)
        && (ll.CurrentStructure <= 0f || ll.DamageLevel == LocationDamageLevel.Destroyed);
      bool rightLegDestroyed = hasBothLegs
        && locLookup.TryGetValue(ChassisLocations.RightLeg, out LocationCarryOverState rl)
        && (rl.CurrentStructure <= 0f || rl.DamageLevel == LocationDamageLevel.Destroyed);
      bool preventDoubleLegDeath = leftLegDestroyed && rightLegDestroyed;

      for (int i = 0; i < LastLancePersistence.SingleLocations.Length; i++) {
        ChassisLocations loc = LastLancePersistence.SingleLocations[i];
        LocationDef chassisLocDef = mech.MechDef.GetChassisLocationDef(loc);
        LocationLoadoutDef loadoutDef = mech.MechDef.GetLocationLoadoutDef(loc);

        // Respect any BTA/RT/MechEngineer modded armour or structure ceilings rather than clamping down.
        float defMaxStructure = chassisLocDef.InternalStructure * mech.StructureMultiplier;
        float liveMaxStructure = mech.GetMaxStructure(loc);
        float maxStructure = Mathf.Max(defMaxStructure, liveMaxStructure);

        // Skip unused locations (e.g. CustomUnits vehicles/Battle Armor with 0 max structure).
        if (maxStructure <= 0f) continue;

        float defMaxFrontArmor = loadoutDef.AssignedArmor * mech.ArmorMultiplier;
        float liveFrontArmor = GetCurrentFrontArmorStat(mech, loc);
        float maxFrontArmor = Mathf.Max(defMaxFrontArmor, liveFrontArmor);

        float defMaxRearArmor = HasRearArmor(loc) ? loadoutDef.AssignedRearArmor * mech.ArmorMultiplier : 0f;
        float liveRearArmor = HasRearArmor(loc) ? GetCurrentRearArmorStat(mech, loc) : 0f;
        float maxRearArmor = Mathf.Max(defMaxRearArmor, liveRearArmor);

        fullChassisStructureSum += maxStructure;

        locLookup.TryGetValue(loc, out LocationCarryOverState savedLoc);

        bool isDestroyed = false;
        if (KeepStructureAndLimbs && savedLoc != null) {
          float targetStructure = Mathf.Clamp(savedLoc.CurrentStructure, 0f, maxStructure);
          LocationDamageLevel targetDamageLevel = savedLoc.DamageLevel;

          // Never spawn a live mech with 0 CT/Head or both legs 0.
          bool isVital = loc == ChassisLocations.CenterTorso || loc == ChassisLocations.Head || (preventDoubleLegDeath && loc == ChassisLocations.RightLeg);
          if (isVital && (targetStructure <= 0f || targetDamageLevel == LocationDamageLevel.Destroyed)) {
            targetStructure = Mathf.Max(1f, targetStructure);
            targetDamageLevel = LocationDamageLevel.NonFunctional;
          }

          if (targetStructure <= 0f || targetDamageLevel == LocationDamageLevel.Destroyed) {
            targetStructure = 0f;
            targetDamageLevel = LocationDamageLevel.Destroyed;
            isDestroyed = true;
            destroyedLocations.Add(loc);
          }

          SetStructureStat(mech, loc, targetStructure);
          SetDamageLevelStat(mech, loc, targetDamageLevel);
        } else if (!KeepStructureAndLimbs) {
          SetStructureStat(mech, loc, maxStructure);
          SetDamageLevelStat(mech, loc, LocationDamageLevel.Functional);
        } else {
          if (mech.GetLocationDamageLevel(loc) == LocationDamageLevel.Destroyed || mech.GetCurrentStructure(loc) <= 0f) {
            isDestroyed = true;
            destroyedLocations.Add(loc);
          }
        }

        if (isDestroyed) {
          SetFrontArmorStat(mech, loc, 0f);
          if (HasRearArmor(loc)) SetRearArmorStat(mech, loc, 0f);
        } else if (KeepArmour && savedLoc != null) {
          float targetFront = Mathf.Clamp(savedLoc.CurrentArmor, 0f, maxFrontArmor);
          SetFrontArmorStat(mech, loc, targetFront);
          if (HasRearArmor(loc) && savedLoc.CurrentRearArmor >= 0f) {
            float targetRear = Mathf.Clamp(savedLoc.CurrentRearArmor, 0f, maxRearArmor);
            SetRearArmorStat(mech, loc, targetRear);
          }
        }
      }

      // Ensure dependent limbs (LeftArm <- LeftTorso, RightArm <- RightTorso) stay consistent
      // only when the child location actually exists on the chassis (maxStructure > 0).
      if (mech.GetMaxStructure(ChassisLocations.LeftArm) > 0f) {
        EnforceDependentLocationDestruction(mech, ChassisLocations.LeftTorso, ChassisLocations.LeftArm, destroyedLocations);
      }
      if (mech.GetMaxStructure(ChassisLocations.RightArm) > 0f) {
        EnforceDependentLocationDestruction(mech, ChassisLocations.RightTorso, ChassisLocations.RightArm, destroyedLocations);
      }

      // Keep StartingStructure at least at full chassis max so HUD structure bars show true damage
      // without shrinking any BTA/RT modded StartingStructure.
      if (fullChassisStructureSum > mech.StartingStructure) {
        mech.StartingStructure = fullChassisStructureSum;
      }
    }

    private void ApplyDestroyedLocationPenalties(Mech mech, HashSet<ChassisLocations> destroyedLocations) {
      if (destroyedLocations.Count == 0) return;

      // Mirror vanilla Mech.OnLocationDestroyed: a destroyed leg zeroes RunSpeed.
      if (destroyedLocations.Contains(ChassisLocations.LeftLeg) || destroyedLocations.Contains(ChassisLocations.RightLeg)) {
        if (mech.StatCollection.ContainsStatistic("RunSpeed")) {
          mech.StatCollection.Set<float>("RunSpeed", 0f);
        }
      }

      // Mirror vanilla Mech.UpdateMinStability: recompute permanent stability floor from destroyed locations.
      bool onlyLegs = mech.Combat.Constants.PilotingConstants.OnlyPermanentLossFromLegs;
      float lossPerLoc = mech.Combat.Constants.PilotingConstants.LocationDestroyedPermanentStabilityLoss;
      float minStability = 0f;
      foreach (ChassisLocations loc in destroyedLocations) {
        if (!onlyLegs || loc == ChassisLocations.LeftLeg || loc == ChassisLocations.RightLeg) {
          minStability += lossPerLoc * mech.MaxStability;
        }
      }

      if (minStability > 0f && mech.StatCollection.ContainsStatistic("MinStability")) {
        mech.StatCollection.Set<float>("MinStability", minStability);
        if (mech._stability < minStability) {
          mech._stability = minStability;
        }
        if (mech.StatCollection.ContainsStatistic("Stability") && mech.StatCollection.GetValue<float>("Stability") < minStability) {
          mech.StatCollection.Set<float>("Stability", minStability);
        }
      }
    }

    private void EnforceDependentLocationDestruction(Mech mech, ChassisLocations parentLoc, ChassisLocations childLoc, HashSet<ChassisLocations> destroyedLocations) {
      if (!destroyedLocations.Contains(parentLoc) || destroyedLocations.Contains(childLoc)) return;
      destroyedLocations.Add(childLoc);
      SetStructureStat(mech, childLoc, 0f);
      SetDamageLevelStat(mech, childLoc, LocationDamageLevel.Destroyed);
      SetFrontArmorStat(mech, childLoc, 0f);
    }

    private void ApplyComponentsAndAmmo(Mech mech, MechCarryOverState mechState, HashSet<ChassisLocations> destroyedLocations) {
      if (mech.allComponents == null) return;

      HashSet<int> usedSnapshotCompIndices = new HashSet<int>();
      bool ammoOrComponentChanged = false;

      for (int i = 0; i < mech.allComponents.Count; i++) {
        MechComponent comp = mech.allComponents[i];
        if (comp == null) continue;

        ChassisLocations mountedLoc = comp.mechComponentRef != null
          ? comp.mechComponentRef.MountedLocation
          : (ChassisLocations)comp.Location;

        ComponentCarryOverState savedComp = MatchComponentState(mechState.Components, i, comp, mountedLoc, usedSnapshotCompIndices);
        ComponentDamageLevel previousLevel = comp.DamageLevel;
        ComponentDamageLevel targetLevel = previousLevel;

        bool inDestroyedLocation = destroyedLocations.Contains(mountedLoc);
        if (inDestroyedLocation) {
          targetLevel = ComponentDamageLevel.Destroyed;
        } else if (KeepComponentDamage && savedComp != null) {
          targetLevel = savedComp.DamageLevel;
        } else if (!KeepComponentDamage) {
          targetLevel = ComponentDamageLevel.Functional;
        }

        bool levelChanged = targetLevel != previousLevel;
        if (levelChanged || inDestroyedLocation) {
          comp.StatCollection.Set<ComponentDamageLevel>("DamageLevel", targetLevel);
          modifiedComponentKeys.Add(GetComponentKey(comp));
          ammoOrComponentChanged = true;
        }

        // Only cancel/re-init passive effects on components we actually modified or whose location is destroyed,
        // so BTA/RT quirk/engine/CAE effects on unchanged components are never disturbed.
        if ((levelChanged || inDestroyedLocation) && targetLevel >= ComponentDamageLevel.Penalized) {
          comp.CancelCreatedEffects(performAuraRefresh: false);
        } else if (levelChanged && targetLevel == ComponentDamageLevel.Functional && previousLevel >= ComponentDamageLevel.Penalized && comp.createdEffectIDs.Count == 0) {
          // Component was restored by KeepComponentDamage=false; re-apply passive self effects cleanly.
          ComponentDamageLevel origRefLevel = comp.baseComponentRef.DamageLevel;
          comp.baseComponentRef.DamageLevel = ComponentDamageLevel.Functional;
          try {
            comp.InitPassiveSelfEffects();
          } finally {
            comp.baseComponentRef.DamageLevel = origRefLevel;
          }
        }

        if (KeepAmmo && savedComp != null) {
          if (savedComp.IsAmmoBox && comp is AmmunitionBox ammoBox && ammoBox.StatCollection.ContainsStatistic("CurrentAmmo")) {
            int liveAmmo = ammoBox.StatCollection.GetValue<int>("CurrentAmmo");
            int capacity = Math.Max(ammoBox.AmmoCapacity, liveAmmo);
            int clampedAmmo = Mathf.Clamp(savedComp.CurrentAmmo, 0, capacity);
            ammoBox.StatCollection.Set<int>("CurrentAmmo", clampedAmmo);
            ammoOrComponentChanged = true;
          }

          if (savedComp.HasInternalAmmo && comp is Weapon weapon && weapon.weaponDef != null && weapon.weaponDef.StartingAmmoCapacity > 0
            && weapon.StatCollection.ContainsStatistic("InternalAmmo")) {
            int maxInternal = Math.Max(weapon.weaponDef.StartingAmmoCapacity, weapon.StatCollection.GetValue<int>("InternalAmmo"));
            int clampedInternal = Mathf.Clamp(savedComp.InternalAmmo, 0, maxInternal);
            weapon.StatCollection.Set<int>("InternalAmmo", clampedInternal);
            ammoOrComponentChanged = true;
          }
        }
      }

      if (ammoOrComponentChanged) {
        mech.CalcAndSetAlphaStrikesRemaining();
      }
    }

    private void ApplyHeat(Mech mech, MechCarryOverState mechState) {
      if (!KeepHeat) return;
      int maxHeat = Math.Max(0, mech.MaxHeat - 1);
      int targetHeat = Mathf.Clamp(mechState.CurrentHeat, 0, maxHeat);
      mech.StatCollection.Set<int>("CurrentHeat", targetHeat);
    }

    private void ApplyPilotInjuries(Mech mech, LastLanceSnapshot snapshot) {
      if (mech.pilot == null) return;

      string pilotId = mech.pilot.pilotDef?.Description?.Id;
      if (string.IsNullOrEmpty(pilotId)) return;

      MechCarryOverState matchedPilotEntry = null;
      for (int i = 0; i < snapshot.Mechs.Count; i++) {
        MechCarryOverState candidate = snapshot.Mechs[i];
        if (candidate != null && string.Equals(candidate.PilotId, pilotId, StringComparison.Ordinal)) {
          matchedPilotEntry = candidate;
          break;
        }
      }

      if (matchedPilotEntry == null || !mech.pilot.StatCollection.ContainsStatistic("Injuries")) return;

      int currentInjuries = mech.pilot.Injuries;
      if (KeepPilotInjuries) {
        // Clamp against Health (not TotalHealth) because vanilla Pilot.IsIncapacitated checks Injuries >= Health.
        int maxNonLethal = Math.Max(0, mech.pilot.Health - 1);
        int targetInjuries = Mathf.Clamp(matchedPilotEntry.PilotInjuries, 0, maxNonLethal);
        if (targetInjuries != currentInjuries) {
          mech.pilot.StatCollection.Set<int>("Injuries", targetInjuries);
        }
      } else if (currentInjuries != 0) {
        mech.pilot.StatCollection.Set<int>("Injuries", 0);
      }
    }

    private static void HideComponentRepresentation(ComponentRepresentation rep) {
      if (rep == null) return;
      rep.OnPlayerVisibilityChanged(VisibilityLevel.None);
      Renderer[] childRenderers = rep.GetComponentsInChildren<Renderer>(includeInactive: true);
      if (childRenderers != null) {
        for (int i = 0; i < childRenderers.Length; i++) {
          if (childRenderers[i] != null) {
            childRenderers[i].enabled = false;
          }
        }
      }
    }

    private MechCarryOverState MatchChassisSnapshotEntry(LastLanceSnapshot snapshot, Mech mech) {
      string mechGuid = mech.MechDef?.GUID;
      if (!string.IsNullOrEmpty(mechGuid)) {
        for (int i = 0; i < snapshot.Mechs.Count; i++) {
          if (matchedSnapshotIndices.Contains(i)) continue;
          if (string.Equals(snapshot.Mechs[i].MechGuid, mechGuid, StringComparison.Ordinal)) {
            matchedSnapshotIndices.Add(i);
            return snapshot.Mechs[i];
          }
        }
        // When a mech has a valid SimGame GUID and doesn't match any snapshot GUID,
        // it is a different chassis - do not fall back to another mech of the same model.
        return null;
      }

      // Only fall back by MechDefId + PilotId when GUID is genuinely missing.
      string mechDefId = mech.MechDef?.Description?.Id;
      string pilotId = mech.pilot?.pilotDef?.Description?.Id;
      if (!string.IsNullOrEmpty(mechDefId)) {
        for (int i = 0; i < snapshot.Mechs.Count; i++) {
          if (matchedSnapshotIndices.Contains(i)) continue;
          MechCarryOverState candidate = snapshot.Mechs[i];
          if (string.Equals(candidate.MechDefId, mechDefId, StringComparison.Ordinal)
            && string.Equals(candidate.PilotId, pilotId, StringComparison.Ordinal)) {
            matchedSnapshotIndices.Add(i);
            return candidate;
          }
        }
      }

      return null;
    }

    private static ComponentCarryOverState MatchComponentState(
      List<ComponentCarryOverState> savedComponents,
      int componentIndex,
      MechComponent comp,
      ChassisLocations mountedLoc,
      HashSet<int> usedIndices
    ) {
      if (savedComponents == null || savedComponents.Count == 0) return null;

      string defId = comp.defId ?? "";
      if (componentIndex < savedComponents.Count && !usedIndices.Contains(componentIndex)) {
        ComponentCarryOverState direct = savedComponents[componentIndex];
        if (string.Equals(direct.DefId, defId, StringComparison.Ordinal) && direct.MountedLocation == mountedLoc) {
          usedIndices.Add(componentIndex);
          return direct;
        }
      }

      for (int i = 0; i < savedComponents.Count; i++) {
        if (usedIndices.Contains(i)) continue;
        ComponentCarryOverState candidate = savedComponents[i];
        if (string.Equals(candidate.DefId, defId, StringComparison.Ordinal) && candidate.MountedLocation == mountedLoc) {
          usedIndices.Add(i);
          return candidate;
        }
      }

      return null;
    }

    private static bool IsLocalPlayerMech(Mech mech) {
      if (mech == null) return false;
      if (!string.IsNullOrEmpty(mech.GUID) && spawningLocalPlayerActorGuids.Contains(mech.GUID)) return true;
      if (mech.Combat?.LocalPlayerTeam == null) return false;
      return mech.TeamId == mech.Combat.LocalPlayerTeam.GUID || (mech.team != null && mech.team.LocalPlayerControlsTeam);
    }

    private static bool HasRearArmor(ChassisLocations loc) {
      return loc == ChassisLocations.CenterTorso
        || loc == ChassisLocations.LeftTorso
        || loc == ChassisLocations.RightTorso;
    }

    private static float GetCurrentFrontArmorStat(Mech mech, ChassisLocations loc) {
      string statName = $"{loc}.Armor";
      return mech.StatCollection.ContainsStatistic(statName) ? mech.StatCollection.GetValue<float>(statName) : 0f;
    }

    private static float GetCurrentRearArmorStat(Mech mech, ChassisLocations loc) {
      string statName = $"{loc}.RearArmor";
      return mech.StatCollection.ContainsStatistic(statName) ? mech.StatCollection.GetValue<float>(statName) : 0f;
    }

    private static void SetFrontArmorStat(Mech mech, ChassisLocations loc, float value) {
      string statName = $"{loc}.Armor";
      if (mech.StatCollection.ContainsStatistic(statName)) {
        mech.StatCollection.Set<float>(statName, value);
      }
    }

    private static void SetRearArmorStat(Mech mech, ChassisLocations loc, float value) {
      string statName = $"{loc}.RearArmor";
      if (mech.StatCollection.ContainsStatistic(statName)) {
        mech.StatCollection.Set<float>(statName, value);
      }
    }

    private static void SetStructureStat(Mech mech, ChassisLocations loc, float value) {
      string statName = $"{loc}.Structure";
      if (mech.StatCollection.ContainsStatistic(statName)) {
        mech.StatCollection.Set<float>(statName, value);
      }
    }

    private static void SetDamageLevelStat(Mech mech, ChassisLocations loc, LocationDamageLevel level) {
      string statName = $"{loc}.DamageLevel";
      if (mech.StatCollection.ContainsStatistic(statName)) {
        mech.StatCollection.Set<LocationDamageLevel>(statName, level);
      }
    }

    public override void FromJSON(string json) {
      JSONSerializationUtility.FromJSON<CarryOverLanceStateGameLogic>(this, json);
    }

    public override string GenerateJSONTemplate() {
      return JSONSerializationUtility.ToJSON<CarryOverLanceStateGameLogic>(new CarryOverLanceStateGameLogic());
    }

    public override string ToJSON() {
      return JSONSerializationUtility.ToJSON<CarryOverLanceStateGameLogic>(this);
    }
  }
}
