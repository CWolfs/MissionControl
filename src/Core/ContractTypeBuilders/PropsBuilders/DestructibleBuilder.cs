using UnityEngine;

using MissionControl.Data;
using MissionControl.EncounterFactories;

using BTAssetReader.Unity;

using Newtonsoft.Json.Linq;

using System.Collections.Generic;

namespace MissionControl.ContractTypeBuilders {
  public class DestructibleBuilder : NodeBuilder {
    private ContractTypeBuilder contractTypeBuilder;
    private JObject destructibleGroup;

    private string destructibleGroupName;
    private JObject position;
    private JObject rotation;
    private JObject scale;
    private JArray props;

    public GameObject Parent { get; set; }

    public DestructibleBuilder(ContractTypeBuilder contractTypeBuilder, JObject destructibleGroup, GameObject parent) {
      this.contractTypeBuilder = contractTypeBuilder;
      this.destructibleGroup = destructibleGroup;

      destructibleGroupName = destructibleGroup["Name"].ToString();
      position = destructibleGroup.ContainsKey("Position") ? (JObject)destructibleGroup["Position"] : null;
      rotation = destructibleGroup.ContainsKey("Rotation") ? (JObject)destructibleGroup["Rotation"] : null;
      scale = destructibleGroup.ContainsKey("Scale") ? (JObject)destructibleGroup["Scale"] : null;
      props = destructibleGroup.ContainsKey("Props") ? (JArray)destructibleGroup["Props"] : null;

      Parent = parent;
    }

