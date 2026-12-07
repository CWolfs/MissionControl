using System;
using System.Collections.Generic;

using BattleTech;

using Newtonsoft.Json;

namespace MissionControl.SaveSupport {
  public class LocationCarryOverState {
    public ChassisLocations Location { get; set; }
    public float CurrentArmor { get; set; }
    public float CurrentRearArmor { get; set; }
    public float CurrentStructure { get; set; }
    public LocationDamageLevel DamageLevel { get; set; }
  }

  public class ComponentCarryOverState {
    public int Index { get; set; }
    public string DefId { get; set; }
    public ChassisLocations MountedLocation { get; set; }
    public ComponentDamageLevel DamageLevel { get; set; }
    public bool IsAmmoBox { get; set; }
    public int CurrentAmmo { get; set; }
    public bool HasInternalAmmo { get; set; }
    public int InternalAmmo { get; set; }
  }

  public class VehicleLocationCarryOverState {
    public VehicleChassisLocations Location { get; set; }
    public float CurrentArmor { get; set; }
    public float CurrentStructure { get; set; }
    public LocationDamageLevel DamageLevel { get; set; }
  }

  public class MechCarryOverState {
    public UnitType UnitType { get; set; } = UnitType.Mech;
    public string TeamGuid { get; set; }
    public string MechGuid { get; set; }
    public string MechDefId { get; set; }
    public string PilotId { get; set; }
    public bool IsMechDestroyed { get; set; }
    public bool IsPilotUnavailable { get; set; }
    public bool IsFieldableForConsecutiveDrop { get; set; }
    public int CurrentHeat { get; set; }
    public int PilotInjuries { get; set; }
    public List<LocationCarryOverState> Locations { get; set; } = new List<LocationCarryOverState>();
    public List<VehicleLocationCarryOverState> VehicleLocations { get; set; } = new List<VehicleLocationCarryOverState>();
    public List<ComponentCarryOverState> Components { get; set; } = new List<ComponentCarryOverState>();
  }

  public class LastLanceSnapshot {
    public int SimGameDay { get; set; }
    public string SourceContractId { get; set; }
    public List<MechCarryOverState> Mechs { get; set; } = new List<MechCarryOverState>();
  }

  public static class LastLancePersistence {
    public const string STAT_NAME = "MC_LastLanceSnapshot";
    public const string CONSUMED_CONTRACT_STAT = "MC_ConsecutiveDropContractId";
    public const string EXPECTED_CONTRACT_STAT = "MC_ExpectedConsecutiveContractId";
    public const string CONSECUTIVE_DROP_TAG = "mc_immediate_consecutive_drop";
    public const string IMMEDIATE_CONSECUTIVE_DROP_FIELD = "ImmediateConsecutiveDrop";
    public const string CARRY_OVER_LANCE_STATE_FIELD = "CarryOverLanceState";

    public static readonly ChassisLocations[] SingleLocations = new ChassisLocations[] {
      ChassisLocations.Head,
      ChassisLocations.CenterTorso,
      ChassisLocations.LeftTorso,
      ChassisLocations.RightTorso,
      ChassisLocations.LeftArm,
      ChassisLocations.RightArm,
      ChassisLocations.LeftLeg,
      ChassisLocations.RightLeg
    };

    public static readonly VehicleChassisLocations[] VehicleLocations = new VehicleChassisLocations[] {
      VehicleChassisLocations.Front,
      VehicleChassisLocations.Left,
      VehicleChassisLocations.Right,
      VehicleChassisLocations.Rear,
      VehicleChassisLocations.Turret
    };

    // Captured at Contract.CompleteContract while live combat actors still exist, then promoted to
    // SimGameState.CompanyStats only when SimGameState.ResolveCompleteContract commits the contract.
    // This prevents "Restart Mission" on a failed Stage 2 from overwriting Stage 1's snapshot.
    private static LastLanceSnapshot pendingSnapshot = null;
    private static string pendingContractKey = null;

    public static string GetContractKey(Contract contract) {
      if (contract == null) return "";
      if (contract.Override != null && !string.IsNullOrEmpty(contract.Override.ID)) {
        return contract.Override.ID;
      }
      return contract.Name ?? "";
    }

