
using System.Collections.Generic;
using UnityEngine;

using BattleTech;

using MissionControl.Data;

/**
This result will issue the SetPatrolRoute AIOrder when triggered
*/
namespace MissionControl.Result {
  public class SetAIPatrolRouteResult : EncounterResult {
    public UnitGroupType UnitGroupType { get; set; } = UnitGroupType.Lance;
    public string UnitTypeGUID { get; set; }
    public string RouteGUID { get; set; }
    public bool FollowForward { get; set; } = true;
    public bool ShouldSprint { get; set; } = false;
    public bool StartAtClosestPoint { get; set; } = true;

    public override void Trigger(MessageCenterMessage inMessage, string triggeringName) {
      Main.LogDebug("[SetAIPatrolRouteResult] Triggering");

      // Clear stale unit-local route progress (Bool_RouteCompleted, Int_RouteTargetPoint,
      // Bool_RouteFollowingForward) before applying the new route so re-routed BreakthroughAITree
      // units do not keep a previous unit-local completion flag.
      ClearUnitLocalRouteProgress();

      SetPatrolRouteAIOrder order = ScriptableObject.CreateInstance<SetPatrolRouteAIOrder>();
      order.routeToFollow.EncounterObjectGuid = RouteGUID;
      order.forward = FollowForward;
      order.shouldSprint = ShouldSprint;
      order.startAtClosestPoint = StartAtClosestPoint;

      AiManager.Instance.IssueOrder(UnitGroupType, UnitTypeGUID, order);
    }

    private void ClearUnitLocalRouteProgress() {
      CombatGameState combat = UnityGameInstance.Instance?.Game?.Combat;
      if (combat == null) return;

      switch (UnitGroupType) {
        case UnitGroupType.Team: {
          Team team = combat.ItemRegistry.GetItemByGUID<Team>(UnitTypeGUID);
          if (team?.lances != null) {
            for (int i = 0; i < team.lances.Count; i++) {
              ResetRouteProgressVars(team.lances[i]?.BehaviorVariables);
            }
          }
          if (team?.units != null) {
            for (int i = 0; i < team.units.Count; i++) {
              ResetRouteProgressVars(team.units[i]?.BehaviorTree?.unitBehaviorVariables);
            }
          }
          break;
        }
        case UnitGroupType.Lance: {
          Lance lance = combat.ItemRegistry.GetLanceFromLanceSpawnerGuid(UnitTypeGUID);
          if (lance?.unitGuids != null) {
            for (int i = 0; i < lance.unitGuids.Count; i++) {
              AbstractActor actor = combat.ItemRegistry.GetItemByGUID<AbstractActor>(lance.unitGuids[i]);
              ResetRouteProgressVars(actor?.BehaviorTree?.unitBehaviorVariables);
            }
          }
          break;
        }
        case UnitGroupType.Unit: {
          AbstractActor actor = combat.ItemRegistry.GetItemByGUID<AbstractActor>(UnitTypeGUID);
          BehaviorVariableScope localScope = actor?.BehaviorTree?.unitBehaviorVariables;
          ResetRouteProgressVars(localScope);
          if (actor != null && localScope != null && !string.IsNullOrWhiteSpace(RouteGUID)) {
            RouteGameLogic route = combat.ItemRegistry.GetItemByGUID<RouteGameLogic>(RouteGUID);
            if (route?.routePointList != null && route.routePointList.Length > 0) {
              int startIdx = FollowForward ? 0 : route.routePointList.Length - 1;
              if (StartAtClosestPoint) {
                float bestDist = float.MaxValue;
                for (int i = 0; i < route.routePointList.Length; i++) {
                  float dist = (route.routePointList[i].Position - actor.CurrentPosition).sqrMagnitude;
                  if (dist < bestDist) {
                    bestDist = dist;
                    startIdx = i;
                  }
                }
              }
              localScope.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(startIdx));
            }
          }
          break;
        }
      }
    }

    private static void ResetRouteProgressVars(BehaviorVariableScope scope) {
      if (scope == null) return;

      scope.RemoveVariable(BehaviorVariableName.Bool_RouteCompleted);
      scope.RemoveVariable(BehaviorVariableName.Int_RouteTargetPoint);
      scope.RemoveVariable(BehaviorVariableName.Bool_RouteFollowingForward);
      scope.RemoveVariable(BehaviorVariableName.Bool_RouteStarted);
    }
  }
}
