using BattleTech;

namespace MissionControl.AI {
  public class UnitCanPatrolRouteNode : LeafBehaviorNode {
    public UnitCanPatrolRouteNode(string name, BehaviorTree tree, AbstractActor unit) : base(name, tree, unit) { }

    public override BehaviorTreeResults Tick() {
      if (unit == null || tree == null || unit.lance == null) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      BehaviorVariableValue routeGuidVal = tree.GetBehaviorVariableValue(BehaviorVariableName.String_RouteGUID);
      if (routeGuidVal == null || string.IsNullOrEmpty(routeGuidVal.StringVal)) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      RouteGameLogic route = RoutingUtil.FindRouteByGUID(tree, routeGuidVal.StringVal);
      if (route == null || route.routePointList == null || route.routePointList.Length == 0) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      if (route.routeTransitType == RouteTransitType.PingPong && route.routePointList.Length < 2) {
        return new BehaviorTreeResults(BehaviorNodeState.Failure);
      }

      // Guard against an out-of-range waypoint cursor before MoveAlongRouteNode indexes routePointList.
      BehaviorVariableValue targetPointVal = tree.GetBehaviorVariableValue(BehaviorVariableName.Int_RouteTargetPoint);
      if (targetPointVal != null) {
        int idx = targetPointVal.IntVal;
        if (idx < 0 || idx >= route.routePointList.Length) {
          bool forward = tree.GetBehaviorVariableValue(BehaviorVariableName.Bool_RouteFollowingForward)?.BoolVal ?? true;
          int clamped = forward ? 0 : route.routePointList.Length - 1;
          tree.unitBehaviorVariables.SetVariable(BehaviorVariableName.Int_RouteTargetPoint, new BehaviorVariableValue(clamped));
        }
      }

      return new BehaviorTreeResults(BehaviorNodeState.Success);
    }
  }
}