    public static void CapturePendingFromCombat(Contract contract, SimGameState simGame) {
      if (contract == null || simGame == null || contract.Simulated) return;

      CombatGameState combat = UnityGameInstance.BattleTechGame?.Combat;
      if (combat == null || combat.LocalPlayerTeam == null) return;

      string contractKey = GetContractKey(contract);
      LastLanceSnapshot snapshot = new LastLanceSnapshot {
        SimGameDay = simGame.DaysPassed,
        SourceContractId = contractKey
      };

      string playerTeamGuid = combat.LocalPlayerTeam.GUID;
      List<AbstractActor> allActors = combat.AllActors;
      for (int i = 0; i < allActors.Count; i++) {
        AbstractActor actor = allActors[i];
        if (actor == null) continue;
        bool isPlayerControlled = actor.TeamId == playerTeamGuid || (actor.team != null && actor.team.LocalPlayerControlsTeam);
        if (!isPlayerControlled) continue;

        if (actor is Mech mech) {
          snapshot.Mechs.Add(CaptureMechState(mech));
        } else if (actor is Vehicle vehicle) {
          snapshot.Mechs.Add(CaptureVehicleState(vehicle));
        }
      }

      // Always store the pending snapshot (even if 0 units) so an older snapshot from two contracts ago
      // cannot remain eligible after a contract with no local-player units completes.
      pendingSnapshot = snapshot;
      pendingContractKey = contractKey;
      Main.Logger.Log($"[LastLancePersistence.CapturePendingFromCombat] Buffered {snapshot.Mechs.Count} player unit(s) from '{contractKey}' on day {snapshot.SimGameDay}.");
    }

    private static bool IsEscaped(AbstractActor actor) {
      return actor != null && (actor.DeathMethod == DeathMethod.DespawnedEscaped || actor.DeathMethod == DeathMethod.DespawnedNoMessage);
    }

    private static MechCarryOverState CaptureMechState(Mech mech) {
      // Guard location death checks with GetMaxStructure > 0 so BTA/RT CustomUnits vehicles
      // and Battle Armor squads (which have 0 max structure on unused locations) are not
      // falsely marked destroyed. Also distinguish Dropship-escaped actors (DespawnedEscaped)
      // from true combat losses, because vanilla DespawnActor invokes HandleDeath.
      bool ctDead = mech.GetMaxStructure(ChassisLocations.CenterTorso) > 0f && mech.CenterTorsoStructure <= 0f;
      bool headDead = mech.GetMaxStructure(ChassisLocations.Head) > 0f && mech.HeadStructure <= 0f;
      bool bothLegsDead = mech.GetMaxStructure(ChassisLocations.LeftLeg) > 0f
        && mech.GetMaxStructure(ChassisLocations.RightLeg) > 0f
        && mech.LeftLegStructure <= 0f
        && mech.RightLegStructure <= 0f;

      bool escaped = IsEscaped(mech);
      bool diedInCombat = !escaped && (mech.IsDead || mech.HasHandledDeath);
      bool isMechDestroyed = diedInCombat || ctDead || headDead || bothLegsDead;

      Pilot pilot = mech.pilot;
      bool isPilotUnavailable = pilot == null || pilot.IsIncapacitated || pilot.HasEjected;
      bool isFieldable = !isMechDestroyed && !isPilotUnavailable;

      MechCarryOverState mechState = new MechCarryOverState {
        UnitType = UnitType.Mech,
        TeamGuid = mech.TeamId ?? "",
        MechGuid = mech.MechDef?.GUID ?? "",
        MechDefId = mech.MechDef?.Description?.Id ?? "",
        PilotId = pilot?.pilotDef?.Description?.Id ?? "",
        IsMechDestroyed = isMechDestroyed,
        IsPilotUnavailable = isPilotUnavailable,
        IsFieldableForConsecutiveDrop = isFieldable,
        CurrentHeat = mech.CurrentHeat,
        PilotInjuries = pilot != null ? pilot.Injuries : 0
      };

      for (int locIdx = 0; locIdx < SingleLocations.Length; locIdx++) {
        ChassisLocations loc = SingleLocations[locIdx];
        float frontArmor = GetLocationFrontArmor(mech, loc);
        float rearArmor = GetLocationRearArmor(mech, loc);
        float structure = mech.GetCurrentStructure(loc);
        LocationDamageLevel damageLevel = mech.GetLocationDamageLevel(loc);
        if (structure <= 0f) {
          damageLevel = LocationDamageLevel.Destroyed;
          frontArmor = 0f;
          rearArmor = 0f;
        }

        mechState.Locations.Add(new LocationCarryOverState {
          Location = loc,
          CurrentArmor = frontArmor,
          CurrentRearArmor = rearArmor,
          CurrentStructure = structure,
          DamageLevel = damageLevel
        });
      }

      CaptureComponents(mech.allComponents, mechState.Components);
      return mechState;
    }

