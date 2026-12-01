using System.Collections.Generic;
using System.Reflection;

using BattleTech;
using BattleTech.UI;

using FogOfWar;

using Harmony;

using HBS;

using UnityEngine;

namespace MissionControl.Result {
  public static class TeamRelationshipRefreshHelper {
    private static readonly FieldInfo AuraOwnerIsAllyField = AccessTools.Field(typeof(CombatAuraReticle), "ownerIsAlly");
    private static readonly FieldInfo IconTrackerIconField = AccessTools.Field(typeof(CombatHUDIconTracker), "Icon");
    private static readonly FieldInfo PhaseTrackIconTrackersField = AccessTools.Field(typeof(CombatHUDPhaseTrack), "IconTrackers");
    private static readonly FieldInfo PhaseIconHostileAllField = AccessTools.Field(typeof(UILookAndColorConstants), "PhaseIconHostileAll");
    private static readonly FieldInfo PhaseIconEnemyField = AccessTools.Field(typeof(UILookAndColorConstants), "PhaseIconEnemy");
    private static readonly FieldInfo PhaseIconNeutralField = AccessTools.Field(typeof(UILookAndColorConstants), "PhaseIconNeutral");
    private static readonly FieldInfo PhaseIconAllyField = AccessTools.Field(typeof(UILookAndColorConstants), "PhaseIconAlly");
    private static readonly FieldInfo PhaseIconPlayerField = AccessTools.Field(typeof(UILookAndColorConstants), "PhaseIconPlayer");
    private static PropertyInfo VectorGraphicsProperty;

    public static void RefreshAfterRelationshipChange(CombatGameState combat) {
      if (combat == null || combat.Teams == null || combat.HostilityMatrix == null) return;

      RebuildAllianceVisibilityCaches(combat);

      List<ICombatant> allLivingCombatants = combat.GetAllLivingCombatants();

      // 1. Rebuild per-actor, per-team, and alliance visibility caches with the new hostility matrix
      if (combat.AllActors != null) {
        for (int i = 0; i < combat.AllActors.Count; i++) {
          AbstractActor actor = combat.AllActors[i];
          if (actor != null && !actor.IsDead) {
            actor.VisibilityCache?.RebuildCache(allLivingCombatants);
          }
        }
      }

      HashSet<SharedVisibilityCache> allianceRoots = new HashSet<SharedVisibilityCache>();
      for (int i = 0; i < combat.Teams.Count; i++) {
        Team team = combat.Teams[i];
        if (team?.VisibilityCache == null) continue;
        team.VisibilityCache.RebuildCache(allLivingCombatants);
        if (team.VisibilityCache.ParentCache != null) {
          allianceRoots.Add(team.VisibilityCache.ParentCache);
        }
      }

      foreach (SharedVisibilityCache allianceRoot in allianceRoots) {
        allianceRoot.RebuildCache(allLivingCombatants);
      }

      // 2. Refresh 3D actor visibility/blips and floating HUD friend/foe colours
      if (combat.AllActors != null) {
        for (int i = 0; i < combat.AllActors.Count; i++) {
          AbstractActor actor = combat.AllActors[i];
          if (actor == null || actor.IsDead) continue;

          VisibilityLevel newLevel = (actor.TeamId == combat.LocalPlayerTeamGuid || combat.HostilityMatrix.IsLocalPlayerFriendly(actor.TeamId))
            ? VisibilityLevel.LOSFull
            : (combat.LocalPlayerTeam != null ? combat.LocalPlayerTeam.VisibilityToTarget(actor) : VisibilityLevel.None);

          actor.OnPlayerVisibilityChanged(newLevel);
          if (actor.GameRep != null && actor.team != null) {
            // Updates MechEdgeSelection _SelectedID on both the 3D outline and sensor blips (BlipObjectIdentified/BlipObjectUnknown)
            actor.GameRep.SetHighlightColor(combat, actor.team);
          }
          combat.MessageCenter?.PublishMessage(new PlayerVisibilityChangedMessage(actor.GUID));
          combat.MessageCenter?.PublishMessage(new CombatantSwitchedTeams(actor.GUID, actor.TeamId));
        }
      }

      List<ICombatant> miscCombatants = combat.GetAllMiscCombatants();
      if (miscCombatants != null) {
        for (int i = 0; i < miscCombatants.Count; i++) {
          ICombatant misc = miscCombatants[i];
          if (misc != null && !misc.IsDead) {
            if (misc is BattleTech.Building building && building.GameRep != null && building.team != null) {
              building.GameRep.SetHighlightColor(combat, building.team);
            }
            combat.MessageCenter?.PublishMessage(new PlayerVisibilityChangedMessage(misc.GUID));
          }
        }
      }

      // 3. Refresh initiative phase track icon shapes & colours
      RefreshPhaseTrackIcons(combat);

      // 4. Refresh any active aura reticles' ally flags
      RefreshAuraReticles(combat);

      // 5. Rebuild Fog of War so newly-allied teams share vision and newly-hostile teams stop
      FogOfWarView fowView = LazySingletonBehavior<FogOfWarView>.Instance;
      fowView?.FowSystem?.Rebuild();
    }

    public static bool HasActiveRelationshipOverrides() {
      string enableAll = MissionControl.Instance.GetGameLogicData(SetAllTeamsRelationshipResult.ENABLE_ALL_TEAMS_RELATIONSHIP);
      if (enableAll == "true") return true;

      string counterStr = MissionControl.Instance.GetGameLogicData(SetRelationshipResult.RELATIONSHIP_COUNTER);
      return int.TryParse(counterStr, out int counter) && counter > 0;
    }