    public override void Build() {
      // Build the group parent and apply its transform before children so both Local and World child positions resolve accurately
      DestructibleFactory destructibleGroupFactory = new DestructibleFactory();
      GameObject destructibleGroupGO = destructibleGroupFactory.CreateDestructibleFlimsyGroup(destructibleGroupName, Parent);

      if (destructibleGroupGO != null) {
        if (this.position != null) {
          SetPosition(destructibleGroupGO, this.position, exactPosition: true);
        }

        if (this.rotation != null) {
          SetRotation(destructibleGroupGO, this.rotation);
        }

        if (this.scale != null) {
          SetScale(destructibleGroupGO, this.scale);
        }
      }

      // Build all the flimsy destructibles
      if (props != null) {
        foreach (JObject prop in props.Children<JObject>()) {
          string type = prop["Type"].ToString();

          switch (type) {
            case "Building": {
              string buildingName = prop["Name"].ToString();
              string buildingKey = prop["Key"].ToString();
              string customName = prop.ContainsKey("CustomName") ? prop["CustomName"].ToString() : null;
              int customStructurePoints = prop.ContainsKey("CustomStructurePoints") ? (int)prop["CustomStructurePoints"] : 0;
              JObject position = prop.ContainsKey("Position") ? (JObject)prop["Position"] : null;
              JObject rotation = prop.ContainsKey("Rotation") ? (JObject)prop["Rotation"] : null;
              JObject scale = prop.ContainsKey("Scale") ? (JObject)prop["Scale"] : null;

              if (!DataManager.Instance.BuildingDefs.ContainsKey(buildingKey)) {
                Main.Logger.LogError($"[DestructibleBuilder.Build] No building exists with key '{buildingKey}'. Check a PropBuildingDef exists with that key in the 'props/buildings' folder");
                continue;
              }

              PropBuildingDef propBuildingDef = DataManager.Instance.BuildingDefs[buildingKey];
              BuildingFactory buildingFactory = new BuildingFactory(propBuildingDef, null, new List<string>(), customName, customStructurePoints);

              GameObject buildingContainerGO = new GameObject($"BuildingContainer_{buildingName}");
              buildingContainerGO.transform.SetParent(destructibleGroupGO.transform, false);

              buildingFactory.CreateBuilding(buildingContainerGO, $"Building_{propBuildingDef.Key}", DestructibleObject.DestructType.flimsyStruct);

              if (position != null) {
                SetPosition(buildingContainerGO, position, exactPosition: true);
              }

              if (rotation != null) {
                SetRotation(buildingContainerGO, rotation);
              }

              if (scale != null) {
                SetScale(buildingContainerGO, scale);
              }

              PropFoundationSpec bldgFoundation = PropFoundationManager.ParseFoundation(prop);
              bool clearBldgTrees = PropTreeExclusionManager.ParseClearTrees(prop);
              if ((bldgFoundation != null && bldgFoundation.IsActive) || clearBldgTrees) {
                PropModelDef modelDef = propBuildingDef.GetPropModelDef();
                bool isCenterPivot = modelDef != null && modelDef.GetEffectivePivotMode(isFlimsyBase: false) == MeshPivotMode.Center;
                if (bldgFoundation != null && bldgFoundation.IsActive) {
                  PropFoundationManager.Register(buildingContainerGO, bldgFoundation, isCenterPivot);
                }
                if (clearBldgTrees) {
                  PropTreeExclusionManager.Register(buildingContainerGO, isCenterPivot, bldgFoundation);
                }
              }

              break;
            }
            case "Destructible": {
              string destructibleName = prop["Name"].ToString();
              string destructibleKey = prop["Key"].ToString();
              JObject position = prop.ContainsKey("Position") ? (JObject)prop["Position"] : null;
              JObject rotation = prop.ContainsKey("Rotation") ? (JObject)prop["Rotation"] : null;
              JObject scale = prop.ContainsKey("Scale") ? (JObject)prop["Scale"] : null;

              if (!DataManager.Instance.DestructibleDefs.ContainsKey(destructibleKey)) {
                Main.Logger.LogError($"[DestructibleBuilder.Build] No destructible exists with key '{destructibleKey}'. Check a PropDestructionDef exists with that key in the 'props/destructible' folder");
                continue;
              }

              PropDestructibleFlimsyDef propDestructibleDef = DataManager.Instance.DestructibleDefs[destructibleKey];
              DestructibleFactory destructibleFactory = new DestructibleFactory(propDestructibleDef);

              GameObject destructibleGO = destructibleFactory.CreateDestructible(destructibleGroupGO, propDestructibleDef.Key);
              if (destructibleGO == null) {
                continue;
              }

              if (position != null) {
                SetPosition(destructibleGO, position, exactPosition: true);
              }

              if (rotation != null) {
                SetRotation(destructibleGO, rotation);
              }

              if (scale != null) {
                SetScale(destructibleGO, scale);
              }

              DestructibleFactory.UpdateLargePieceCollapse(destructibleGO, propDestructibleDef);

              PropFoundationSpec flimsyFoundation = PropFoundationManager.ParseFoundation(prop);
              bool clearFlimsyTrees = PropTreeExclusionManager.ParseClearTrees(prop);
              if ((flimsyFoundation != null && flimsyFoundation.IsActive) || clearFlimsyTrees) {
                PropModelDef modelDef = propDestructibleDef.GetPropModelDef();
                bool isCenterPivot = modelDef != null && modelDef.GetEffectivePivotMode(isFlimsyBase: true) == MeshPivotMode.Center;
                bool hasFp = PropFoundationMesh.TryMeasureLocalFootprint(destructibleGO, isCenterPivot, out PropLocalFootprint fp);

                if (flimsyFoundation != null && flimsyFoundation.IsActive && hasFp) {
                  // Sibling anchor stays on the ground even when the flimsy is crushed/hidden
                  GameObject anchorGO = new GameObject($"FoundationAnchor_{destructibleName}");
                  anchorGO.transform.SetParent(destructibleGroupGO.transform, false);
                  anchorGO.transform.localPosition = destructibleGO.transform.localPosition;
                  anchorGO.transform.localRotation = destructibleGO.transform.localRotation;
                  anchorGO.transform.localScale = destructibleGO.transform.localScale;
                  anchorGO.layer = destructibleGO.layer;
                  PropFoundationManager.Register(anchorGO, flimsyFoundation, isCenterPivot, presetFootprint: fp);
                }

                if (clearFlimsyTrees) {
                  PropTreeExclusionManager.Register(destructibleGO, isCenterPivot, flimsyFoundation, presetFootprint: hasFp ? (PropLocalFootprint?)fp : null);
                }
              }

              break;
            }
          }
        }
      }

      DestructibleFlimsyGroup destructibleFlimsyGroup = destructibleGroupGO.GetComponent<DestructibleFlimsyGroup>();
      if (destructibleFlimsyGroup != null) destructibleFlimsyGroup.BakeDestructionAssets();

      BuildingFactory.SyncAllDestructionParents(destructibleGroupGO);
    }
  }
}