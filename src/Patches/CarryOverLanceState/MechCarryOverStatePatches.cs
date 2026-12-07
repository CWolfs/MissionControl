using Harmony;

using BattleTech;

using MissionControl.EncounterNodes.CombatStates;

namespace MissionControl.Patches {
  [HarmonyPatch(typeof(UnitSpawnPointGameLogic), "initializeActor")]
  public static class UnitSpawnPointInitializeActorCarryOverPatch {
    public static void Prefix(UnitSpawnPointGameLogic __instance, AbstractActor actor, Team team, ref string __state) {
      __state = null;
      if (actor == null || team == null) return;

      CombatGameState combat = __instance?.Combat;
      if (combat == null || combat.IsLoadingFromSave || combat.LocalPlayerTeam == null) return;

      if (team.GUID == combat.LocalPlayerTeam.GUID || team.LocalPlayerControlsTeam) {
        __state = actor.GUID;
        CarryOverLanceStateGameLogic.BeginLocalPlayerActorInit(__state);
      }
    }

    public static void Postfix(string __state) {
      if (!string.IsNullOrEmpty(__state)) {
        CarryOverLanceStateGameLogic.EndLocalPlayerActorInit(__state);
      }
    }
  }

  [HarmonyPatch(typeof(Mech), "InitStats")]
  public static class MechInitStatsCarryOverPatch {
    public static void Postfix(Mech __instance) {
      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver == null) return;

      carryOver.ApplyStatsToMech(__instance);
    }
  }

  [HarmonyPatch(typeof(Vehicle), "InitStats")]
  public static class VehicleInitStatsCarryOverPatch {
    public static void Postfix(Vehicle __instance) {
      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver == null) return;

      carryOver.ApplyStatsToVehicle(__instance);
    }
  }

  [HarmonyPatch(typeof(MechComponent), "ApplyPassiveEffectToTarget")]
  public static class MechComponentApplyPassiveEffectCarryOverPatch {
    public static bool Prefix(MechComponent __instance, ref ComponentDamageLevel? __state) {
      __state = null;
      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver == null || __instance == null) return true;

      if (!(__instance.parent is Mech mech) || !carryOver.IsMechCarriedOver(mech)) return true;

      // Only intervene on components whose DamageLevel was actually modified by CarryOverLanceState,
      // leaving all BTA/RT quirks, engine effects, and unchanged components completely untouched.
      if (!carryOver.WasComponentModifiedByCarryOver(__instance)) return true;

      // Enforce live combat DamageLevel rather than potentially stale ActiveMechs baseComponentRef.DamageLevel.
      if (__instance.DamageLevel != ComponentDamageLevel.Functional) {
        return false;
      }

      if (__instance.baseComponentRef != null && __instance.baseComponentRef.DamageLevel != ComponentDamageLevel.Functional) {
        __state = __instance.baseComponentRef.DamageLevel;
        __instance.baseComponentRef.DamageLevel = ComponentDamageLevel.Functional;
      }

      return true;
    }

    public static void Postfix(MechComponent __instance, ComponentDamageLevel? __state) {
      if (__state.HasValue && __instance?.baseComponentRef != null) {
        __instance.baseComponentRef.DamageLevel = __state.Value;
      }
    }
  }

  [HarmonyPatch(typeof(Mech), "InitGameRep")]
  public static class MechInitGameRepCarryOverPatch {
    public static void Prefix(Mech __instance, ref string __state) {
      __state = null;
      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver != null && carryOver.IsMechCarriedOver(__instance)) {
        __state = __instance.GUID;
        CarryOverLanceStateGameLogic.BeginCarryOverInitGameRep(__state);
      }
    }

    public static void Postfix(Mech __instance, string __state) {
      if (!string.IsNullOrEmpty(__state)) {
        CarryOverLanceStateGameLogic.EndCarryOverInitGameRep(__state);
      }

      CarryOverLanceStateGameLogic carryOver = MissionControl.Instance.ActiveCarryOverLanceState;
      if (carryOver == null || !carryOver.IsMechCarriedOver(__instance)) return;

      carryOver.ApplyVisualsOnInitGameRep(__instance);
    }
  }

  [HarmonyPatch(typeof(MechRepresentation), "CollapseLocation")]
  public static class MechRepresentationCollapseLocationCarryOverPatch {
    public static void Prefix(MechRepresentation __instance, ref bool loading) {
      // During initial spawn of a carried-over mech, force loading=true so SetupDamageStates
      // does not call MechDestructibleObject.Collapse() (which explodes/unparents rigidbodies
      // before MechDestructibleObject.Start() has run).
      if (!loading && __instance?.parentMech != null && CarryOverLanceStateGameLogic.IsInInitGameRepForMech(__instance.parentMech)) {
        loading = true;
      }
    }
  }

  [HarmonyPatch(typeof(MechDestructibleObject), "Start")]
  public static class MechDestructibleObjectStartCarryOverPatch {
    public static void Postfix(MechDestructibleObject __instance) {
      // MechDestructibleObject.Start() calls GatherRigidbodies(), which unconditionally disables destroyedObj.
      // Re-apply CollapseSwap(true) immediately if this destructible belongs to an already-destroyed location.
      CarryOverLanceStateGameLogic.ReconcileSingleDestructibleAfterStart(__instance);
    }
  }

  [HarmonyPatch(typeof(PilotableActorRepresentation), "OnPlayerVisibilityChanged")]
  public static class PilotableActorRepresentationVisibilityCarryOverPatch {
    public static void Postfix(PilotableActorRepresentation __instance) {
      if (__instance is MechRepresentation mechRep && mechRep.parentMech != null) {
        CarryOverLanceStateGameLogic.EnforceDestroyedAttachmentsHidden(mechRep.parentMech);
      }
    }
  }

  [HarmonyPatch(typeof(MechRepresentation), "ToggleHeadlights")]
  public static class MechRepresentationToggleHeadlightsCarryOverPatch {
    public static void Postfix(MechRepresentation __instance, bool headlightsActive) {
      if (headlightsActive && __instance?.parentMech != null) {
        CarryOverLanceStateGameLogic.EnforceDestroyedHeadlightsHidden(__instance.parentMech);
      }
    }
  }

  [HarmonyPatch(typeof(JumpjetRepresentation), "OnPlayerVisibilityChanged")]
  public static class JumpjetRepresentationVisibilityCarryOverPatch {
    public static void Prefix(JumpjetRepresentation __instance, ref VisibilityLevel newLevel) {
      if (newLevel != VisibilityLevel.None && CarryOverLanceStateGameLogic.IsJumpjetOnDestroyedLocation(__instance)) {
        newLevel = VisibilityLevel.None;
      }
    }
  }

  [HarmonyPatch(typeof(JumpjetRepresentation), "SetState")]
  public static class JumpjetRepresentationSetStateCarryOverPatch {
    public static void Prefix(JumpjetRepresentation __instance, ref JumpjetRepresentation.JumpjetState newState) {
      if (newState != JumpjetRepresentation.JumpjetState.Landed && CarryOverLanceStateGameLogic.IsJumpjetOnDestroyedLocation(__instance)) {
        newState = JumpjetRepresentation.JumpjetState.Landed;
      }
    }
  }
}
