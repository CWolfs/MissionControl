using Harmony;

using BattleTech;

using MissionControl.AI;

/*
  This patch builds custom Mission Control behaviour trees (including on save/load and story
  contracts) and hooks optional custom behaviour branches into vanilla trees such as CoreAITree.
*/
namespace MissionControl.Patches {
  [HarmonyPatch(typeof(BehaviorTree), "InitRootNode")]
  public class BehaviourTreeInitRootNodePatch {
    public static void Postfix(BehaviorTree __instance, AbstractActor ___unit, BehaviorTreeIDEnum ___behaviorTreeIDEnum) {
      if (___unit == null || ___behaviorTreeIDEnum == BehaviorTreeIDEnum.DoNothingTree) return;

      // Always build registered custom MC behaviour trees regardless of CurrentContract / AllowMissionControl
      // so mid-mission combat save/load and DeadClaim/story contracts never receive a null RootNode.
      if (CustomBehaviourTreeRegistry.IsCustomBehaviourTree(___behaviorTreeIDEnum)) {
        Main.LogDebug($"[BehaviourTreeInitRootNodePatch Postfix] Building custom behaviour tree '{CustomBehaviourTreeRegistry.GetDisplayName(___behaviorTreeIDEnum)}' for unit '{___unit.DisplayName}'");
        CustomBehaviourTreeRegistry.BuildCustomBehaviourTree(__instance, ___behaviorTreeIDEnum, ___unit);
      }

      if (MissionControl.Instance.CurrentContract != null && MissionControl.Instance.AllowMissionControl()) {
        Main.LogDebug($"[BehaviourTreeInitRootNodePatch Postfix] Patching InitRootNode for unit '{___unit.DisplayName}' with behaviour tree id '{CustomBehaviourTreeRegistry.GetDisplayName(___behaviorTreeIDEnum)}'");
        Init(__instance, ___unit, ___behaviorTreeIDEnum);
      }
    }

    public static void Init(BehaviorTree behaviourTree, AbstractActor unit, BehaviorTreeIDEnum behaviourTreeType) {
      AiManager aiManager = AiManager.Instance;
      if (!(unit is Turret)) {
        aiManager.LoadCustomBehaviourSequences(behaviourTree, behaviourTreeType, unit);
      }
    }
  }
}