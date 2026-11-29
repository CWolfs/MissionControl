using BattleTech;
using BattleTech.Framework;

using HBS.Util;

namespace MissionControl.EncounterNodes.CombatStates {
  public class MissionControlAutoCompleteGameLogic : AutoCompleteGameLogic {
    public bool HasFired { get; set; } = false;

    public override void AlwaysInit(CombatGameState combat) {
      base.AlwaysInit(combat);
      messageMemory.TrackMethod(MessageCenterMessageType.OnObjectiveActivated, OnObjectiveStatusChanged);
      messageMemory.TrackMethod(MessageCenterMessageType.OnObjectiveUpdated, OnObjectiveStatusChanged);
    }

    public override void SubscribeToMessages(bool shouldAdd) {
      base.SubscribeToMessages(shouldAdd);
      messageMemory.Subscribe(MessageCenterMessageType.OnObjectiveActivated, OnObjectiveStatusChanged, shouldAdd);
      messageMemory.Subscribe(MessageCenterMessageType.OnObjectiveUpdated, OnObjectiveStatusChanged, shouldAdd);
    }

    public override void OnEnterActive() {
      base.OnEnterActive();

      // Re-evaluate immediately upon entering Active so objectives that already reached
      // the requested status before this chunk activated are not missed.
      if (!HasFired) {
        QueueCheckAutoComplete();
      }
    }

    private void OnObjectiveStatusChanged(MessageCenterMessage message) {
      if (!HasFired) {
        QueueCheckAutoComplete();
      }
    }

    public override int Size() {
      return base.Size() + HBS.Util.Serialization.STORAGE_SPACE_BOOL;
    }

    public override void Save(SerializationStream stream) {
      base.Save(stream);
      stream.PutBool(HasFired);
    }

    public override void Load(SerializationStream stream) {
      base.Load(stream);
      HasFired = stream.GetBool();
    }
  }
}
