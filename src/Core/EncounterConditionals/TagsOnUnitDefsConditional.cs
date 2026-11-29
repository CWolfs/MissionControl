using System;
using System.Collections.Generic;
using System.Linq;

using BattleTech;
using BattleTech.Framework;

using HBS.Collections;

using MissionControl.Data;

namespace MissionControl.Conditional {
  public class TagsOnUnitDefsConditional : DesignConditional {
    public UnitDefTagsTargetType TargetType { get; set; } = UnitDefTagsTargetType.Tags;
    public string LanceSpawnerGuid { get; set; } = "";
    public string[] Tags { get; set; } = Array.Empty<string>();
    public bool OnlyAliveUnits { get; set; } = true;
    public TagMatchMode MatchMode { get; set; } = TagMatchMode.All;
    public bool RequireAllUnitsToMatch { get; set; } = false;
    public string[] UnitDefTags { get; set; } = Array.Empty<string>();

    public override bool Evaluate(MessageCenterMessage message, string responseName) {
      base.Evaluate(message, responseName);

      string[] requiredDefTags = SanitiseTags(UnitDefTags, StringComparer.OrdinalIgnoreCase);
      if (requiredDefTags.Length == 0) {
        Main.Logger.LogWarning($"[TagsOnUnitDefsConditional] No valid UnitDefTags provided. Returning false. '{responseName}'");
        return false;
      }

      CombatGameState combatState = UnityGameInstance.BattleTechGame?.Combat;
      if (combatState == null) {
        Main.Logger.LogError($"[TagsOnUnitDefsConditional] Combat state is unavailable. '{responseName}'");
        return false;
      }

      List<AbstractActor> targetActors = ResolveTargetActors(combatState, responseName);
      if (targetActors.Count == 0) {
        Main.LogDebug($"[TagsOnUnitDefsConditional] No matching units found for TargetType '{TargetType}'. Returning false.");
        return false;
      }

      Main.LogDebug($"[TagsOnUnitDefsConditional] Evaluating {targetActors.Count} unit(s) with MatchMode '{MatchMode}', RequireAllUnitsToMatch '{RequireAllUnitsToMatch}', UnitDefTags '{string.Join(",", requiredDefTags)}'");

      if (RequireAllUnitsToMatch) {
        for (int i = 0; i < targetActors.Count; i++) {
          if (!ActorMatchesDefTags(targetActors[i], requiredDefTags)) {
            return false;
          }
        }
        return true;
      }

      for (int i = 0; i < targetActors.Count; i++) {
        if (ActorMatchesDefTags(targetActors[i], requiredDefTags)) {
          return true;
        }
      }

      return false;
    }

    private List<AbstractActor> ResolveTargetActors(CombatGameState combatState, string responseName) {
      List<AbstractActor> actors = new List<AbstractActor>();

      switch (TargetType) {
        case UnitDefTagsTargetType.LanceSpawner: {
          string spawnerGuid = LanceSpawnerGuid?.Trim();
          if (string.IsNullOrEmpty(spawnerGuid)) {
            Main.Logger.LogWarning($"[TagsOnUnitDefsConditional] LanceSpawnerGuid is empty. '{responseName}'");
            return actors;
          }

          LanceSpawnerGameLogic spawner = combatState.ItemRegistry?.GetItemByGUID<LanceSpawnerGameLogic>(spawnerGuid);
          string resolvedSpawnerLanceGuid = spawner?.LanceGuid;
          string expectedLanceGuid = LanceSpawnerGameLogic.GetLanceGuid(spawnerGuid);

          foreach (AbstractActor actor in combatState.AllActors) {
            if (!HasValidUnitDef(actor)) continue;
            if (OnlyAliveUnits && actor.IsDead) continue;

            string actorLanceId = !string.IsNullOrEmpty(actor.LanceId) ? actor.LanceId : actor.lance?.GUID;
            if (string.IsNullOrEmpty(actorLanceId)) continue;

            if ((!string.IsNullOrEmpty(resolvedSpawnerLanceGuid) && string.Equals(actorLanceId, resolvedSpawnerLanceGuid, StringComparison.Ordinal)) ||
                string.Equals(actorLanceId, expectedLanceGuid, StringComparison.Ordinal) ||
                string.Equals(actorLanceId, spawnerGuid, StringComparison.Ordinal)) {
              actors.Add(actor);
            }
          }
          break;
        }

        case UnitDefTagsTargetType.Tags: {
          // Vanilla ObjectiveGameLogic.GetTaggedCombatants / ItemRegistryQuery compares encounter tags case-sensitively.
          string[] encounterTags = SanitiseTags(Tags, StringComparer.Ordinal);
          if (encounterTags.Length == 0) {
            Main.Logger.LogWarning($"[TagsOnUnitDefsConditional] No valid encounter Tags provided. '{responseName}'");
            return actors;
          }

          List<ICombatant> combatants = ObjectiveGameLogic.GetTaggedCombatants(combatState, new TagSet(encounterTags));
          for (int i = 0; i < combatants.Count; i++) {
            if (combatants[i] is not AbstractActor actor) continue;
            if (!HasValidUnitDef(actor)) continue;
            if (OnlyAliveUnits && actor.IsDead) continue;
            actors.Add(actor);
          }
          break;
        }

        default:
          Main.Logger.LogError($"[TagsOnUnitDefsConditional] Unsupported TargetType '{TargetType}'. '{responseName}'");
          break;
      }

      return actors;
    }

    private static bool HasValidUnitDef(AbstractActor actor) {
      if (actor == null) return false;
      if (actor is Mech mech) return mech.MechDef != null;
      if (actor is Vehicle vehicle) return vehicle.VehicleDef?.Chassis != null;
      if (actor is Turret turret) return turret.TurretDef != null;
      return false;
    }

    private bool ActorMatchesDefTags(AbstractActor actor, string[] requiredDefTags) {
      if (!HasValidUnitDef(actor)) return false;

      TagSet unitDefTags = actor.GetStaticUnitTags();
      if (unitDefTags == null || unitDefTags.Count == 0) return false;

      switch (MatchMode) {
        case TagMatchMode.All:
          for (int i = 0; i < requiredDefTags.Length; i++) {
            if (!ContainsTagIgnoreCase(unitDefTags, requiredDefTags[i])) return false;
          }
          return true;

        case TagMatchMode.Any:
          for (int i = 0; i < requiredDefTags.Length; i++) {
            if (ContainsTagIgnoreCase(unitDefTags, requiredDefTags[i])) return true;
          }
          return false;

        default:
          Main.Logger.LogError($"[TagsOnUnitDefsConditional] Unsupported MatchMode '{MatchMode}'.");
          return false;
      }
    }

    private static bool ContainsTagIgnoreCase(TagSet tagSet, string requiredTag) {
      // Vanilla TagSet uses default HashSet<string> initially and StringComparer.OrdinalIgnoreCase after rebuild;
      // compare explicitly so unit def tag matching is consistently case-insensitive.
      foreach (string tag in tagSet) {
        if (string.Equals(tag, requiredTag, StringComparison.OrdinalIgnoreCase)) {
          return true;
        }
      }
      return false;
    }

    private static string[] SanitiseTags(string[] rawTags, StringComparer comparer) {
      if (rawTags == null || rawTags.Length == 0) return Array.Empty<string>();
      return rawTags
        .Select(t => t?.Trim())
        .Where(t => !string.IsNullOrEmpty(t))
        .Distinct(comparer)
        .ToArray();
    }
  }
}
