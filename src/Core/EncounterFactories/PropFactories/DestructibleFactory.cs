using UnityEngine;

using System;
using System.Linq;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Rendering;

using MissionControl.Data;
using MissionControl.Utils;

namespace MissionControl.EncounterFactories {
  public class DestructibleFactory : PropFactory {
    private PropDestructibleFlimsyDef PropFlimsyDef { get; set; }

    private GameObject destructibleFlimsyGroupGO;

    public DestructibleFactory() { }

    public DestructibleFactory(PropDestructibleFlimsyDef propFlimsyDef) {
      PropFlimsyDef = propFlimsyDef;
    }

    private GameObject CreateGameObject(GameObject parent, string name = null) {
      GameObject gameObject = new GameObject((name == null) ? "CustomName" : name);
      gameObject.transform.SetParent(parent.transform, false);

      return gameObject;
    }

    public GameObject CreateDestructibleFlimsyGroup(string name, GameObject parent) {
      if (Main.Settings.DebugMode) Main.Logger.LogDebug("[BuildingFactory.CreateFlimsyGroup] About to create flimsy group " + name);
      this.destructibleFlimsyGroupGO = CreateGameObject(parent, $"DestructibleFlimsyGroup_{name}");
      destructibleFlimsyGroupGO.SetActive(false);

      destructibleFlimsyGroupGO.AddComponent<SnapToTerrain>();
      this.destructibleFlimsyGroupGO.AddComponent<DestructibleFlimsyGroup>();

      destructibleFlimsyGroupGO.SetActive(true);
      return this.destructibleFlimsyGroupGO;
    }

    public GameObject CreateDestructible(GameObject parentGO, string name) {
      PropModelDef propModelDef = PropFlimsyDef.GetPropModelDef();

      DestructibleFlimsyGroup destructibleFlimsyGroup = parentGO.GetComponent<DestructibleFlimsyGroup>();

      GameObject destructibleGO = CreateGameObject(parentGO, $"Destructible_{name}");
      destructibleGO.SetActive(false);

      // CreateColAndLODs(destructibleGO, propModelDef);
      if (CreateDestructibleFlimsy(destructibleGO, PropFlimsyDef) == null) {
        destructibleGO.transform.SetParent(null, false);
        MonoBehaviour.Destroy(destructibleGO);
        return null;
      }

      DestructibleObject destructibleObject = destructibleGO.AddComponent<DestructibleObject>();
      destructibleObject.destructType = DestructibleObject.DestructType.flimsyGroup;
      destructibleObject.structSize = propModelDef.DestructibleSize;  // TODO: Check if this should change for destructible flimsies - always a certain size?
      destructibleObject.structMaterial = propModelDef.DestructibleMaterial;
      destructibleObject.flimsyDestructType = propModelDef.FlimsyDestructibleType; // TODO: Check if this should change for destructible flimsies - always a certain size?
      destructibleObject.dependentPersistentFX = new List<GameObject>();
      destructibleObject.embeddedFlimsyChildren = new List<DestructibleObject>();
      destructibleObject.damageAssetGroup = GetRandomDamageAssetGroup();
      destructibleObject.decalObjects = new List<GameObject>();
      destructibleObject.decalSpawners = new List<BTDecalSpawner>();
      destructibleObject.destructibleFlimsyGroup = destructibleFlimsyGroup;
      destructibleObject.destructList = destructibleObject.GetComponentsInChildren<DestructibleObject>().ToList();

      // Setup LOD Group
      LODGroup lodGroup = SetupLODGroup(destructibleGO);

      destructibleGO.transform.localScale = propModelDef.Scale.Value; // Sets the Model's scale
      destructibleGO.SetActive(true);
      return destructibleGO;
    }

