using BattleTech;

namespace MissionControl.AI {
  /*
    BreakthroughAITree (ID 1000):
    Starts from CoreAI_BT so startup cleanup, restart (CBTBE-compatible), standing up, bounds,
    stay-inside-region, pre-attack moves and any Harmony postfixes on CoreAI_BT.InitRootNode remain
    intact. Inserts a 'breakthrough_advance' branch immediately before 'free_engage':
      - While this unit has a valid patrol route and has NOT completed it locally:
        1. March along the route (MoveAlongRouteNode).
        2. If marching just set Bool_RouteCompleted=true and returned Failure (zero-distance arrival),
           release immediately to CoreAI_BT's free_engage on this same evaluation.
        3. Otherwise (after moving, or if blocked on the route), refresh detected enemies and:
           - Respect stock/BetterAI/RolePlayer overheat brace and unsteady brace rules.
           - Take opportunistic ranged fire via AttackEvaluator.MakeAttackOrder (full CleverGirl /
             CAC / CBTBE / priority-target / ECM-ghosted support, rejecting Melee/DFA detours).
           - Fall back to Sensor Lock if available and a valid lock target exists.
           - Terminal Brace fallback so an unfinished unit never abandons its route to CoreAI.
      - Once THIS unit completes its route (or if it has no route / is a turret):
        Falls straight through to CoreAI_BT's free_engage and fights normally.
  */
  public static class BreakthroughAI_BT {
    private static bool loggedMissingFreeEngage = false;

    public static BehaviorNode InitRootNode(BehaviorTree behaviorTree, AbstractActor unit, GameInstance game) {
      BehaviorNode coreRoot = CoreAI_BT.InitRootNode(behaviorTree, unit, game);

      if (unit is Turret) {
        return coreRoot;
      }

      CompositeBehaviorNode rootComposite = coreRoot as CompositeBehaviorNode;
      if (rootComposite == null) {
        if (!loggedMissingFreeEngage) {
          loggedMissingFreeEngage = true;
          Main.Logger.LogWarning("[BreakthroughAI_BT] CoreAI_BT root is not a CompositeBehaviorNode; keeping CoreAI root unchanged.");
        }
        return coreRoot;
      }

      int freeEngageIndex = rootComposite.Children.FindIndex(child => child != null && child.name == "free_engage");
      if (freeEngageIndex < 0) {
        if (!loggedMissingFreeEngage) {
          loggedMissingFreeEngage = true;
          Main.Logger.LogWarning("[BreakthroughAI_BT] Could not locate 'free_engage' in CoreAI_BT root; keeping CoreAI root unchanged.");
        }
        return coreRoot;
      }

      SequenceNode breakthroughAdvance = BuildBreakthroughAdvanceBranch(behaviorTree, unit);
      rootComposite.Children.Insert(freeEngageIndex, breakthroughAdvance);
      return coreRoot;
    }

