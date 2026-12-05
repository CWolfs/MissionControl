using System;
using System.Collections.Generic;

using Harmony;

using BattleTech;

using MissionControl.AI;

namespace MissionControl.Patches {
  /*
    Vanilla UnitSpawnPointGameLogic.Spawn(bool), UnitSpawnPointGameLogic.Validate and
    LanceSpawnerGameLogic.Validate guard behaviorTree with Enum.IsDefined(typeof(BehaviorTreeIDEnum), ...),
    which silently resets custom Mission Control behaviour tree IDs (1000+) back to CoreAITree.

    To avoid transpilers (which risk conflicts with overhaul mods like CustomUnits, RT and BTA),
    we preserve custom IDs with pure Prefix/Postfix patches:
      1. UnitSpawnPointGameLogic.Spawn Prefix records the pending custom tree for this spawn point.
      2. BehaviorTreeFactory.MakeBehaviorTree Prefix restores treeID for that exact spawned actor
         before the BehaviorTree is constructed and before aiOrderList runs.
      3. UnitSpawnPointGameLogic.Spawn Postfix restores the spawn point's behaviorTree field and
         cleans up the pending entry.
      4. Validate Postfixes strip only the false-positive CanNotBeSpecificValue entry for
         registered custom behaviour tree IDs.
  */
  internal static class CustomBehaviourTreeSpawnState {
    [ThreadStatic]
    private static Stack<PendingSpawn> pendingSpawns;

    private readonly struct PendingSpawn {
      public readonly UnitSpawnPointGameLogic SpawnPoint;
      public readonly BehaviorTreeIDEnum BehaviourTreeId;

      public PendingSpawn(UnitSpawnPointGameLogic spawnPoint, BehaviorTreeIDEnum behaviourTreeId) {
        SpawnPoint = spawnPoint;
        BehaviourTreeId = behaviourTreeId;
      }
    }

    public static void Push(UnitSpawnPointGameLogic spawnPoint, BehaviorTreeIDEnum behaviourTreeId) {
      if (pendingSpawns == null) pendingSpawns = new Stack<PendingSpawn>();
      pendingSpawns.Push(new PendingSpawn(spawnPoint, behaviourTreeId));
    }

    public static bool TryConsumeForUnit(AbstractActor unit, out BehaviorTreeIDEnum behaviourTreeId) {
      behaviourTreeId = BehaviorTreeIDEnum.INVALID_UNSET;
      if (unit == null || pendingSpawns == null || pendingSpawns.Count == 0) return false;

      PendingSpawn top = pendingSpawns.Peek();
      if (top.SpawnPoint != null && ReferenceEquals(top.SpawnPoint.lastSpawnedUnit, unit)) {
        pendingSpawns.Pop();
        behaviourTreeId = top.BehaviourTreeId;
        return true;
      }

      return false;
    }

    public static void Cleanup(UnitSpawnPointGameLogic spawnPoint) {
      if (pendingSpawns == null) return;
      while (pendingSpawns.Count > 0 && ReferenceEquals(pendingSpawns.Peek().SpawnPoint, spawnPoint)) {
        pendingSpawns.Pop();
      }
    }

    public static void RemoveCustomBehaviourTreeValidationError(EncounterObjectGameLogic owner, BehaviorTreeIDEnum behaviourTree, List<EncounterObjectValidationEntry> entries) {
      if (owner == null || entries == null || !CustomBehaviourTreeRegistry.IsCustomBehaviourTree(behaviourTree)) return;

      EncounterObjectValidationEntry expected = EncounterObjectValidationEntry.CanNotBeSpecificValue(owner, owner.name, "behaviorTree", behaviourTree.ToString());
      entries.RemoveAll(entry => entry != null && ReferenceEquals(entry.encounterObject, owner) && entry.validationError == expected.validationError);
    }
  }

  [HarmonyPatch(typeof(UnitSpawnPointGameLogic), "Spawn", new[] { typeof(bool) })]
  public static class UnitSpawnPointSpawnBehaviourTreePatch {
    public static void Prefix(UnitSpawnPointGameLogic __instance, out BehaviorTreeIDEnum __state) {
      if (__instance != null && CustomBehaviourTreeRegistry.IsCustomBehaviourTree(__instance.behaviorTree)) {
        __state = __instance.behaviorTree;
        CustomBehaviourTreeSpawnState.Push(__instance, __instance.behaviorTree);
      } else {
        __state = BehaviorTreeIDEnum.INVALID_UNSET;
      }
    }

    public static void Postfix(UnitSpawnPointGameLogic __instance, BehaviorTreeIDEnum __state) {
      if (__instance != null && CustomBehaviourTreeRegistry.IsCustomBehaviourTree(__state)) {
        __instance.behaviorTree = __state;
        CustomBehaviourTreeSpawnState.Cleanup(__instance);
      }
    }
  }

  [HarmonyPatch(typeof(BehaviorTreeFactory), "MakeBehaviorTree", new[] { typeof(GameInstance), typeof(AbstractActor), typeof(BehaviorTreeIDEnum) })]
  public static class BehaviorTreeFactoryMakeBehaviorTreePatch {
    public static void Prefix(AbstractActor unit, ref BehaviorTreeIDEnum treeID) {
      if (CustomBehaviourTreeSpawnState.TryConsumeForUnit(unit, out BehaviorTreeIDEnum customTreeId)) {
        Main.LogDebug($"[BehaviorTreeFactoryMakeBehaviorTreePatch] Restoring custom behaviour tree '{CustomBehaviourTreeRegistry.GetDisplayName(customTreeId)}' for spawned unit '{unit.DisplayName}'");
        treeID = customTreeId;
      }
    }
  }

  [HarmonyPatch(typeof(UnitSpawnPointGameLogic), "Validate", new[] { typeof(Dictionary<string, EncounterObjectGameLogic>) })]
  public static class UnitSpawnPointValidateBehaviourTreePatch {
    public static void Postfix(UnitSpawnPointGameLogic __instance, ref List<EncounterObjectValidationEntry> __result) {
      CustomBehaviourTreeSpawnState.RemoveCustomBehaviourTreeValidationError(__instance, __instance.behaviorTree, __result);
    }
  }

  [HarmonyPatch(typeof(LanceSpawnerGameLogic), "Validate", new[] { typeof(Dictionary<string, EncounterObjectGameLogic>) })]
  public static class LanceSpawnerValidateBehaviourTreePatch {
    public static void Postfix(LanceSpawnerGameLogic __instance, ref List<EncounterObjectValidationEntry> __result) {
      CustomBehaviourTreeSpawnState.RemoveCustomBehaviourTreeValidationError(__instance, __instance.behaviorTree, __result);
    }
  }
}