    private GameObject CreateDestructibleFlimsy(GameObject flimsyParentGO, PropDestructibleFlimsyDef propFlimsyDef) {
      PropModelDef propModelDef = propFlimsyDef.GetPropModelDef();

      if (Main.Settings.DebugMode) Main.Logger.LogDebug("[BuildingFactory.CreateFlimsy] About to create flimsy " + propFlimsyDef.Key);
      GameObject flimsyGO = CreateGameObject(flimsyParentGO, $"Destructible_{propFlimsyDef.Key}");
      flimsyGO.SetActive(false);

      MeshFilter mf = flimsyGO.AddComponent<MeshFilter>();
      flimsyGO.AddComponent<MeshRenderer>();

      Rigidbody rb = flimsyGO.AddComponent<Rigidbody>();
      rb.mass = propFlimsyDef.Mass;

      BoxCollider boxCollider = flimsyGO.AddComponent<BoxCollider>();

      DestructibleObject destructibleObject = flimsyGO.AddComponent<DestructibleObject>();
      destructibleObject.isFlimsy = true;
      destructibleObject.flimsyGroupChild = true;
      destructibleObject.destructType = DestructibleObject.DestructType.flimsyChild;
      destructibleObject.structSize = propModelDef.DestructibleSize;
      destructibleObject.flimsyDestructType = propModelDef.FlimsyDestructibleType;
      destructibleObject.structMaterial = propModelDef.DestructibleMaterial;
      destructibleObject.dependentPersistentFX = new List<GameObject>();
      destructibleObject.pieceSize = ResolvePieceSize(propModelDef.DestructibleSize);

      if (!AttachFlimsyMesh(flimsyGO, propFlimsyDef)) {
        flimsyGO.transform.SetParent(null, false);
        MonoBehaviour.Destroy(flimsyGO);
        return null;
      }
      CalculateBounds(mf, boxCollider);
      ConfigureLargePieceCollapse(destructibleObject, boxCollider, propModelDef, propFlimsyDef, propModelDef.Scale.Value);
      GameObject lightsParentGO = CreatePropLights(flimsyGO, propModelDef);
      if (lightsParentGO != null) {
        destructibleObject.dependentPersistentFX.Add(lightsParentGO);
      }

      flimsyGO.transform.localPosition = propFlimsyDef.Position;
      flimsyGO.transform.localEulerAngles = propFlimsyDef.Rotation;

      if (propFlimsyDef.AllowModelMeshOffsets && propModelDef.MeshOffsets.ContainsKey("LOD0")) {
        flimsyGO.transform.localPosition += propModelDef.MeshOffsets["LOD0"];
      }

      flimsyGO.SetActive(true);
      return flimsyGO;
    }

    private bool AttachFlimsyMesh(GameObject flimsyGO, PropDestructibleFlimsyDef flimsyDef) {
      PropModelDef propModelDef = flimsyDef.GetPropModelDef();
      Mesh flimsyLOD0Mesh = ResolveMesh(propModelDef, $"{propModelDef.MeshName}_LOD0", "LOD0", isFlimsyBase: false);
      if (flimsyLOD0Mesh == null) {
        flimsyLOD0Mesh = ResolveMesh(propModelDef, propModelDef.MeshName, "Flimsy", isFlimsyBase: true);
      }

      if (flimsyLOD0Mesh == null) {
        Main.Logger.LogError($"[DestructibleFactory.AttachFlimsyMesh] Could not resolve flimsy mesh '{propModelDef.MeshName}' for '{propModelDef.Key}'");
        return false;
      }

      MeshFilter flimsyLOD0MF = flimsyGO.GetComponent<MeshFilter>();
      MeshRenderer flimsyLOD0MR = flimsyGO.GetComponent<MeshRenderer>();

      Material[] materials = BuildMaterialsForRenderer(flimsyLOD0Mesh, propModelDef, propModelDef.Materials, placeholderMaterial);
      flimsyLOD0MR.sharedMaterials = materials;
      flimsyLOD0MF.sharedMesh = flimsyLOD0Mesh;
      return true;
    }

    private static readonly Dictionary<DestructibleObject, PropDestructibleFlimsyDef> pendingLargePieceDefs = new Dictionary<DestructibleObject, PropDestructibleFlimsyDef>();

