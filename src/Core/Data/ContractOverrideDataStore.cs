using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using BattleTech.Framework;

using Newtonsoft.Json.Linq;

namespace MissionControl.Data {
  public class ContractOverrideExtraData {
    public HashSet<string> Tags { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public JObject MissionControlData { get; set; } = new JObject();

    public ContractOverrideExtraData Clone() {
      ContractOverrideExtraData copy = new ContractOverrideExtraData {
        MissionControlData = MissionControlData != null ? (JObject)MissionControlData.DeepClone() : new JObject()
      };
      foreach (string tag in Tags) {
        copy.Tags.Add(tag);
      }
      return copy;
    }
  }

  /// <summary>
  /// Generic side-table storing Mission Control's scoped "MissionControl": { ... } JSON object
  /// alongside vanilla ContractOverride instances without subclassing ContractOverride.
  ///
  /// Example in a contract override JSON:
  ///   "MissionControl": {
  ///     "Tags": [],
  ///     "ImmediateConsecutiveDrop": true
  ///   }
  ///
  /// - Zero subclassing: vanilla Copy(), binary save/load, and BTA/RT/BEX custom fields are never broken.
  /// - Zero top-level key collisions: everything Mission Control owns lives under "MissionControl".
  /// - ConditionalWeakTable provides GC-safe per-instance storage (cloned on ContractOverride.Copy()).
  /// - ID-keyed definition cache provides fallback resolution after binary save/load (which bypasses FromJSON).
  /// </summary>
  public static class ContractOverrideDataStore {
    public const string ROOT_KEY = "MissionControl";
    public const string TAGS_KEY = "Tags";

    private static readonly ConditionalWeakTable<ContractOverride, ContractOverrideExtraData> instanceData =
      new ConditionalWeakTable<ContractOverride, ContractOverrideExtraData>();

    private static readonly Dictionary<string, ContractOverrideExtraData> dataByContractId =
      new Dictionary<string, ContractOverrideExtraData>(StringComparer.OrdinalIgnoreCase);

    private static readonly object syncRoot = new object();

    public static void CaptureFromJson(ContractOverride target, string json) {
      if (target == null || string.IsNullOrEmpty(json)) return;

      // Fast path: 99%+ of vanilla / BTA / RT contracts do not contain a "MissionControl" block.
      if (json.IndexOf($"\"{ROOT_KEY}\"", StringComparison.OrdinalIgnoreCase) < 0) {
        ClearCapturedData(target);
        return;
      }

      try {
        JObject root = JObject.Parse(json);
        JToken mcToken = root.GetValue(ROOT_KEY, StringComparison.OrdinalIgnoreCase);
        if (!(mcToken is JObject mcObj)) {
          ClearCapturedData(target);
          return;
        }

        ContractOverrideExtraData parsed = new ContractOverrideExtraData {
          MissionControlData = (JObject)mcObj.DeepClone()
        };

        JToken tagsToken = mcObj.GetValue(TAGS_KEY, StringComparison.OrdinalIgnoreCase);
        if (tagsToken != null && tagsToken.Type != JTokenType.Null) {
          HashSet<string> parsedTags = ParseTagsToken(tagsToken);
          foreach (string tag in parsedTags) {
            parsed.Tags.Add(tag);
          }
        }

        ContractOverrideExtraData targetExtra = GetOrCreateInstanceData(target);
        CopyInto(parsed, targetExtra);

        if (!string.IsNullOrEmpty(target.ID)) {
          lock (syncRoot) {
            dataByContractId[target.ID] = parsed.Clone();
          }
        }
      } catch (Exception e) {
        Main.Logger.LogWarning($"[ContractOverrideDataStore.CaptureFromJson] Failed to parse '{ROOT_KEY}' block for '{target.ID}': {e.Message}");
      }
    }

    public static void CopyData(ContractOverride source, ContractOverride destination) {
      if (source == null || destination == null) return;

      ContractOverrideExtraData resolved = ResolveReadOnly(source);
      if (resolved == null) return;

      ContractOverrideExtraData destExtra = GetOrCreateInstanceData(destination);
      CopyInto(resolved, destExtra);
    }

    public static JObject GetMissionControlData(ContractOverride contractOverride) {
      ContractOverrideExtraData resolved = ResolveReadOnly(contractOverride);
      return resolved?.MissionControlData != null ? (JObject)resolved.MissionControlData.DeepClone() : null;
    }