    private static MechCarryOverState CaptureVehicleState(Vehicle vehicle) {
      bool isDestroyed = !IsEscaped(vehicle) && (vehicle.IsDead || vehicle.HasHandledDeath);
      Pilot pilot = vehicle.pilot;
      bool isPilotUnavailable = pilot == null || pilot.IsIncapacitated || pilot.HasEjected;

      MechCarryOverState state = new MechCarryOverState {
        UnitType = UnitType.Vehicle,
        TeamGuid = vehicle.TeamId ?? "",
        MechGuid = vehicle.VehicleDef?.GUID ?? "",
        MechDefId = vehicle.VehicleDef?.Description?.Id ?? "",
        PilotId = pilot?.pilotDef?.Description?.Id ?? "",
        IsMechDestroyed = isDestroyed,
        IsPilotUnavailable = isPilotUnavailable,
        IsFieldableForConsecutiveDrop = !isDestroyed && !isPilotUnavailable,
        CurrentHeat = 0,
        PilotInjuries = pilot != null ? pilot.Injuries : 0
      };

      for (int i = 0; i < VehicleLocations.Length; i++) {
        VehicleChassisLocations loc = VehicleLocations[i];
        if (loc == VehicleChassisLocations.Turret && (vehicle.VehicleDef?.Chassis == null || !vehicle.VehicleDef.Chassis.HasTurret)) {
          continue;
        }

        string armorStat = vehicle.GetStringForArmorLocation(loc);
        string structStat = vehicle.GetStringForStructureLocation(loc);
        string dmgStat = vehicle.GetStringForStructureDamageLevel(loc);
        float armor = vehicle.StatCollection.ContainsStatistic(armorStat) ? vehicle.StatCollection.GetValue<float>(armorStat) : 0f;
        float structure = vehicle.StatCollection.ContainsStatistic(structStat) ? vehicle.StatCollection.GetValue<float>(structStat) : 0f;
        LocationDamageLevel dmg = vehicle.StatCollection.ContainsStatistic(dmgStat) ? vehicle.StatCollection.GetValue<LocationDamageLevel>(dmgStat) : LocationDamageLevel.Functional;

        state.VehicleLocations.Add(new VehicleLocationCarryOverState {
          Location = loc,
          CurrentArmor = armor,
          CurrentStructure = structure,
          DamageLevel = dmg
        });
      }

      CaptureComponents(vehicle.allComponents, state.Components);
      return state;
    }

    private static void CaptureComponents(List<MechComponent> allComponents, List<ComponentCarryOverState> targetList) {
      if (allComponents == null) return;
      for (int compIdx = 0; compIdx < allComponents.Count; compIdx++) {
        MechComponent comp = allComponents[compIdx];
        if (comp == null) continue;

        AmmunitionBox ammoBox = comp as AmmunitionBox;
        bool isAmmoBox = ammoBox != null;
        int currentAmmo = isAmmoBox && ammoBox.StatCollection.ContainsStatistic("CurrentAmmo")
          ? ammoBox.StatCollection.GetValue<int>("CurrentAmmo")
          : 0;

        Weapon weapon = comp as Weapon;
        bool hasInternalAmmo = weapon != null && weapon.weaponDef != null && weapon.weaponDef.StartingAmmoCapacity > 0;
        int internalAmmo = hasInternalAmmo ? weapon.InternalAmmo : 0;

        targetList.Add(new ComponentCarryOverState {
          Index = compIdx,
          DefId = comp.defId ?? "",
          MountedLocation = comp.mechComponentRef != null
            ? comp.mechComponentRef.MountedLocation
            : (ChassisLocations)comp.Location,
          DamageLevel = comp.DamageLevel,
          IsAmmoBox = isAmmoBox,
          CurrentAmmo = currentAmmo,
          HasInternalAmmo = hasInternalAmmo,
          InternalAmmo = internalAmmo
        });
      }
    }

