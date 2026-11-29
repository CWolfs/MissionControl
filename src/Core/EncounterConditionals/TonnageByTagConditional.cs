using System;
using System.Collections.Generic;
using System.Linq;

using BattleTech;
using BattleTech.Framework;

using HBS.Collections;

using MissionControl.Data;

namespace MissionControl.Conditional {
  public class TonnageByTagConditional : DesignConditional {
    public string[] Tags { get; set; } = Array.Empty<string>();
    public TonnageOperation Operation { get; set; } = TonnageOperation.GreaterThanOrEqualTo;
    public float TonnageValue { get; set; } = 0f;
    public bool OnlyAliveUnits { get; set; } = true;

    public override bool Evaluate(MessageCenterMessage message, string responseName) {
      base.Evaluate(message, responseName);

      // Vanilla ObjectiveGameLogic.GetTaggedCombatants / ItemRegistryQuery compares encounter tags case-sensitively.
      string[] validTags = Tags?
        .Select(t => t?.Trim())
        .Where(t => !string.IsNullOrEmpty(t))
        .Distinct(StringComparer.Ordinal)
        .ToArray() ?? Array.Empty<string>();
      if (validTags.Length == 0) {
        Main.Logger.LogWarning($"[TonnageByTagConditional] No valid tags provided. Returning false. '{responseName}'");
        return false;
      }

      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      if (combatState == null) {
        Main.Logger.LogError($"[TonnageByTagConditional] Combat state is unavailable. '{responseName}'");
        return false;
      }

      Main.LogDebug($"[TonnageByTagConditional] Evaluating Tags '{string.Join(",", validTags)}' Operation '{Operation}' TonnageValue '{TonnageValue}' OnlyAliveUnits '{OnlyAliveUnits}'");

      List<ICombatant> taggedCombatants = ObjectiveGameLogic.GetTaggedCombatants(combatState, new TagSet(validTags));
      float totalTonnage = 0f;
      int unitCount = 0;

      for (int i = 0; i < taggedCombatants.Count; i++) {
        if (taggedCombatants[i] is not AbstractActor actor) continue;

        // Validate actor type and definition/chassis before reading actor.IsDead
        // (Vehicle.IsDead dereferences VehicleDef.Chassis when the pilot is alive).
        if (!TryGetActorTonnage(actor, out float tonnage)) continue;
        if (OnlyAliveUnits && actor.IsDead) continue;

        totalTonnage += tonnage;
        unitCount++;
      }

      Main.LogDebug($"[TonnageByTagConditional] Matched {unitCount} unit(s), total tonnage: {totalTonnage}");

      switch (Operation) {
        case TonnageOperation.GreaterThanOrEqualTo:
          return totalTonnage >= TonnageValue;
        case TonnageOperation.LessThanOrEqualTo:
          return totalTonnage <= TonnageValue;
        default:
          Main.Logger.LogError($"[TonnageByTagConditional] Unsupported operation: {Operation}");
          return false;
      }
    }

    private static bool TryGetActorTonnage(AbstractActor actor, out float tonnage) {
      if (actor is Mech mech && mech.MechDef?.Chassis != null) {
        tonnage = mech.MechDef.Chassis.Tonnage;
        return true;
      }
      if (actor is Vehicle vehicle && vehicle.VehicleDef?.Chassis != null) {
        tonnage = vehicle.VehicleDef.Chassis.Tonnage;
        return true;
      }
      if (actor is Turret turret && turret.TurretDef?.Chassis != null) {
        tonnage = turret.TurretDef.Chassis.Tonnage;
        return true;
      }
      // Buildings have no BuildingDef tonnage and are skipped.
      tonnage = 0f;
      return false;
    }
  }
}