    public static HashSet<string> GetTags(ContractOverride contractOverride) {
      ContractOverrideExtraData resolved = ResolveReadOnly(contractOverride);
      return resolved != null
        ? new HashSet<string>(resolved.Tags, StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static bool HasTag(ContractOverride contractOverride, string tag) {
      if (string.IsNullOrEmpty(tag)) return false;
      ContractOverrideExtraData resolved = ResolveReadOnly(contractOverride);
      return resolved != null && resolved.Tags.Contains(tag);
    }

    public static void AddTag(ContractOverride contractOverride, string tag) {
      if (contractOverride == null || string.IsNullOrEmpty(tag)) return;
      ContractOverrideExtraData extra = EnsureInstanceDataInitialized(contractOverride);
      if (extra.Tags.Add(tag.Trim())) {
        SyncTagsIntoJson(extra);
      }
    }

    public static bool RemoveTag(ContractOverride contractOverride, string tag) {
      if (contractOverride == null || string.IsNullOrEmpty(tag)) return false;
      ContractOverrideExtraData extra = EnsureInstanceDataInitialized(contractOverride);
      bool removed = extra.Tags.Remove(tag.Trim());
      if (removed) {
        SyncTagsIntoJson(extra);
      }
      return removed;
    }

    public static bool HasField(ContractOverride contractOverride, string path) {
      if (string.IsNullOrEmpty(path)) return false;
      ContractOverrideExtraData resolved = ResolveReadOnly(contractOverride);
      return resolved?.MissionControlData?.SelectToken(path) != null;
    }

    public static T GetField<T>(ContractOverride contractOverride, string path, T fallback = default) {
      if (string.IsNullOrEmpty(path)) return fallback;
      ContractOverrideExtraData resolved = ResolveReadOnly(contractOverride);
      JToken token = resolved?.MissionControlData?.SelectToken(path);
      if (token == null || token.Type == JTokenType.Null) return fallback;

      try {
        return token.ToObject<T>();
      } catch (Exception e) {
        Main.Logger.LogWarning($"[ContractOverrideDataStore.GetField] Could not convert MissionControl.{path} on '{contractOverride?.ID}' to {typeof(T).Name}: {e.Message}");
        return fallback;
      }
    }

    public static void SetField(ContractOverride contractOverride, string key, object value) {
      if (contractOverride == null || string.IsNullOrEmpty(key)) return;
      ContractOverrideExtraData extra = EnsureInstanceDataInitialized(contractOverride);
      if (extra.MissionControlData == null) extra.MissionControlData = new JObject();
      if (value == null) {
        extra.MissionControlData.Remove(key);
      } else {
        extra.MissionControlData[key] = value is JToken token ? token.DeepClone() : JToken.FromObject(value);
      }

      if (string.Equals(key, TAGS_KEY, StringComparison.OrdinalIgnoreCase)) {
        extra.Tags.Clear();
        JToken updatedTags = extra.MissionControlData.GetValue(TAGS_KEY, StringComparison.OrdinalIgnoreCase);
        if (updatedTags != null && updatedTags.Type != JTokenType.Null) {
          foreach (string tag in ParseTagsToken(updatedTags)) {
            extra.Tags.Add(tag);
          }
        }
      }
    }

    private static void ClearCapturedData(ContractOverride target) {
      if (target == null) return;
      instanceData.Remove(target);
      if (!string.IsNullOrEmpty(target.ID)) {
        lock (syncRoot) {
          dataByContractId.Remove(target.ID);
        }
      }
    }

    private static void SyncTagsIntoJson(ContractOverrideExtraData extra) {
      if (extra == null) return;
      if (extra.MissionControlData == null) extra.MissionControlData = new JObject();
      JArray arr = new JArray();
      foreach (string tag in extra.Tags) {
        arr.Add(tag);
      }
      extra.MissionControlData[TAGS_KEY] = arr;
    }

    private static ContractOverrideExtraData ResolveReadOnly(ContractOverride contractOverride) {
      if (contractOverride == null) return null;

      if (instanceData.TryGetValue(contractOverride, out ContractOverrideExtraData extra)) {
        return extra;
      }

      if (!string.IsNullOrEmpty(contractOverride.cachedJson)) {
        CaptureFromJson(contractOverride, contractOverride.cachedJson);
        if (instanceData.TryGetValue(contractOverride, out ContractOverrideExtraData hydrated)) {
          return hydrated;
        }
      }

      if (!string.IsNullOrEmpty(contractOverride.ID)) {
        lock (syncRoot) {
          if (dataByContractId.TryGetValue(contractOverride.ID, out ContractOverrideExtraData cached)) {
            return cached;
          }
        }
      }

      return null;
    }

    private static ContractOverrideExtraData EnsureInstanceDataInitialized(ContractOverride contractOverride) {
      if (instanceData.TryGetValue(contractOverride, out ContractOverrideExtraData existing)) {
        return existing;
      }

      ContractOverrideExtraData baseline = ResolveReadOnly(contractOverride);
      ContractOverrideExtraData created = GetOrCreateInstanceData(contractOverride);
      if (baseline != null) {
        CopyInto(baseline, created);
      }
      return created;
    }

    private static ContractOverrideExtraData GetOrCreateInstanceData(ContractOverride target) {
      return instanceData.GetOrCreateValue(target);
    }

    private static void CopyInto(ContractOverrideExtraData source, ContractOverrideExtraData destination) {
      destination.Tags.Clear();
      foreach (string tag in source.Tags) {
        destination.Tags.Add(tag);
      }
      destination.MissionControlData = source.MissionControlData != null
        ? (JObject)source.MissionControlData.DeepClone()
        : new JObject();
    }

    private static HashSet<string> ParseTagsToken(JToken token) {
      HashSet<string> results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      // Support both flat string array ["tag1", "tag2"] and vanilla TagSet shape { "items": ["tag1", "tag2"] }.
      JArray array = token as JArray;
      if (array == null && token is JObject obj) {
        array = obj.GetValue("items", StringComparison.OrdinalIgnoreCase) as JArray;
      }

      if (array != null) {
        for (int i = 0; i < array.Count; i++) {
          if (array[i].Type == JTokenType.String) {
            string val = array[i].ToString().Trim();
            if (!string.IsNullOrEmpty(val)) {
              results.Add(val);
            }
          }
        }
      }

      return results;
    }
  }
}