    private static void RebuildAllianceVisibilityCaches(CombatGameState combat) {
      List<Team> orderedTeams = new List<Team>(combat.Teams.Count);
      if (combat.LocalPlayerTeam != null) {
        orderedTeams.Add(combat.LocalPlayerTeam);
      }
      for (int i = 0; i < combat.Teams.Count; i++) {
        Team team = combat.Teams[i];
        if (team != null && team != combat.LocalPlayerTeam) {
          orderedTeams.Add(team);
        }
      }

      // Detach every team cache from its previous alliance root
      for (int i = 0; i < orderedTeams.Count; i++) {
        Team team = orderedTeams[i];
        if (team.VisibilityCache == null) continue;
        SharedVisibilityCache oldParent = team.VisibilityCache.ParentCache;
        if (oldParent != null) {
          oldParent.RemoveChildCache(team.VisibilityCache);
          team.VisibilityCache.ParentCache = null;
        }
      }

      // Re-group friendly teams into shared alliance roots (LocalPlayerTeam first so its root carries LocalPlayerTeamGuid)
      for (int i = 0; i < orderedTeams.Count; i++) {
        Team team = orderedTeams[i];
        if (team.VisibilityCache == null) continue;

        SharedVisibilityCache allianceRoot = null;
        for (int j = 0; j < i; j++) {
          Team earlier = orderedTeams[j];
          if (earlier.VisibilityCache?.ParentCache != null && earlier.IsFriendly(team) && team.IsFriendly(earlier)) {
            allianceRoot = earlier.VisibilityCache.ParentCache;
            break;
          }
        }

        if (allianceRoot == null) {
          allianceRoot = new SharedVisibilityCache(combat, team);
        }

        team.VisibilityCache.ParentCache = allianceRoot;
        allianceRoot.AddChildCache(team.VisibilityCache);
      }
    }

    private static void RefreshPhaseTrackIcons(CombatGameState combat) {
      UIManager uiManager = LazySingletonBehavior<UIManager>.Instance;
      if (uiManager == null || uiManager.UILookAndColorConstants == null) return;

      // Prefer CombatHUDPhaseTrack.IconTrackers so hidden/unspotted trackers also get updated icon shapes
      IList<CombatHUDIconTracker> trackers = null;
      CombatHUDPhaseTrack phaseTrack = UnityEngine.Object.FindObjectOfType<CombatHUDPhaseTrack>();
      if (phaseTrack != null && PhaseTrackIconTrackersField != null) {
        trackers = PhaseTrackIconTrackersField.GetValue(phaseTrack) as List<CombatHUDIconTracker>;
      }
      if (trackers == null) {
        trackers = UnityEngine.Object.FindObjectsOfType<CombatHUDIconTracker>();
      }
      if (trackers == null) return;

      HostilityMatrix hostilityMatrix = combat.HostilityMatrix;
      UILookAndColorConstants constants = uiManager.UILookAndColorConstants;

      for (int i = 0; i < trackers.Count; i++) {
        CombatHUDIconTracker tracker = trackers[i];
        if (tracker == null || tracker.Actor == null || tracker.Actor.team == null) continue;

        object iconObj = IconTrackerIconField?.GetValue(tracker);
        if (iconObj != null) {
          if (VectorGraphicsProperty == null) {
            VectorGraphicsProperty = AccessTools.Property(iconObj.GetType(), "vectorGraphics");
          }

          Team actorTeam = tracker.Actor.team;
          FieldInfo targetAssetField;
          if (hostilityMatrix.IsTeamHostileToAll(actorTeam)) {
            targetAssetField = PhaseIconHostileAllField;
          } else if (hostilityMatrix.IsLocalPlayerEnemy(actorTeam)) {
            targetAssetField = PhaseIconEnemyField;
          } else if (hostilityMatrix.IsLocalPlayerNeutral(actorTeam)) {
            targetAssetField = PhaseIconNeutralField;
          } else if (actorTeam.GUID == combat.LocalPlayerTeamGuid) {
            targetAssetField = PhaseIconPlayerField;
          } else if (hostilityMatrix.IsLocalPlayerFriendly(actorTeam)) {
            targetAssetField = PhaseIconAllyField;
          } else {
            targetAssetField = PhaseIconPlayerField;
          }

          object svgAsset = targetAssetField?.GetValue(constants);
          if (VectorGraphicsProperty != null && svgAsset != null) {
            VectorGraphicsProperty.SetValue(iconObj, svgAsset, null);
          }
        }

        tracker.RefreshColor();
      }
    }

    private static void RefreshAuraReticles(CombatGameState combat) {
      if (AuraOwnerIsAllyField == null || combat.LocalPlayerTeam == null) return;

      CombatAuraReticle[] reticles = UnityEngine.Object.FindObjectsOfType<CombatAuraReticle>();
      if (reticles == null) return;

      for (int i = 0; i < reticles.Length; i++) {
        CombatAuraReticle reticle = reticles[i];
        if (reticle == null || reticle.owner == null || reticle.owner.team == null) continue;
        bool isAlly = reticle.owner.team.IsFriendly(combat.LocalPlayerTeam);
        AuraOwnerIsAllyField.SetValue(reticle, isAlly);
      }
    }
  }
}