    private static SequenceNode BuildBreakthroughAdvanceBranch(BehaviorTree tree, AbstractActor unit) {
      // --- 1. March along route ---
      IsMovementAvailableForUnitNode moveAvailable = new IsMovementAvailableForUnitNode("bt_movementAvailable0000", tree, unit);
      LanceHasStartedRouteNode lanceHasStarted = new LanceHasStartedRouteNode("bt_lanceHasStartedRoute0000", tree, unit);
      LanceStartRouteNode lanceStart = new LanceStartRouteNode("bt_lanceStartRoute0000", tree, unit);
      SelectorNode ensureRouteStarted = new SelectorNode("bt_ensure_route_started", tree, unit);
      ensureRouteStarted.AddChild(lanceHasStarted);
      ensureRouteStarted.AddChild(lanceStart);

      global::BlockUntilPathfindingReadyNode blockPathfinding = new global::BlockUntilPathfindingReadyNode("bt_blockUntilPathfindingReady0000", tree, unit);
      BreakthroughMoveAlongRouteNode moveAlongRoute = new BreakthroughMoveAlongRouteNode("bt_moveAlongRoute0000", tree, unit);

      SequenceNode march = new SequenceNode("bt_march", tree, unit);
      march.AddChild(moveAvailable);
      march.AddChild(ensureRouteStarted);
      march.AddChild(blockPathfinding);
      march.AddChild(moveAlongRoute);

      // --- 2. Overheat brace (mirrors CoreAI_BT) ---
      IsOverheatedNode isOverheated = new IsOverheatedNode("bt_isOverheated0000", tree, unit);
      RandomPercentageLessThanBVNode overheatRoll = new RandomPercentageLessThanBVNode("bt_overheatBraceRoll0000", tree, unit, BehaviorVariableName.Float_BraceWhenOverheatedPercentage);
      AnyHostileBehindMeNode hostileBehindOverheat = new AnyHostileBehindMeNode("bt_anyHostileBehindMe0000", tree, unit);
      InverterNode noHostileBehindOverheat = new InverterNode("bt_noHostileBehindOverheat", tree, unit);
      noHostileBehindOverheat.AddChild(hostileBehindOverheat);
      BraceNode overheatBrace = new BraceNode("bt_overheatBrace0000", tree, unit);

      SequenceNode ifOverheatedMaybeBrace = new SequenceNode("bt_if_overheated__maybe_brace", tree, unit);
      ifOverheatedMaybeBrace.AddChild(isOverheated);
      ifOverheatedMaybeBrace.AddChild(overheatRoll);
      ifOverheatedMaybeBrace.AddChild(noHostileBehindOverheat);
      ifOverheatedMaybeBrace.AddChild(overheatBrace);

      // --- 3. Unsteady brace (mirrors CoreAI_BT) ---
      IsUnsteadyNode isUnsteady = new IsUnsteadyNode("bt_isUnsteady0000", tree, unit);
      ExpectedDamageToMeLessThanNode expectedDamageCheck = new ExpectedDamageToMeLessThanNode("bt_expectedDamageToMeLessThan0000", tree, unit, BehaviorVariableName.Float_UnsteadyOverkillThreshold);
      RandomPercentageLessThanBVNode unsteadyRoll = new RandomPercentageLessThanBVNode("bt_unsteadyBraceRoll0000", tree, unit, BehaviorVariableName.Float_UnsteadyCausesBracePercentage);
      AnyHostileBehindMeNode hostileBehindUnsteady = new AnyHostileBehindMeNode("bt_anyHostileBehindMe0001", tree, unit);
      InverterNode noHostileBehindUnsteady = new InverterNode("bt_noHostileBehindUnsteady", tree, unit);
      noHostileBehindUnsteady.AddChild(hostileBehindUnsteady);
      BraceNode unsteadyBrace = new BraceNode("bt_unsteadyBrace0000", tree, unit);

      SequenceNode reactToBeingUnsteady = new SequenceNode("bt_react_to_being_unsteady", tree, unit);
      reactToBeingUnsteady.AddChild(isUnsteady);
      reactToBeingUnsteady.AddChild(expectedDamageCheck);
      reactToBeingUnsteady.AddChild(unsteadyRoll);
      reactToBeingUnsteady.AddChild(noHostileBehindUnsteady);
      reactToBeingUnsteady.AddChild(unsteadyBrace);

      // --- 4. Opportunistic ranged fire (mirrors CoreAI_BT priorityAttack + ECM checks) ---
      IsBVTrueNode allowAttack = new IsBVTrueNode("bt_allowAttack0000", tree, unit, BehaviorVariableName.Bool_AllowAttack);
      IsAttackAvailableForUnitNode attackAvailable = new IsAttackAvailableForUnitNode("bt_attackAvailable0000", tree, unit);
      SortEnemiesByThreatNode sortEnemiesByThreat = new SortEnemiesByThreatNode("bt_sortEnemiesByThreat0000", tree, unit);
      UseNormalToHitThreshold useNormalToHit = new UseNormalToHitThreshold("bt_useNormalToHitThreshold0000", tree, unit);

      WasTargetedRecentlyNode wasTargetedRecently = new WasTargetedRecentlyNode("bt_wasTargetedRecently0000", tree, unit);
      InverterNode notTargetedRecently = new InverterNode("bt_notTargetedRecently0000", tree, unit);
      notTargetedRecently.AddChild(wasTargetedRecently);
      RandomPercentageLessThanBVNode priorityAttackRoll = new RandomPercentageLessThanBVNode("bt_priorityAttackRoll0000", tree, unit, BehaviorVariableName.Float_PriorityAttackPercentage);
      SortEnemiesByPriorityListNode sortByPriorityList = new SortEnemiesByPriorityListNode("bt_sortEnemiesByPriorityList0000", tree, unit);

      SequenceNode prioritySortSeq = new SequenceNode("bt_priority_sort", tree, unit);
      prioritySortSeq.AddChild(notTargetedRecently);
      prioritySortSeq.AddChild(priorityAttackRoll);
      prioritySortSeq.AddChild(sortByPriorityList);

      MaybeFilterOutPriorityTargetsNode maybeFilterPriority = new MaybeFilterOutPriorityTargetsNode("bt_maybeFilterOutPriorityTargets0000", tree, unit);
      FilterKeepingRecentAttackersNode filterRecentAttackers = new FilterKeepingRecentAttackersNode("bt_filterKeepingRecentAttackers0000", tree, unit);

      SelectorNode priorityAttack = new SelectorNode("bt_priorityAttack", tree, unit);
      priorityAttack.AddChild(prioritySortSeq);
      priorityAttack.AddChild(maybeFilterPriority);
      priorityAttack.AddChild(filterRecentAttackers);

      // ECM ghosted branch (exact CoreAI_BT structure, using OpportunisticRangedAttackNode)
      HasECMGhostedStateNode hasEcmGhosted1 = new HasECMGhostedStateNode("bt_hasECMGhostState0000", tree, unit);
      HasMinimumStealthPipsNode hasMinStealthPips = new HasMinimumStealthPipsNode("bt_hasMinimumStealthPips0000", tree, unit);
      OpportunisticRangedAttackNode shootGhostedPips = new OpportunisticRangedAttackNode("bt_opportunisticShoot0000", tree, unit);
      SequenceNode ghostedPipsSeq = new SequenceNode("bt_ghosted_pips", tree, unit);
      ghostedPipsSeq.AddChild(hasMinStealthPips);
      ghostedPipsSeq.AddChild(shootGhostedPips);

      CanDoSignificantDamageWhileGhostedNode canDoSigDamageGhosted = new CanDoSignificantDamageWhileGhostedNode("bt_canDoSigDamageGhosted0000", tree, unit);
      OpportunisticRangedAttackNode shootGhostedDamage = new OpportunisticRangedAttackNode("bt_opportunisticShoot0001", tree, unit);
      SequenceNode ghostedDamageSeq = new SequenceNode("bt_ghosted_damage", tree, unit);
      ghostedDamageSeq.AddChild(canDoSigDamageGhosted);
      ghostedDamageSeq.AddChild(shootGhostedDamage);

      SelectorNode ghostedShootSelector = new SelectorNode("bt_ghosted_shoot_selector", tree, unit);
      ghostedShootSelector.AddChild(ghostedPipsSeq);
      ghostedShootSelector.AddChild(ghostedDamageSeq);

      SequenceNode whenGhostedSeq = new SequenceNode("bt_when_ghosted", tree, unit);
      whenGhostedSeq.AddChild(hasEcmGhosted1);
      whenGhostedSeq.AddChild(ghostedShootSelector);

      HasECMGhostedStateNode hasEcmGhosted2 = new HasECMGhostedStateNode("bt_hasECMGhostState0001", tree, unit);
      InverterNode notGhosted = new InverterNode("bt_not_ghosted", tree, unit);
      notGhosted.AddChild(hasEcmGhosted2);
      OpportunisticRangedAttackNode shootNormal = new OpportunisticRangedAttackNode("bt_opportunisticShoot0002", tree, unit);
      SequenceNode whenNotGhostedSeq = new SequenceNode("bt_when_not_ghosted", tree, unit);
      whenNotGhostedSeq.AddChild(notGhosted);
      whenNotGhostedSeq.AddChild(shootNormal);

      SelectorNode ecmFireSelector = new SelectorNode("bt_ecm_fire_selector", tree, unit);
      ecmFireSelector.AddChild(whenGhostedSeq);
      ecmFireSelector.AddChild(whenNotGhostedSeq);

      SequenceNode opportunisticFire = new SequenceNode("bt_opportunistic_fire", tree, unit);
      opportunisticFire.AddChild(allowAttack);
      opportunisticFire.AddChild(attackAvailable);
      opportunisticFire.AddChild(sortEnemiesByThreat);
      opportunisticFire.AddChild(useNormalToHit);
      opportunisticFire.AddChild(priorityAttack);
      opportunisticFire.AddChild(ecmFireSelector);

      // --- 4b. Unfiltered opportunistic fire fallback ---
      // If filterRecentAttackers narrowed enemyUnits to an out-of-range/LOS attacker, still shoot
      // any other valid visible/spotted hostile rather than wasting the attack phase on a brace.
      IsBVTrueNode allowAttackAny = new IsBVTrueNode("bt_allowAttackAny0000", tree, unit, BehaviorVariableName.Bool_AllowAttack);
      IsAttackAvailableForUnitNode attackAvailableAny = new IsAttackAvailableForUnitNode("bt_attackAvailableAny0000", tree, unit);
      FindDetectedEnemiesNode refreshEnemiesForAnyFire = new FindDetectedEnemiesNode("bt_findDetectedEnemiesAny0000", tree, unit);
      SortEnemiesByThreatNode sortEnemiesByThreatAny = new SortEnemiesByThreatNode("bt_sortEnemiesByThreatAny0000", tree, unit);
      UseNormalToHitThreshold useNormalToHitAny = new UseNormalToHitThreshold("bt_useNormalToHitThresholdAny0000", tree, unit);

      HasECMGhostedStateNode hasEcmGhostedAny1 = new HasECMGhostedStateNode("bt_hasECMGhostStateAny0000", tree, unit);
      HasMinimumStealthPipsNode hasMinStealthPipsAny = new HasMinimumStealthPipsNode("bt_hasMinimumStealthPipsAny0000", tree, unit);
      OpportunisticRangedAttackNode shootGhostedPipsAny = new OpportunisticRangedAttackNode("bt_opportunisticShootAny0000", tree, unit);
      SequenceNode ghostedPipsAnySeq = new SequenceNode("bt_ghosted_pips_any", tree, unit);
      ghostedPipsAnySeq.AddChild(hasMinStealthPipsAny);
      ghostedPipsAnySeq.AddChild(shootGhostedPipsAny);

      CanDoSignificantDamageWhileGhostedNode canDoSigDamageGhostedAny = new CanDoSignificantDamageWhileGhostedNode("bt_canDoSigDamageGhostedAny0000", tree, unit);
      OpportunisticRangedAttackNode shootGhostedDamageAny = new OpportunisticRangedAttackNode("bt_opportunisticShootAny0001", tree, unit);
      SequenceNode ghostedDamageAnySeq = new SequenceNode("bt_ghosted_damage_any", tree, unit);
      ghostedDamageAnySeq.AddChild(canDoSigDamageGhostedAny);
      ghostedDamageAnySeq.AddChild(shootGhostedDamageAny);

      SelectorNode ghostedShootAnySelector = new SelectorNode("bt_ghosted_shoot_any_selector", tree, unit);
      ghostedShootAnySelector.AddChild(ghostedPipsAnySeq);
      ghostedShootAnySelector.AddChild(ghostedDamageAnySeq);

      SequenceNode whenGhostedAnySeq = new SequenceNode("bt_when_ghosted_any", tree, unit);
      whenGhostedAnySeq.AddChild(hasEcmGhostedAny1);
      whenGhostedAnySeq.AddChild(ghostedShootAnySelector);

      HasECMGhostedStateNode hasEcmGhostedAny2 = new HasECMGhostedStateNode("bt_hasECMGhostStateAny0001", tree, unit);
      InverterNode notGhostedAny = new InverterNode("bt_not_ghosted_any", tree, unit);
      notGhostedAny.AddChild(hasEcmGhostedAny2);
      OpportunisticRangedAttackNode shootNormalAny = new OpportunisticRangedAttackNode("bt_opportunisticShootAny0002", tree, unit);
      SequenceNode whenNotGhostedAnySeq = new SequenceNode("bt_when_not_ghosted_any", tree, unit);
      whenNotGhostedAnySeq.AddChild(notGhostedAny);
      whenNotGhostedAnySeq.AddChild(shootNormalAny);

      SelectorNode ecmFireAnySelector = new SelectorNode("bt_ecm_fire_any_selector", tree, unit);
      ecmFireAnySelector.AddChild(whenGhostedAnySeq);
      ecmFireAnySelector.AddChild(whenNotGhostedAnySeq);

      SequenceNode opportunisticFireAny = new SequenceNode("bt_opportunistic_fire_any", tree, unit);
      opportunisticFireAny.AddChild(allowAttackAny);
      opportunisticFireAny.AddChild(attackAvailableAny);
      opportunisticFireAny.AddChild(refreshEnemiesForAnyFire);
      opportunisticFireAny.AddChild(sortEnemiesByThreatAny);
      opportunisticFireAny.AddChild(useNormalToHitAny);
      opportunisticFireAny.AddChild(ecmFireAnySelector);

      // --- 5. Sensor Lock fallback (refreshes candidates after priorityAttack filtering) ---
      ClearSensorLockNode clearSensorLockPre = new ClearSensorLockNode("bt_clearSensorLock0000", tree, unit);
      IsAttackAvailableForUnitNode attackAvailableForLock = new IsAttackAvailableForUnitNode("bt_attackAvailable0001", tree, unit);
      HasSensorLockAbilityNode hasSensorLockAbility = new HasSensorLockAbilityNode("bt_hasSensorLockAbility0000", tree, unit);
      FindDetectedEnemiesNode refreshEnemiesForLock = new FindDetectedEnemiesNode("bt_findDetectedEnemies0001", tree, unit);
      HasSensorLockTargetNode hasSensorLockTarget = new HasSensorLockTargetNode("bt_hasSensorLockTarget0000", tree, unit);
      SortEnemiesBySensorLockQualityNode sortByLockQuality = new SortEnemiesBySensorLockQualityNode("bt_sortEnemiesBySensorLockQuality0000", tree, unit);
      RecordHighestPriorityEnemyAsSensorLockTargetNode recordLockTarget = new RecordHighestPriorityEnemyAsSensorLockTargetNode("bt_recordSensorLockTarget0000", tree, unit);
      SetMoodNode setAggressiveMood = new SetMoodNode("bt_setMood0000", tree, unit, AIMood.Aggressive);
      SensorLockRecordedSensorLockTargetNode executeSensorLock = new SensorLockRecordedSensorLockTargetNode("bt_sensorLockTarget0000", tree, unit);
      ClearSensorLockNode clearSensorLockPost = new ClearSensorLockNode("bt_clearSensorLock0001", tree, unit);

      SequenceNode sensorLockFallback = new SequenceNode("bt_sensor_lock_fallback", tree, unit);
      sensorLockFallback.AddChild(clearSensorLockPre);
      sensorLockFallback.AddChild(attackAvailableForLock);
      sensorLockFallback.AddChild(hasSensorLockAbility);
      sensorLockFallback.AddChild(refreshEnemiesForLock);
      sensorLockFallback.AddChild(hasSensorLockTarget);
      sensorLockFallback.AddChild(sortByLockQuality);
      sensorLockFallback.AddChild(recordLockTarget);
      sensorLockFallback.AddChild(setAggressiveMood);
      sensorLockFallback.AddChild(executeSensorLock);
      sensorLockFallback.AddChild(clearSensorLockPost);

      // --- Combine combat response ---
      SelectorNode chooseCombatAction = new SelectorNode("bt_choose_combat_action", tree, unit);
      chooseCombatAction.AddChild(ifOverheatedMaybeBrace);
      chooseCombatAction.AddChild(reactToBeingUnsteady);
      chooseCombatAction.AddChild(opportunisticFire);
      chooseCombatAction.AddChild(opportunisticFireAny);
      chooseCombatAction.AddChild(sensorLockFallback);

      LanceDetectsEnemiesNode lanceDetectsEnemies = new LanceDetectsEnemiesNode("bt_lanceDetectsEnemies0000", tree, unit);
      FindDetectedEnemiesNode findDetectedEnemies = new FindDetectedEnemiesNode("bt_findDetectedEnemies0000", tree, unit);

      SequenceNode combatResponse = new SequenceNode("bt_combat_response", tree, unit);
      combatResponse.AddChild(lanceDetectsEnemies);
      combatResponse.AddChild(findDetectedEnemies);
      combatResponse.AddChild(chooseCombatAction);

      // --- Post-move or blocked-move action (only while unit-local route is still incomplete!) ---
      UnitHasCompletedRouteNode unitCompletedAfterMove = new UnitHasCompletedRouteNode("bt_unitHasCompletedRoute0001", tree, unit);
      InverterNode stillIncompleteAfterMove = new InverterNode("bt_still_incomplete_after_move", tree, unit);
      stillIncompleteAfterMove.AddChild(unitCompletedAfterMove);

      BraceNode terminalMarchBrace = new BraceNode("bt_terminal_march_brace", tree, unit);

      SelectorNode actOrBrace = new SelectorNode("bt_act_or_brace", tree, unit);
      actOrBrace.AddChild(combatResponse);
      actOrBrace.AddChild(terminalMarchBrace);

      SequenceNode postMoveOrBlocked = new SequenceNode("bt_post_move_or_blocked", tree, unit);
      postMoveOrBlocked.AddChild(stillIncompleteAfterMove);
      postMoveOrBlocked.AddChild(actOrBrace);

      // --- Outer breakthrough_advance gate ---
      SelectorNode turnAction = new SelectorNode("bt_breakthrough_turn_action", tree, unit);
      turnAction.AddChild(march);
      turnAction.AddChild(postMoveOrBlocked);

      UnitHasRouteNode unitHasRoute = new UnitHasRouteNode("bt_unitHasRoute0000", tree, unit);
      UnitCanPatrolRouteNode unitCanPatrol = new UnitCanPatrolRouteNode("bt_unitCanPatrolRoute0000", tree, unit);
      UnitHasCompletedRouteNode unitHasCompleted = new UnitHasCompletedRouteNode("bt_unitHasCompletedRoute0000", tree, unit);
      InverterNode unitNotCompleted = new InverterNode("bt_unit_not_completed_route", tree, unit);
      unitNotCompleted.AddChild(unitHasCompleted);

      SequenceNode breakthroughAdvance = new SequenceNode("breakthrough_advance", tree, unit);
      breakthroughAdvance.AddChild(unitHasRoute);
      breakthroughAdvance.AddChild(unitCanPatrol);
      breakthroughAdvance.AddChild(unitNotCompleted);
      breakthroughAdvance.AddChild(turnAction);

      return breakthroughAdvance;
    }
  }
}
