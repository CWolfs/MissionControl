using UnityEngine;

using System.Collections.Generic;

using BattleTech;
using BattleTech.Data;

namespace MissionControl.EncounterFactories {
  public static class EncounterLayerFactory {
    public static EncounterLayerData CreateEncounterLayer(Contract contract) {
      EncounterLayer_MDD encounterLayerMDD = MissionControl.Instance.EncounterLayerMDD;

      GameObject encounterLayerGo = new GameObject(encounterLayerMDD.Name);
      EncounterLayerData encounterLayer = encounterLayerGo.AddComponent<EncounterLayerData>();
      encounterLayer.encounterObjectGuid = contract.encounterObjectGuid;
      encounterLayer.encounterName = MissionControl.Instance.CurrentContractTypeValue.Name;
      encounterLayer.encounterDescription = MissionControl.Instance.EncounterLayerMDD.Description;
      encounterLayer.EDITOR_SetSupportedContractTypeID(MissionControl.Instance.CurrentContractTypeValue.Name);
      encounterLayer.version = MissionControl.Instance.CurrentContractTypeValue.Version;

      // Load terrain metadata, incline mesh, and initialise one clean encounter cell grid directly on the layer
      List<EncounterLayerIdentifier> layerIdList = UnityGameInstance.BattleTechGame.Combat.MapMetaData.encounterLayerIdentifierList;
      EncounterLayerIdentifier donorLayerId = (layerIdList != null && layerIdList.Count > 0) ? layerIdList[0] : null;
      encounterLayer.LoadMapData(donorLayerId, UnityGameInstance.BattleTechGame.DataManager);

      encounterLayerGo.AddComponent<PlotOverride>();

      return encounterLayer;
    }
  }
}