    public static void ClearPendingLargePieceDefs() {
      pendingLargePieceDefs.Clear();
    }

    public static void UpdateLargePieceCollapse(GameObject destructibleGO, PropDestructibleFlimsyDef propFlimsyDef) {
      if (destructibleGO == null || propFlimsyDef == null) return;
      PropModelDef propModelDef = propFlimsyDef.GetPropModelDef();
      if (propModelDef == null) return;

      DestructibleObject[] children = destructibleGO.GetComponentsInChildren<DestructibleObject>(true);
      foreach (DestructibleObject child in children) {
        if (child == null || child.destructType != DestructibleObject.DestructType.flimsyChild) continue;
        BoxCollider boxCollider = child.GetComponent<BoxCollider>();
        if (boxCollider == null) continue;
        pendingLargePieceDefs[child] = propFlimsyDef;
        ConfigureLargePieceCollapse(child, boxCollider, propModelDef, propFlimsyDef, child.transform.lossyScale);
      }
    }

    public static void RefreshLargePieceCollapseInHierarchy(GameObject root) {
      if (root == null || pendingLargePieceDefs.Count == 0) return;

      DestructibleObject[] children = root.GetComponentsInChildren<DestructibleObject>(true);
      foreach (DestructibleObject child in children) {
        if (child == null || !pendingLargePieceDefs.TryGetValue(child, out PropDestructibleFlimsyDef propFlimsyDef)) continue;
        PropModelDef propModelDef = propFlimsyDef?.GetPropModelDef();
        BoxCollider boxCollider = child.GetComponent<BoxCollider>();
        if (propModelDef == null || boxCollider == null) continue;
        ConfigureLargePieceCollapse(child, boxCollider, propModelDef, propFlimsyDef, child.transform.lossyScale);
      }
    }

    public static DestructibleObject.PieceSize ResolvePieceSize(DestructibleObject.DestructibleSize size) {
      switch (size) {
        case DestructibleObject.DestructibleSize.medium: return DestructibleObject.PieceSize.medium;
        case DestructibleObject.DestructibleSize.large: return DestructibleObject.PieceSize.large;
        case DestructibleObject.DestructibleSize.huge: return DestructibleObject.PieceSize.huge;
        default: return DestructibleObject.PieceSize.small;
      }
    }

    // Bulky single-mesh flimsies (bunkers, huts, large containers, foundations) look floaty if launched intact as a rigidbody.
    // Marking them as isLargePiece routes SimpleFlimsyCollapse through vanilla's instant-disable + pooled debris burst VFX.
    private static void ConfigureLargePieceCollapse(
      DestructibleObject destructibleObject,
      BoxCollider boxCollider,
      PropModelDef propModelDef,
      PropDestructibleFlimsyDef propFlimsyDef,
      Vector3 effectiveScale) {
      if (destructibleObject == null || boxCollider == null) return;

      Vector3 worldSize = new Vector3(
        Mathf.Abs(boxCollider.size.x * effectiveScale.x),
        Mathf.Abs(boxCollider.size.y * effectiveScale.y),
        Mathf.Abs(boxCollider.size.z * effectiveScale.z));
      float volume = worldSize.x * worldSize.y * worldSize.z;
      float footprint = worldSize.x * worldSize.z;

      bool isLarge = propFlimsyDef.IsLargePiece.HasValue
        ? propFlimsyDef.IsLargePiece.Value
        : (volume >= 100f && footprint >= 25f);

      destructibleObject.isLargePiece = isLarge;

      DestructibleObject.PieceSize pieceSize = ResolvePieceSize(propModelDef.DestructibleSize);
      if (isLarge) {
        if (volume >= 1000f && pieceSize < DestructibleObject.PieceSize.large) {
          pieceSize = DestructibleObject.PieceSize.large;
        } else if (volume >= 200f && pieceSize < DestructibleObject.PieceSize.medium) {
          pieceSize = DestructibleObject.PieceSize.medium;
        }
      }
      destructibleObject.pieceSize = pieceSize;
    }
  }
}