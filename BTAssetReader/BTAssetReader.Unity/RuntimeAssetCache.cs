using System;
using System.Collections.Generic;
using UnityEngine;
using BTAssetReader.Core;
using BTAssetReader.Core.Models;

namespace BTAssetReader.Unity {
  /// <summary>
  /// Tracks Unity Objects reconstructed from BattleTech_Data so they are shared across
  /// props and cleanly destroyed on combat teardown or Designer map switches.
  /// </summary>
  public sealed class RuntimeAssetCache {
    private struct MeshCacheKey : IEquatable<MeshCacheKey> {
      public readonly AssetRef Ref;
      public readonly bool Readable;
      public readonly MeshPivotMode PivotMode;

      public MeshCacheKey(AssetRef aref, bool readable, MeshPivotMode pivotMode) {
        Ref = aref;
        Readable = readable;
        PivotMode = pivotMode;
      }

      public bool Equals(MeshCacheKey other) => Ref.Equals(other.Ref) && Readable == other.Readable && PivotMode == other.PivotMode;
      public override bool Equals(object obj) => obj is MeshCacheKey other && Equals(other);
      public override int GetHashCode() {
        unchecked {
          int h = Ref.GetHashCode();
          h = (h * 397) ^ Readable.GetHashCode();
          h = (h * 397) ^ (int)PivotMode;
          return h;
        }
      }
    }

    private readonly Dictionary<MeshCacheKey, Mesh> _meshes = new Dictionary<MeshCacheKey, Mesh>();
    private readonly Dictionary<AssetRef, Texture2D> _textures = new Dictionary<AssetRef, Texture2D>();
    private readonly Dictionary<AssetRef, Material> _materials = new Dictionary<AssetRef, Material>();
    private readonly Dictionary<AssetRef, List<AssetRef>> _materialTextureRefs = new Dictionary<AssetRef, List<AssetRef>>();
    private readonly HashSet<AssetRef> _pinnedMaterials = new HashSet<AssetRef>();
    private readonly HashSet<Material> _managedMaterials = new HashSet<Material>();
    private readonly LinkedList<AssetRef> _textureLru = new LinkedList<AssetRef>();
    private readonly Dictionary<AssetRef, LinkedListNode<AssetRef>> _textureLruNodes = new Dictionary<AssetRef, LinkedListNode<AssetRef>>();
    private readonly HashSet<AssetRef> _pinnedTextures = new HashSet<AssetRef>();

    public int CachedMeshCount => _meshes.Count;
    public int CachedTextureCount => _textures.Count;
    public int CachedMaterialCount => _materials.Count;

    public bool IsManagedMaterial(Material mat) {
      return mat != null && _managedMaterials.Contains(mat);
    }

    public bool TryGetMesh(AssetRef aref, bool readable, MeshPivotMode pivotMode, out Mesh mesh) {
      if (_meshes.TryGetValue(new MeshCacheKey(aref, readable, pivotMode), out mesh) && mesh != null) {
        return true;
      }
      mesh = null;
      return false;
    }

    public void PutMesh(AssetRef aref, bool readable, MeshPivotMode pivotMode, Mesh mesh) {
      if (mesh != null) {
        _meshes[new MeshCacheKey(aref, readable, pivotMode)] = mesh;
      }
    }

    public bool TryGetTexture(AssetRef aref, bool pin, out Texture2D tex) {
      if (_textures.TryGetValue(aref, out tex) && tex != null) {
        TouchTexture(aref, pin);
        return true;
      }
      tex = null;
      return false;
    }

    public void PutTexture(AssetRef aref, Texture2D tex, bool pin) {
      if (tex == null) return;
      _textures[aref] = tex;
      TouchTexture(aref, pin);
    }

    public bool TryGetMaterial(AssetRef aref, out Material mat) {
      return TryGetMaterial(aref, pin: false, out mat);
    }

    public bool TryGetMaterial(AssetRef aref, bool pin, out Material mat) {
      if (_materials.TryGetValue(aref, out mat)) {
        if (mat != null) {
          if (pin) {
            PinMaterial(aref);
          }
          return true;
        }
        _materials.Remove(aref);
        _pinnedMaterials.Remove(aref);
        _materialTextureRefs.Remove(aref);
        _managedMaterials.RemoveWhere(m => m == null);
      }
      mat = null;
      return false;
    }

    public void PutMaterial(AssetRef aref, Material mat) {
      PutMaterial(aref, mat, pin: false, textureRefs: null);
    }

