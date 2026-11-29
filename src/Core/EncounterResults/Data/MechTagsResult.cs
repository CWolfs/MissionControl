using BattleTech;
using BattleTech.Framework;

using Harmony;

using HBS.Collections;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MissionControl.Data;

/**
This result adds or removes one or more tags on Mechs selected by triggering event, region, encounter tags, team, or MechDef ID.
*/
namespace MissionControl.Result {
  public class MechTagsResult : EncounterResult {
    public MechTargetType TargetType { get; set; } = MechTargetType.EncounterTags;
    public EventUnitRole EventUnitRole { get; set; } = EventUnitRole.AffectedUnit;
    public string RegionGuid { get; set; } = "";
    public string Team { get; set; } = "Player1";
    public string[] TargetTags { get; set; } = Array.Empty<string>();
    public string MechDefId { get; set; } = "";
    public bool AliveOnly { get; set; } = true;
    public TagOperation Operation { get; set; } = TagOperation.Add;
    public string[] Tags { get; set; } = Array.Empty<string>();

    public override void Trigger(MessageCenterMessage inMessage, string triggeringName) {
      string[] validTags = SanitiseTags(Tags);
      if (validTags.Length == 0) {
        Main.Logger.LogError("[MechTagsResult] No valid tags provided. Skipping.");
        return;
      }

      if (!Enum.IsDefined(typeof(TagOperation), Operation)) {
        Main.Logger.LogError($"[MechTagsResult] Unsupported TagOperation '{Operation}'. Skipping.");
        return;
      }

      CombatGameState combatState = this.combat ?? UnityGameInstance.BattleTechGame?.Combat;
      SimGameState simGame = UnityGameInstance.Instance?.Game?.Simulation;
      List<TagSet> processedTagSets = new List<TagSet>();
      bool validationFailed = false;
      int matchedCount = 0;

      switch (TargetType) {
        case MechTargetType.TriggeringUnit:
          matchedCount = ApplyToTriggeringUnit(inMessage, combatState, simGame, validTags, processedTagSets, out validationFailed);
          break;
        case MechTargetType.Region:
          matchedCount = ApplyToRegion(combatState, simGame, validTags, processedTagSets, out validationFailed);
          break;
        case MechTargetType.EncounterTags:
          matchedCount = ApplyToEncounterTags(combatState, simGame, validTags, processedTagSets, out validationFailed);
          break;
        case MechTargetType.Team:
          matchedCount = ApplyToTeam(combatState, simGame, validTags, processedTagSets, out validationFailed);
          break;
        case MechTargetType.MechDefId:
          matchedCount = ApplyToMechDefId(combatState, simGame, validTags, processedTagSets, out validationFailed);
          break;
        default:
          Main.Logger.LogError($"[MechTagsResult] Unsupported TargetType '{TargetType}'. Skipping.");
          return;
      }

      if (!validationFailed && matchedCount == 0) {
        Main.Logger.LogWarning($"[MechTagsResult] No matching Mechs found for TargetType '{TargetType}'.");
      }
    }

