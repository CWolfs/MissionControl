using UnityEngine;

using BattleTech.Framework;

using MissionControl.EncounterNodes.CombatStates;

namespace MissionControl.EncounterFactories {
  public static class CombatStateFactory {
    private static GameObject CreateGameObject(GameObject parent, string name = null) {
      GameObject go = new GameObject(name ?? "CombatState");
      go.transform.parent = parent.transform;
      go.transform.localPosition = Vector3.zero;

      return go;
    }

    public static DisablePilotDeathGameLogic CreateDisablePilotDeath(GameObject parent, string name, string guid, bool disableInjuries) {
      GameObject disablePilotDeathGameObject = CreateGameObject(parent, name);

      DisablePilotDeathGameLogic disablePilotDeathGameLogic = disablePilotDeathGameObject.AddComponent<DisablePilotDeathGameLogic>();
      disablePilotDeathGameLogic.encounterObjectGuid = guid;
      disablePilotDeathGameLogic.DisableInjuries = disableInjuries;

      return disablePilotDeathGameLogic;
    }

    public static MissionControlAutoCompleteGameLogic CreateAutoComplete(
      GameObject parent,
      string name,
      string guid,
      bool overrideDialogueWhenAutoComplete,
      string overrideDialogueGuid,
      bool overwriteMissionCompleteDialogue
    ) {
      GameObject autoCompleteGo = CreateGameObject(parent, name ?? "AutoComplete");

      MissionControlAutoCompleteGameLogic autoComplete = autoCompleteGo.AddComponent<MissionControlAutoCompleteGameLogic>();
      autoComplete.encounterObjectGuid = guid;
      autoComplete.inheritStateFromParent = true;
      autoComplete.overrideDialogueWhenAutoComplete = overrideDialogueWhenAutoComplete;
      autoComplete.overrideAutoCompleteDialogueId = overrideDialogueWhenAutoComplete
        ? (overrideDialogueGuid ?? "")
        : AutoCompleteGameLogic.NO_DIALOGUE;
      autoComplete.overwriteMissionCompleteWhenAutoComplete = overwriteMissionCompleteDialogue;

      return autoComplete;
    }

    public static CarryOverLanceStateGameLogic CreateCarryOverLanceState(
      GameObject parent,
      string name,
      string guid,
      bool keepArmour,
      bool keepStructureAndLimbs,
      bool keepComponentDamage,
      bool keepAmmo,
      bool keepHeat,
      bool keepPilotInjuries,
      bool onlyIfSameDay
    ) {
      GameObject carryOverGo = CreateGameObject(parent, name ?? "CombatState_CarryOverLanceState");

      CarryOverLanceStateGameLogic carryOver = carryOverGo.AddComponent<CarryOverLanceStateGameLogic>();
      carryOver.encounterObjectGuid = guid;
      carryOver.KeepArmour = keepArmour;
      carryOver.KeepStructureAndLimbs = keepStructureAndLimbs;
      carryOver.KeepComponentDamage = keepComponentDamage;
      carryOver.KeepAmmo = keepAmmo;
      carryOver.KeepHeat = keepHeat;
      carryOver.KeepPilotInjuries = keepPilotInjuries;
      carryOver.OnlyIfSameDay = onlyIfSameDay;

      return carryOver;
    }
  }
}