    public static void CommitPendingForAcceptedContract(Contract completedContract, SimGameState simGame) {
      if (completedContract == null || simGame == null) return;

      string resolvedKey = GetContractKey(completedContract);
      if (pendingSnapshot != null && string.Equals(pendingContractKey, resolvedKey, StringComparison.Ordinal)) {
        Store(simGame, pendingSnapshot);
        Main.Logger.Log($"[LastLancePersistence.CommitPendingForAcceptedContract] Committed {pendingSnapshot.Mechs.Count} player unit(s) for '{resolvedKey}' on day {pendingSnapshot.SimGameDay}.");
        DiscardPendingSnapshot();
      }
    }

    public static void CommitPendingForResolvedContract(Contract completedContract, SimGameState simGame) {
      if (completedContract == null || simGame == null) return;

      string resolvedKey = GetContractKey(completedContract);

      // Clear the incoming consecutive-drop handover BEFORE ResolveCompleteContract applies
      // this contract's OnContractSuccessResults / OnContractFailureResults (so 3-stage chains work).
      string consumedContractId = GetConsumedConsecutiveContractId(simGame);
      if (!string.IsNullOrEmpty(consumedContractId) && string.Equals(consumedContractId, resolvedKey, StringComparison.Ordinal)) {
        ClearConsecutiveDropTag(simGame);
        ClearConsumedConsecutiveContractId(simGame);
        ClearExpectedConsecutiveContractId(simGame);
      }

      // Idempotent fallback if a caller bypassed SimGameState.OnCompleteContract.
      if (pendingSnapshot != null && string.Equals(pendingContractKey, resolvedKey, StringComparison.Ordinal)) {
        Store(simGame, pendingSnapshot);
        Main.Logger.Log($"[LastLancePersistence.CommitPendingForResolvedContract] Committed {pendingSnapshot.Mechs.Count} player unit(s) for '{resolvedKey}' on day {pendingSnapshot.SimGameDay}.");
      }

      DiscardPendingSnapshot();
    }

    public static void DiscardPendingSnapshot() {
      pendingSnapshot = null;
      pendingContractKey = null;
    }

    public static void Store(SimGameState simGame, LastLanceSnapshot snapshot) {
      if (simGame == null || snapshot == null) return;

      string json = JsonConvert.SerializeObject(snapshot);
      if (simGame.CompanyStats.ContainsStatistic(STAT_NAME)) {
        simGame.CompanyStats.Set<string>(STAT_NAME, json);
      } else {
        simGame.CompanyStats.AddStatistic<string>(STAT_NAME, json);
      }
      Main.LogDebug($"[LastLancePersistence.Store] Stored snapshot ({json.Length} chars).");
    }

    public static LastLanceSnapshot Load(SimGameState simGame) {
      if (simGame == null || !simGame.CompanyStats.ContainsStatistic(STAT_NAME)) return null;

      string json = simGame.CompanyStats.GetValue<string>(STAT_NAME);
      if (string.IsNullOrEmpty(json)) return null;

      try {
        return JsonConvert.DeserializeObject<LastLanceSnapshot>(json);
      } catch (Exception e) {
        Main.Logger.LogError($"[LastLancePersistence.Load] Could not deserialise saved lance snapshot: {e.Message}");
        return null;
      }
    }

    public static void Clear(SimGameState simGame) {
      if (simGame != null && simGame.CompanyStats.ContainsStatistic(STAT_NAME)) {
        simGame.CompanyStats.RemoveStatistic(STAT_NAME);
      }
    }

    public static void SetConsumedConsecutiveContractId(SimGameState simGame, string contractId) {
      if (simGame == null || string.IsNullOrEmpty(contractId)) return;
      if (simGame.CompanyStats.ContainsStatistic(CONSUMED_CONTRACT_STAT)) {
        simGame.CompanyStats.Set<string>(CONSUMED_CONTRACT_STAT, contractId);
      } else {
        simGame.CompanyStats.AddStatistic<string>(CONSUMED_CONTRACT_STAT, contractId);
      }
    }