    private static string[] SanitiseTags(string[] rawTags) {
      if (rawTags == null || rawTags.Length == 0) return Array.Empty<string>();

      List<string> cleaned = new List<string>(rawTags.Length);
      HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      for (int i = 0; i < rawTags.Length; i++) {
        string trimmed = rawTags[i]?.Trim();
        if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed)) {
          cleaned.Add(trimmed);
        }
      }
      return cleaned.ToArray();
    }

    private int ApplyToTriggeringUnit(MessageCenterMessage inMessage, CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets, out bool validationFailed) {
      validationFailed = false;

      if (inMessage == null) {
        Main.Logger.LogWarning("[MechTagsResult] TriggeringUnit mode received a null message (e.g. from a Delay or immediate trigger). Skipping.");
        validationFailed = true;
        return 0;
      }

      if (combatState == null) {
        Main.Logger.LogError("[MechTagsResult] Combat state is null. Skipping.");
        validationFailed = true;
        return 0;
      }

      AbstractActor actor = ResolveActorFromMessage(inMessage, combatState);
      if (actor == null) {
        Main.Logger.LogWarning($"[MechTagsResult] Could not resolve an AbstractActor from message '{inMessage.GetType().Name}' for EventUnitRole '{EventUnitRole}'.");
        validationFailed = true;
        return 0;
      }

      if (actor is not Mech mech) {
        Main.LogDebug($"[MechTagsResult] Skipping non-Mech actor '{actor.DisplayName}' ({actor.UnitType}).");
        return 0;
      }

      Main.LogDebug($"[MechTagsResult] Triggering for TargetType '{TargetType}' Role '{EventUnitRole}' Mech '{mech.DisplayName}' Operation '{Operation}' Tags '{string.Join(",", tags)}'");
      return ApplyToMech(mech, combatState, simGame, tags, processedTagSets) ? 1 : 0;
    }

    private AbstractActor ResolveActorFromMessage(MessageCenterMessage inMessage, CombatGameState combatState) {
      if (inMessage is RegionMessageBase regionMessage) {
        return GetActorByGuid(combatState, regionMessage.ActorGuid);
      }

      if (inMessage is PilotDamagedMessage pilotDamagedMessage) {
        return GetActorByGuid(combatState, pilotDamagedMessage.affectedObjectGuid);
      }

      if (inMessage is ActorMoveEndMessage actorMoveEndMessage) {
        return GetActorByGuid(combatState, actorMoveEndMessage.affectedObjectGuid ?? actorMoveEndMessage.actingObjectGuid);
      }

      if (inMessage is AttackCompleteMessage attackCompleteMessage && attackCompleteMessage.attackSequence != null) {
        return EventUnitRole == EventUnitRole.ActingUnit
          ? attackCompleteMessage.attackSequence.attacker
          : attackCompleteMessage.attackSequence.chosenTarget as AbstractActor;
      }

      if (inMessage is EncounterObjectMessage encounterMessage) {
        string targetGuid = EventUnitRole == EventUnitRole.ActingUnit
          ? encounterMessage.actingObjectGuid
          : encounterMessage.affectedObjectGuid;
        return GetActorByGuid(combatState, targetGuid);
      }

      return null;
    }

    private static AbstractActor GetActorByGuid(CombatGameState combatState, string guid) {
      if (string.IsNullOrEmpty(guid)) return null;
      return combatState.ItemRegistry.GetItemByGUID<AbstractActor>(guid);
    }

    private int ApplyToRegion(CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets, out bool validationFailed) {
      validationFailed = false;

      if (string.IsNullOrEmpty(RegionGuid)) {
        Main.Logger.LogError("[MechTagsResult] No RegionGuid provided for Region mode. Skipping.");
        validationFailed = true;
        return 0;
      }

      if (combatState == null) {
        Main.Logger.LogError("[MechTagsResult] Combat state is null. Skipping.");
        validationFailed = true;
        return 0;
      }

      RegionGameLogic regionGameLogic = combatState.ItemRegistry.GetItemByGUID<RegionGameLogic>(RegionGuid);
      if (regionGameLogic == null) {
        Main.Logger.LogError($"[MechTagsResult] Region not found for Guid '{RegionGuid}'.");
        validationFailed = true;
        return 0;
      }

      string requiredTeamGuid = ResolveOptionalTeamGuid();
      if (!string.IsNullOrEmpty(Team) && !string.Equals(Team, "Any", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(requiredTeamGuid)) {
        Main.Logger.LogError($"[MechTagsResult] Unknown Team '{Team}' for Region mode. Skipping.");
        validationFailed = true;
        return 0;
      }

      EncounterLayerData layerData = ResolveGridLayerData(combatState.EncounterLayerData ?? MissionControl.Instance.EncounterLayerData);
      Main.LogDebug($"[MechTagsResult] Triggering for TargetType '{TargetType}' RegionGuid '{RegionGuid}' Team '{Team}' AliveOnly '{AliveOnly}' Operation '{Operation}' Tags '{string.Join(",", tags)}'");

      int matchedCount = 0;
      foreach (AbstractActor actor in combatState.AllActors) {
        if (actor == null) continue;
        if (AliveOnly && actor.IsDead) continue;
        if (!string.IsNullOrEmpty(requiredTeamGuid) && actor.team?.GUID != requiredTeamGuid) continue;

        bool isInRegion = layerData != null
          ? layerData.IsPointInRegion(actor.CurrentPosition, RegionGuid)
          : actor.IsInRegion(RegionGuid);
        if (!isInRegion) continue;

        if (actor is not Mech mech) {
          Main.LogDebug($"[MechTagsResult] Skipping non-Mech actor '{actor.DisplayName}' ({actor.UnitType}) in region.");
          continue;
        }

        if (ApplyToMech(mech, combatState, simGame, tags, processedTagSets)) {
          matchedCount++;
        }
      }

      return matchedCount;
    }

    private static EncounterLayerData ResolveGridLayerData(EncounterLayerData layerData) {
      if (layerData == null) return null;
      if (layerData.mapEncounterLayerDataCells != null) return layerData;

      UnityEngine.Transform parent = layerData.gameObject != null ? layerData.gameObject.transform.parent : null;
      if (parent != null) {
        foreach (UnityEngine.Transform sibling in parent) {
          EncounterLayerData siblingLayer = sibling.GetComponent<EncounterLayerData>();
          if (siblingLayer != null && siblingLayer.mapEncounterLayerDataCells != null) {
            return siblingLayer;
          }
        }
      }

      return null;
    }

    private int ApplyToEncounterTags(CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets, out bool validationFailed) {
      validationFailed = false;

      string[] validTargetTags = TargetTags?.Select(t => t?.Trim()).Where(t => !string.IsNullOrEmpty(t)).ToArray() ?? Array.Empty<string>();
      if (validTargetTags.Length == 0) {
        Main.Logger.LogError("[MechTagsResult] No valid target tags provided for EncounterTags mode. Skipping.");
        validationFailed = true;
        return 0;
      }

      if (combatState == null) {
        Main.Logger.LogError("[MechTagsResult] Combat state is null. Skipping.");
        validationFailed = true;
        return 0;
      }

      Main.LogDebug($"[MechTagsResult] Triggering for TargetType '{TargetType}' TargetTags '{string.Join(",", validTargetTags)}' AliveOnly '{AliveOnly}' Operation '{Operation}' Tags '{string.Join(",", tags)}'");
      List<ICombatant> combatants = ObjectiveGameLogic.GetTaggedCombatants(combatState, new TagSet(validTargetTags));
      Main.LogDebug($"[MechTagsResult] Found '{combatants.Count}' tagged combatants");

      int matchedCount = 0;
      foreach (ICombatant combatant in combatants) {
        if (combatant is not Mech mech) {
          Main.LogDebug($"[MechTagsResult] Skipping non-Mech combatant '{combatant?.DisplayName ?? "null"}'");
          continue;
        }

        if (AliveOnly && mech.IsDead) continue;

        if (ApplyToMech(mech, combatState, simGame, tags, processedTagSets)) {
          matchedCount++;
        }
      }

      return matchedCount;
    }

    private int ApplyToTeam(CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets, out bool validationFailed) {
      validationFailed = false;

      if (combatState == null) {
        Main.Logger.LogError("[MechTagsResult] Combat state is null. Skipping.");
        validationFailed = true;
        return 0;
      }

      string requiredTeamGuid = ResolveOptionalTeamGuid();
      if (!string.IsNullOrEmpty(Team) && !string.Equals(Team, "Any", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(requiredTeamGuid)) {
        Main.Logger.LogError($"[MechTagsResult] Unknown Team '{Team}' for Team mode. Skipping.");
        validationFailed = true;
        return 0;
      }

      Main.LogDebug($"[MechTagsResult] Triggering for TargetType '{TargetType}' Team '{Team}' AliveOnly '{AliveOnly}' Operation '{Operation}' Tags '{string.Join(",", tags)}'");

      int matchedCount = 0;
      foreach (AbstractActor actor in combatState.AllActors) {
        if (actor == null) continue;
        if (AliveOnly && actor.IsDead) continue;
        if (!string.IsNullOrEmpty(requiredTeamGuid) && actor.team?.GUID != requiredTeamGuid) continue;

        if (actor is not Mech mech) {
          Main.LogDebug($"[MechTagsResult] Skipping non-Mech actor '{actor.DisplayName}' ({actor.UnitType}) on team.");
          continue;
        }

        if (ApplyToMech(mech, combatState, simGame, tags, processedTagSets)) {
          matchedCount++;
        }
      }

      return matchedCount;
    }

    private int ApplyToMechDefId(CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets, out bool validationFailed) {
      validationFailed = false;

      string mechDefId = MechDefId?.Trim();
      if (string.IsNullOrEmpty(mechDefId)) {
        Main.Logger.LogError("[MechTagsResult] No MechDefId provided for MechDefId mode. Skipping.");
        validationFailed = true;
        return 0;
      }

      Main.LogDebug($"[MechTagsResult] Triggering for TargetType '{TargetType}' MechDefId '{mechDefId}' Operation '{Operation}' Tags '{string.Join(",", tags)}'");

      int matchedCount = 0;
      if (combatState != null) {
        foreach (Mech mech in combatState.AllMechs) {
          if (mech?.MechDef?.MechTags == null) continue;
          if (string.Equals(mech.MechDef.Description?.Id, mechDefId, StringComparison.Ordinal)) {
            if (ApplyToMech(mech, combatState, simGame, tags, processedTagSets)) {
              matchedCount++;
            }
          }
        }
      }

      if (simGame?.ActiveMechs != null) {
        foreach (MechDef activeMech in simGame.ActiveMechs.Values) {
          if (activeMech?.MechTags == null) continue;
          if (string.Equals(activeMech.Description?.Id, mechDefId, StringComparison.Ordinal)) {
            if (ApplyOperation(activeMech.MechTags, tags, processedTagSets, $"SimGame.ActiveMechs ({mechDefId})")) {
              matchedCount++;
            }
          }
        }
      }

      return matchedCount;
    }

    private string ResolveOptionalTeamGuid() {
      string trimmedTeam = Team?.Trim();
      if (string.IsNullOrEmpty(trimmedTeam) || string.Equals(trimmedTeam, "Any", StringComparison.OrdinalIgnoreCase)) {
        return null;
      }

      return TeamUtils.GetTeamGuid(trimmedTeam);
    }

    private static readonly MethodInfo MemberwiseCloneMethod = AccessTools.Method(typeof(object), "MemberwiseClone");

    private bool ApplyToMech(Mech mech, CombatGameState combatState, SimGameState simGame, string[] tags, List<TagSet> processedTagSets) {
      if (mech?.MechDef?.MechTags == null) {
        Main.Logger.LogWarning($"[MechTagsResult] Skipping Mech '{mech?.DisplayName ?? "null"}' with no MechDef or MechTags.");
        return false;
      }

      string label = mech.MechDef.Description?.Id ?? mech.DisplayName;
      MechDef owningBayMechDef = FindOwningBayMechDef(simGame, mech.MechDef);

      if (owningBayMechDef != null) {
        // Owned player bay Mech: preserve canonical GUID and live references so mid-contract save/reload
        // (SerializableReferenceContainer keys by MechDef.GUID with SimGameState dehydrated first) and
        // post-contract ResolveCompleteContract keep the updated MechTags.
        bool applied = ApplyOperation(mech.MechDef.MechTags, tags, processedTagSets, label);
        if (!ReferenceEquals(owningBayMechDef, mech.MechDef) && owningBayMechDef.MechTags != null) {
          ApplyOperation(owningBayMechDef.MechTags, tags, processedTagSets, $"SimGame.ActiveMechs ({label})");
        }
        return applied;
      }

      if (!WillModifyAnyTag(mech.MechDef.MechTags, tags)) {
        return ApplyOperation(mech.MechDef.MechTags, tags, processedTagSets, label);
      }

      if (NeedsIsolation(combatState, mech)) {
        IsolateSharedNpcMechDef(mech);
      }

      return ApplyOperation(mech.MechDef.MechTags, tags, processedTagSets, label);
    }

    private bool WillModifyAnyTag(TagSet mechTags, string[] tags) {
      if (mechTags == null || tags == null) return false;
      for (int i = 0; i < tags.Length; i++) {
        switch (Operation) {
          case TagOperation.Add:
            if (!mechTags.Contains(tags[i])) return true;
            break;
          case TagOperation.Remove:
            if (FindStoredTag(mechTags, tags[i]) != null) return true;
            break;
        }
      }
      return false;
    }

    private static string FindStoredTag(TagSet mechTags, string tag) {
      if (mechTags == null || string.IsNullOrEmpty(tag)) return null;
      foreach (string existing in mechTags) {
        if (string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)) {
          return existing;
        }
      }
      return null;
    }

    private static MechDef FindOwningBayMechDef(SimGameState simGame, MechDef combatDef) {
      if (simGame?.ActiveMechs == null || combatDef == null) return null;

      string combatGuid = combatDef.GUID;
      foreach (MechDef activeMech in simGame.ActiveMechs.Values) {
        if (activeMech == null) continue;
        if (ReferenceEquals(activeMech, combatDef)) return activeMech;
        if (!string.IsNullOrEmpty(combatGuid) && string.Equals(activeMech.GUID, combatGuid, StringComparison.Ordinal)) {
          return activeMech;
        }
      }

      return null;
    }

    private static bool NeedsIsolation(CombatGameState combatState, Mech targetMech) {
      MechDef def = targetMech.MechDef;
      if (def == null) return false;

      string defId = def.Description?.Id;
      if (!string.IsNullOrEmpty(defId) && combatState?.DataManager?.MechDefs != null && combatState.DataManager.MechDefs.Exists(defId)) {
        if (ReferenceEquals(combatState.DataManager.MechDefs.Get(defId), def)) {
          return true;
        }
      }

      if (combatState?.AllMechs != null) {
        string defGuid = def.GUID;
        foreach (Mech other in combatState.AllMechs) {
          if (other == null || ReferenceEquals(other, targetMech) || other.MechDef == null) continue;
          if (ReferenceEquals(other.MechDef, def)) return true;
          if (!string.IsNullOrEmpty(defGuid) && string.Equals(other.MechDef.GUID, defGuid, StringComparison.Ordinal)) {
            return true;
          }
        }
      }

      return false;
    }

    private static void IsolateSharedNpcMechDef(Mech mech) {
      // Shallow-clone the shared stock NPC MechDef so live component refs (mech.allComponents),
      // special weapon refs, Locations, UnitRole and Stats stay intact, while giving this actor
      // its own TagSet and a distinct save GUID so SerializableReferenceContainer never collides.
      MechDef source = mech.MechDef;
      MechDef isolated = (MechDef)MemberwiseCloneMethod.Invoke(source, null);
      isolated.SetGuid(Guid.NewGuid().ToString());
      isolated.MechTags = new TagSet(source.MechTags);
      isolated.serializableMechTags = isolated.MechTags.ToArray();
      mech.MechDef = isolated;
    }

    private bool ApplyOperation(TagSet mechTags, string[] tags, List<TagSet> processedTagSets, string mechLabel) {
      for (int i = 0; i < processedTagSets.Count; i++) {
        if (ReferenceEquals(processedTagSets[i], mechTags)) {
          return false;
        }
      }

      processedTagSets.Add(mechTags);

      switch (Operation) {
        case TagOperation.Add:
          for (int i = 0; i < tags.Length; i++) {
            string tag = tags[i];
            if (mechTags.Contains(tag)) {
              Main.LogDebug($"[MechTagsResult] Mech '{mechLabel}' already has tag '{tag}'");
            } else {
              mechTags.Add(tag);
              Main.LogDebug($"[MechTagsResult] Added tag '{tag}' to Mech '{mechLabel}'");
            }
          }
          return true;
        case TagOperation.Remove:
          // TagSet.Contains is case-insensitive while TagSet.Remove uses case-sensitive Array.IndexOf.
          // Resolve the stored spelling so mixed-case removals actually remove each tag.
          for (int i = 0; i < tags.Length; i++) {
            string tag = tags[i];
            string storedTag = FindStoredTag(mechTags, tag);
            if (storedTag != null) {
              if (mechTags.Remove(storedTag)) {
                Main.LogDebug($"[MechTagsResult] Removed tag '{storedTag}' from Mech '{mechLabel}'");
              } else {
                Main.Logger.LogWarning($"[MechTagsResult] Failed to remove tag '{storedTag}' from Mech '{mechLabel}'");
              }
            } else {
              Main.LogDebug($"[MechTagsResult] Mech '{mechLabel}' does not have tag '{tag}'");
            }
          }
          return true;
        default:
          Main.Logger.LogWarning($"[MechTagsResult] Unsupported TagOperation '{Operation}'");
          return false;
      }
    }
  }
}
