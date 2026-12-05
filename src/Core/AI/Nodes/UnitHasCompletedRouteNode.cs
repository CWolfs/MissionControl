using BattleTech;

namespace MissionControl.AI {
  public class UnitHasCompletedRouteNode : LeafBehaviorNode {
    public UnitHasCompletedRouteNode(string name, BehaviorTree tree, AbstractActor unit) : base(name, tree, unit) { }

    public override BehaviorTreeResults Tick() {
      // Read strictly from this unit's local scope so one unit completing its route transitions
      // immediately without waiting for or pulling the rest of its lance.
      BehaviorVariableValue completed = tree?.unitBehaviorVariables?.GetVariable(BehaviorVariableName.Bool_RouteCompleted);
      bool isCompleted = completed != null && completed.BoolVal;
      return BehaviorTreeResults.BehaviorTreeResultsFromBoolean(isCompleted);
    }
  }
}