    public static string GetConsumedConsecutiveContractId(SimGameState simGame) {
      if (simGame == null || !simGame.CompanyStats.ContainsStatistic(CONSUMED_CONTRACT_STAT)) return null;
      return simGame.CompanyStats.GetValue<string>(CONSUMED_CONTRACT_STAT);
    }

    public static void ClearConsumedConsecutiveContractId(SimGameState simGame) {
      if (simGame != null && simGame.CompanyStats.ContainsStatistic(CONSUMED_CONTRACT_STAT)) {
        simGame.CompanyStats.RemoveStatistic(CONSUMED_CONTRACT_STAT);
      }
    }

    public static void SetExpectedConsecutiveContractId(SimGameState simGame, string contractId) {
      if (simGame == null || string.IsNullOrEmpty(contractId)) return;
      if (simGame.CompanyStats.ContainsStatistic(EXPECTED_CONTRACT_STAT)) {
        simGame.CompanyStats.Set<string>(EXPECTED_CONTRACT_STAT, contractId);
      } else {
        simGame.CompanyStats.AddStatistic<string>(EXPECTED_CONTRACT_STAT, contractId);
      }
    }

    public static string GetExpectedConsecutiveContractId(SimGameState simGame) {
      if (simGame == null || !simGame.CompanyStats.ContainsStatistic(EXPECTED_CONTRACT_STAT)) return null;
      return simGame.CompanyStats.GetValue<string>(EXPECTED_CONTRACT_STAT);
    }

    public static void ClearExpectedConsecutiveContractId(SimGameState simGame) {
      if (simGame != null && simGame.CompanyStats.ContainsStatistic(EXPECTED_CONTRACT_STAT)) {
        simGame.CompanyStats.RemoveStatistic(EXPECTED_CONTRACT_STAT);
      }
    }

    public static bool HasConsecutiveDropTag(SimGameState simGame) {
      return simGame != null && simGame.CompanyTags != null && simGame.CompanyTags.Contains(CONSECUTIVE_DROP_TAG);
    }

    public static bool IsConsecutiveDropContract(SimGameState simGame, Contract contract) {
      if (contract != null && contract.GetExtraField<bool>(IMMEDIATE_CONSECUTIVE_DROP_FIELD, false)) return true;
      return HasConsecutiveDropTag(simGame);
    }

    public static bool HasCarryOverLanceStateSetting(Contract contract) {
      return contract != null && contract.GetExtraField<bool>(CARRY_OVER_LANCE_STATE_FIELD, false);
    }

    public static void ClearConsecutiveDropTag(SimGameState simGame) {
      if (HasConsecutiveDropTag(simGame)) {
        simGame.CompanyTags.Remove(CONSECUTIVE_DROP_TAG);
        Main.LogDebug($"[LastLancePersistence] Cleared '{CONSECUTIVE_DROP_TAG}' tag.");
      }
    }

    private static float GetLocationFrontArmor(Mech mech, ChassisLocations loc) {
      switch (loc) {
        case ChassisLocations.Head: return mech.HeadArmor;
        case ChassisLocations.CenterTorso: return mech.CenterTorsoFrontArmor;
        case ChassisLocations.LeftTorso: return mech.LeftTorsoFrontArmor;
        case ChassisLocations.RightTorso: return mech.RightTorsoFrontArmor;
        case ChassisLocations.LeftArm: return mech.LeftArmArmor;
        case ChassisLocations.RightArm: return mech.RightArmArmor;
        case ChassisLocations.LeftLeg: return mech.LeftLegArmor;
        case ChassisLocations.RightLeg: return mech.RightLegArmor;
        default: return 0f;
      }
    }

    private static float GetLocationRearArmor(Mech mech, ChassisLocations loc) {
      switch (loc) {
        case ChassisLocations.CenterTorso: return mech.CenterTorsoRearArmor;
        case ChassisLocations.LeftTorso: return mech.LeftTorsoRearArmor;
        case ChassisLocations.RightTorso: return mech.RightTorsoRearArmor;
        default: return -1f;
      }
    }
  }
}
