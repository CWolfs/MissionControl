using UnityEngine;

using System;
using System.Collections.Generic;

namespace MissionControl.Data {
  public class AssetBundleLoader {
    public static Dictionary<string, AssetBundle> AssetBundles { get; set; } = new Dictionary<string, AssetBundle>(); // General
    public static Dictionary<string, AssetBundle> PropAssetBundles { get; set; } = new Dictionary<string, AssetBundle>(); // Props
    private static readonly Dictionary<AssetBundle, Dictionary<(Type, string), UnityEngine.Object>> LoadedAssetCache = new Dictionary<AssetBundle, Dictionary<(Type, string), UnityEngine.Object>>();

    public static bool HasAlreadyLoadedBundle(string bundleName) {
      if (string.IsNullOrEmpty(bundleName)) return false;
      if (AssetBundles.TryGetValue(bundleName, out AssetBundle generalBundle) && generalBundle != null) return true;
      if (PropAssetBundles.TryGetValue(bundleName, out AssetBundle propBundle) && propBundle != null) return true;

      return false;
    }

    public static AssetBundle LoadBundle(string bundleName) {
      if (string.IsNullOrEmpty(bundleName)) return null;

      if (AssetBundles.TryGetValue(bundleName, out AssetBundle existing) && !object.ReferenceEquals(existing, null)) {
        LoadedAssetCache.Remove(existing);
      }

      AssetBundle bundle = AssetBundle.LoadFromFile(bundleName);
      if (bundle != null) {
        AssetBundles[bundleName] = bundle;
      } else {
        Main.Logger.LogError($"[AssetBundleLoader.LoadBundle] Failed to load bundle '{bundleName}'");
      }
      return bundle;
    }

    public static AssetBundle LoadPropBundle(string propBundlePath) {
      if (string.IsNullOrEmpty(propBundlePath)) return null;

      if (PropAssetBundles.TryGetValue(propBundlePath, out AssetBundle existing) && !object.ReferenceEquals(existing, null)) {
        LoadedAssetCache.Remove(existing);
      }

      AssetBundle bundle = AssetBundle.LoadFromFile(propBundlePath);
      if (bundle != null) {
        PropAssetBundles[propBundlePath] = bundle;
      } else {
        Main.Logger.LogError($"[AssetBundleLoader.LoadPropBundle] Failed to load prop bundle '{propBundlePath}'");
      }
      return bundle;
    }

    public static void UnloadPropBundles() {
      foreach (var propAssetBundlePair in PropAssetBundles) {
        if (!object.ReferenceEquals(propAssetBundlePair.Value, null)) {
          LoadedAssetCache.Remove(propAssetBundlePair.Value);
          if (propAssetBundlePair.Value != null) {
            Main.Logger.Log("[AssetBundleLoader.UnloadPropBundles] Unloading prop bundle used in custom contract types: " + propAssetBundlePair.Key);
            propAssetBundlePair.Value.Unload(true);
          }
        }
      }

      PropAssetBundles.Clear();
      PruneDeadBundleCacheEntries();
    }

    private static void PruneDeadBundleCacheEntries() {
      if (LoadedAssetCache.Count == 0) return;
      List<AssetBundle> deadBundles = null;
      foreach (AssetBundle key in LoadedAssetCache.Keys) {
        if (key == null) {
          if (deadBundles == null) deadBundles = new List<AssetBundle>();
          deadBundles.Add(key);
        }
      }
      if (deadBundles != null) {
        for (int i = 0; i < deadBundles.Count; i++) {
          LoadedAssetCache.Remove(deadBundles[i]);
        }
      }
    }

    public static T GetAsset<T>(string bundleName, string assetName) where T : UnityEngine.Object {
      if (string.IsNullOrEmpty(bundleName) || string.IsNullOrEmpty(assetName)) return null;

      AssetBundle bundle = null;

      if (AssetBundles.TryGetValue(bundleName, out AssetBundle generalBundle)) {
        if (generalBundle == null) {
          Main.Logger.LogError($"[AssetBundleLoader.GetAsset] General bundle '{bundleName}' was registered as null; cannot load '{assetName}'");
          return null;
        }
        bundle = generalBundle;
      }

      if (bundle == null && PropAssetBundles.TryGetValue(bundleName, out AssetBundle propBundle)) {
        bundle = propBundle;
      }

      if (bundle == null) {
        bundle = LoadPropBundle(bundleName);
      }

      if (bundle != null) {
        if (!LoadedAssetCache.TryGetValue(bundle, out var bundleCache)) {
          bundleCache = new Dictionary<(Type, string), UnityEngine.Object>();
          LoadedAssetCache[bundle] = bundleCache;
        }

        var cacheKey = (typeof(T), assetName);
        if (bundleCache.TryGetValue(cacheKey, out UnityEngine.Object cachedObj)) {
          if (cachedObj != null) return (T)cachedObj;
          if (object.ReferenceEquals(cachedObj, null)) return null; // cached miss
        }

        T loaded = bundle.LoadAsset<T>(assetName);
        bundleCache[cacheKey] = loaded;
        return loaded;
      }

      return null;
    }
  }
}