    public void PutMaterial(AssetRef aref, Material mat, bool pin, IList<AssetRef> textureRefs) {
      if (mat == null) return;
      if (_materials.TryGetValue(aref, out Material previous) && previous != null && !ReferenceEquals(previous, mat)) {
        _managedMaterials.Remove(previous);
      }
      _materials[aref] = mat;
      _managedMaterials.Add(mat);

      if (textureRefs != null) {
        var copy = new List<AssetRef>(textureRefs.Count);
        for (int i = 0; i < textureRefs.Count; i++) {
          if (!textureRefs[i].IsNull) copy.Add(textureRefs[i]);
        }
        _materialTextureRefs[aref] = copy;
      } else {
        _materialTextureRefs.Remove(aref);
      }

      if (pin) {
        PinMaterial(aref);
      }
    }

    private void PinMaterial(AssetRef aref) {
      _pinnedMaterials.Add(aref);
      if (_materialTextureRefs.TryGetValue(aref, out List<AssetRef> texRefs) && texRefs != null) {
        for (int i = 0; i < texRefs.Count; i++) {
          AssetRef texRef = texRefs[i];
          if (_textures.ContainsKey(texRef)) {
            TouchTexture(texRef, pin: true);
          }
        }
      }
    }

    private void TouchTexture(AssetRef aref, bool pin) {
      if (pin) _pinnedTextures.Add(aref);
      if (_textureLruNodes.TryGetValue(aref, out var node)) {
        _textureLru.Remove(node);
        _textureLru.AddLast(node);
      } else {
        var newNode = _textureLru.AddLast(aref);
        _textureLruNodes[aref] = newNode;
      }
    }

    /// <summary>
    /// Evicts unpinned (preview-only) textures and unpinned materials referencing them when cache exceeds budget.
    /// Pinned materials and textures (used by placed scene props) are never evicted.
    /// Useful in Designer during large thumbnail browsing sessions.
    /// </summary>
    public int EvictUnpinnedTextures(int maxUnpinnedTextures) {
      _managedMaterials.RemoveWhere(m => m == null);

      int unpinnedCount = _textures.Count - _pinnedTextures.Count;
      if (unpinnedCount <= maxUnpinnedTextures) return 0;

      int evicted = 0;
      var evictedTextures = new HashSet<AssetRef>();
      var node = _textureLru.First;
      while (node != null && unpinnedCount > maxUnpinnedTextures) {
        var next = node.Next;
        AssetRef aref = node.Value;
        if (!_pinnedTextures.Contains(aref)) {
          if (_textures.TryGetValue(aref, out Texture2D tex) && tex != null) {
            UnityEngine.Object.Destroy(tex);
          }
          _textures.Remove(aref);
          _textureLru.Remove(node);
          _textureLruNodes.Remove(aref);
          evictedTextures.Add(aref);
          unpinnedCount--;
          evicted++;
        }
        node = next;
      }

      // Drop only unpinned materials whose textures were evicted (never touch pinned scene materials)
      if (evicted > 0) {
        var staleMats = new List<AssetRef>();
        foreach (var kv in _materials) {
          if (kv.Value == null) {
            staleMats.Add(kv.Key);
            continue;
          }

          if (_pinnedMaterials.Contains(kv.Key)) {
            continue;
          }

          bool referencesEvictedTexture = true;
          if (_materialTextureRefs.TryGetValue(kv.Key, out List<AssetRef> texRefs)) {
            referencesEvictedTexture = false;
            if (texRefs != null) {
              for (int i = 0; i < texRefs.Count; i++) {
                if (evictedTextures.Contains(texRefs[i])) {
                  referencesEvictedTexture = true;
                  break;
                }
              }
            }
          }

          if (referencesEvictedTexture) {
            // Keep in _managedMaterials until Unity finishes deferred Destroy (pruned once m == null)
            UnityEngine.Object.Destroy(kv.Value);
            staleMats.Add(kv.Key);
          }
        }
        foreach (var mref in staleMats) {
          _materials.Remove(mref);
          _pinnedMaterials.Remove(mref);
          _materialTextureRefs.Remove(mref);
        }
      }

      return evicted;
    }

    public void UnloadAll() {
      foreach (var kv in _meshes) {
        if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
      }
      _meshes.Clear();

      foreach (var kv in _materials) {
        if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
      }
      _materials.Clear();
      _materialTextureRefs.Clear();
      _pinnedMaterials.Clear();
      _managedMaterials.Clear();

      foreach (var kv in _textures) {
        if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
      }
      _textures.Clear();

      _textureLru.Clear();
      _textureLruNodes.Clear();
      _pinnedTextures.Clear();
    }
  }
}
