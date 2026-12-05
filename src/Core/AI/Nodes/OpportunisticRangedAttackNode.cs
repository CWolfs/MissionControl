using BattleTech;

namespace MissionControl.AI {
  /*
    Calls vanilla AttackEvaluator.MakeAttackOrder (preserving CleverGirl, CAC, CBTBE and other
    attack-evaluator patches), but suppresses movement-producing attacks (Melee / DFA) while the
    unit is still marching along its route so it does not detour, jump off-route, or throw
    NullReferenceException inside Mech.FindBestPositionToMeleeFrom when blocked with unbuilt
    melee/jump grids.
  */
  public class OpportunisticRangedAttackNode : LeafBehaviorNode {
    public OpportunisticRangedAttackNode(string name, BehaviorTree tree, AbstractActor unit) : base(name, tree, unit) { }

    public override BehaviorTreeResults Tick() {
      if (unit == null || tree == null) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      BehaviorVariableValue previousDfaThreshold = tree.unitBehaviorVariables.GetVariable(BehaviorVariableName.Float_ExistingTargetDamageForDFAAttack);
      BehaviorTreeResults result;
      try {
        // Suppress DFA evaluation cleanly (MaxDamageLevel is in [0, 1], so 999f prevents DFA).
        // Passing isStationary: false suppresses Melee evaluation cleanly at AttackEvaluator's gate
        // so Melee/DFA never beat out ranged fire or touch unbuilt melee/jump pathing grids.
        tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Float_ExistingTargetDamageForDFAAttack, new BehaviorVariableValue(999f));
        result = AttackEvaluator.MakeAttackOrder(unit, false);
      } finally {
        if (previousDfaThreshold != null) {
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Float_ExistingTargetDamageForDFAAttack, previousDfaThreshold);
        } else {
          tree.unitBehaviorVariables.RemoveVariable(BehaviorVariableName.Float_ExistingTargetDamageForDFAAttack);
        }
      }

      if (result == null || result.nodeState != BehaviorNodeState.Success) {
        return result ?? new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      if (result.orderInfo is AttackOrderInfo attackOrder && (attackOrder.IsMelee || attackOrder.IsDeathFromAbove)) {
        Main.LogDebug($"[OpportunisticRangedAttackNode] Rejecting movement attack (Melee={attackOrder.IsMelee}, DFA={attackOrder.IsDeathFromAbove}) for marching unit '{unit.DisplayName}'");
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      return result;
    }
  }
}
