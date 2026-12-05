using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

using Harmony;

using BattleTech;

namespace MissionControl.AI {
  public delegate BehaviorNode CustomBehaviourTreeFactory(BehaviorTree behaviourTree, AbstractActor unit, GameInstance game);

  public static class CustomBehaviourTreeRegistry {
    public const string BREAKTHROUGH_AI_TREE_NAME = "BreakthroughAITree";
    public const BehaviorTreeIDEnum BREAKTHROUGH_AI_TREE_ID = (BehaviorTreeIDEnum)1000;

    private static readonly Dictionary<BehaviorTreeIDEnum, CustomBehaviourTreeEntry> EntriesById = new Dictionary<BehaviorTreeIDEnum, CustomBehaviourTreeEntry>();
    private static readonly Dictionary<string, CustomBehaviourTreeEntry> EntriesByName = new Dictionary<string, CustomBehaviourTreeEntry>(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<BehaviorTreeIDEnum> SupportedVanillaTrees = new HashSet<BehaviorTreeIDEnum> {
      BehaviorTreeIDEnum.DoNothingTree,
      BehaviorTreeIDEnum.CoreAITree,
      BehaviorTreeIDEnum.FollowRouteAITree,
      BehaviorTreeIDEnum.FleeAITree,
      BehaviorTreeIDEnum.PatrolAndShootAITree,
      BehaviorTreeIDEnum.TutorialSprintAITree,
      BehaviorTreeIDEnum.FollowRouteOppFireAITree,
      BehaviorTreeIDEnum.PanzyrAITree
    };

    private static readonly MethodInfo RootNodeSetter = AccessTools.Property(typeof(BehaviorTree), "RootNode")?.GetSetMethod(true);

    static CustomBehaviourTreeRegistry() {
      Register(BREAKTHROUGH_AI_TREE_NAME, BREAKTHROUGH_AI_TREE_ID, BreakthroughAI_BT.InitRootNode);
    }

    public static void Register(string name, BehaviorTreeIDEnum id, CustomBehaviourTreeFactory factory) {
      if (string.IsNullOrWhiteSpace(name)) {
        throw new ArgumentException("Custom behaviour tree name cannot be null or empty.", nameof(name));
      }

      if (factory == null) {
        throw new ArgumentNullException(nameof(factory));
      }

      string trimmedName = name.Trim();

      if (int.TryParse(trimmedName, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) {
        throw new ArgumentException($"Custom behaviour tree name '{trimmedName}' cannot be an integer.", nameof(name));
      }

      if (Enum.TryParse(trimmedName, true, out BehaviorTreeIDEnum _)) {
        throw new ArgumentException($"Custom behaviour tree name '{trimmedName}' collides with a vanilla BehaviorTreeIDEnum name.", nameof(name));
      }

      if (Enum.IsDefined(typeof(BehaviorTreeIDEnum), (int)id)) {
        throw new ArgumentException($"Custom behaviour tree ID {(int)id} ('{trimmedName}') collides with a vanilla BehaviorTreeIDEnum value.", nameof(id));
      }

      if (EntriesById.TryGetValue(id, out CustomBehaviourTreeEntry existingById)) {
        throw new InvalidOperationException($"Duplicate custom behaviour tree ID {(int)id}: already registered to '{existingById.Name}'.");
      }

      if (EntriesByName.TryGetValue(trimmedName, out CustomBehaviourTreeEntry existingByName)) {
        throw new InvalidOperationException($"Duplicate custom behaviour tree name '{trimmedName}': already registered with ID {(int)existingByName.Id}.");
      }

      CustomBehaviourTreeEntry entry = new CustomBehaviourTreeEntry(trimmedName, id, factory);
      EntriesById[id] = entry;
      EntriesByName[trimmedName] = entry;
    }

    public static bool IsCustomBehaviourTree(BehaviorTreeIDEnum id) {
      return EntriesById.ContainsKey(id);
    }

    public static bool IsSupportedVanillaBehaviourTree(BehaviorTreeIDEnum id) {
      return SupportedVanillaTrees.Contains(id);
    }

    public static bool IsSupportedBehaviourTree(BehaviorTreeIDEnum id) {
      return SupportedVanillaTrees.Contains(id) || EntriesById.ContainsKey(id);
    }

    public static bool TryParseBehaviourTree(string raw, out BehaviorTreeIDEnum id) {
      id = BehaviorTreeIDEnum.INVALID_UNSET;
      if (string.IsNullOrWhiteSpace(raw)) return false;

      string trimmed = raw.Trim();

      if (EntriesByName.TryGetValue(trimmed, out CustomBehaviourTreeEntry customEntry)) {
        id = customEntry.Id;
        return true;
      }

      if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numericId)) {
        BehaviorTreeIDEnum candidate = (BehaviorTreeIDEnum)numericId;
        if (IsSupportedBehaviourTree(candidate)) {
          id = candidate;
          return true;
        }
        return false;
      }

      if (Enum.TryParse(trimmed, true, out BehaviorTreeIDEnum vanillaId) && SupportedVanillaTrees.Contains(vanillaId)) {
        id = vanillaId;
        return true;
      }

      return false;
    }

    public static string GetDisplayName(BehaviorTreeIDEnum id) {
      if (EntriesById.TryGetValue(id, out CustomBehaviourTreeEntry entry)) {
        return $"{entry.Name} ({(int)id})";
      }

      return id.ToString();
    }

    public static bool BuildCustomBehaviourTree(BehaviorTree behaviourTree, BehaviorTreeIDEnum id, AbstractActor unit) {
      if (behaviourTree == null || unit == null) return false;
      if (!EntriesById.TryGetValue(id, out CustomBehaviourTreeEntry entry)) return false;

      GameInstance game = behaviourTree.battleTechGame ?? unit.Combat?.BattleTechGame;
      BehaviorNode root = entry.Factory(behaviourTree, unit, game);
      if (root == null) {
        Main.Logger.LogError($"[CustomBehaviourTreeRegistry] Factory for '{entry.Name}' ({(int)id}) returned a null root for unit '{unit.DisplayName}'. Falling back to CoreAITree.");
        root = CoreAI_BT.InitRootNode(behaviourTree, unit, game);
      }

      if (RootNodeSetter != null) {
        RootNodeSetter.Invoke(behaviourTree, new object[] { root });
      } else {
        behaviourTree.RootNode = root;
      }

      Main.LogDebug($"[CustomBehaviourTreeRegistry] Built custom behaviour tree '{entry.Name}' ({(int)id}) for unit '{unit.DisplayName}'");
      return true;
    }

    private sealed class CustomBehaviourTreeEntry {
      public string Name { get; }
      public BehaviorTreeIDEnum Id { get; }
      public CustomBehaviourTreeFactory Factory { get; }

      public CustomBehaviourTreeEntry(string name, BehaviorTreeIDEnum id, CustomBehaviourTreeFactory factory) {
        Name = name;
        Id = id;
        Factory = factory;
      }
    }
  }
}
