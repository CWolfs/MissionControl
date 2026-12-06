using System;
using System.Collections.Generic;

using BattleTech;
using BattleTech.Data;
using BattleTech.Framework;

namespace MissionControl {
  public static class ContractTypeExclusions {
    public static bool HasActiveExclusions() {
      if (Main.Settings == null) return false;
      if (IsCustomContractTypesDisabled()) return true;

      List<string> configured = Main.Settings.ContractTypes?.ExcludeContractTypes;
      return configured != null && configured.Count > 0;
    }

    public static bool IsCustomContractTypesDisabled() {
      return Main.Settings?.CustomContractTypes != null && !Main.Settings.CustomContractTypes.Enable;
    }

    public static bool IsCustomContractType(ContractTypeValue contractType) {
      if (contractType == null) return false;
      return !contractType.IsVanilla || contractType.ID >= 10000;
    }

    public static bool IsCustomContractType(ContractType_MDD contractTypeRow) {
      if (contractTypeRow == null) return false;
      return (contractTypeRow.EnumValueRow != null && !contractTypeRow.EnumValueRow.IsVanilla) || contractTypeRow.ContractTypeID >= 10000;
    }

    public static HashSet<string> GetExcludedNameSet() {
      HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      List<string> configured = Main.Settings?.ContractTypes?.ExcludeContractTypes;
      if (configured == null) return names;

      for (int i = 0; i < configured.Count; i++) {
        string entry = configured[i];
        if (!string.IsNullOrWhiteSpace(entry)) {
          names.Add(entry.Trim());
        }
      }

      return names;
    }

    public static HashSet<int> ResolveExcludedContractTypeIds(bool disableCustomContractTypes, HashSet<string> excludedNames) {
      HashSet<int> excludedIds = new HashSet<int>();
      if (!disableCustomContractTypes && (excludedNames == null || excludedNames.Count == 0)) return excludedIds;

      List<ContractTypeValue> allTypes = ContractTypeEnumeration.ContractTypeValueList;
      if (allTypes == null) return excludedIds;

      for (int i = 0; i < allTypes.Count; i++) {
        ContractTypeValue contractType = allTypes[i];
        if (contractType == null) continue;

        if (disableCustomContractTypes && IsCustomContractType(contractType)) {
          excludedIds.Add(contractType.ID);
          continue;
        }

        if (excludedNames != null && excludedNames.Count > 0 && !string.IsNullOrEmpty(contractType.Name) && excludedNames.Contains(contractType.Name)) {
          excludedIds.Add(contractType.ID);
        }
      }

      return excludedIds;
    }

    public static bool IsExcluded(int contractTypeId, List<ContractOverride> overrides, HashSet<int> excludedIds, bool disableCustomContractTypes, HashSet<string> excludedNames) {
      if (excludedIds != null && excludedIds.Contains(contractTypeId)) return true;

      if (overrides != null) {
        for (int i = 0; i < overrides.Count; i++) {
          ContractTypeValue contractTypeValue = overrides[i]?.ContractTypeValue;
          if (contractTypeValue == null) continue;

          if (disableCustomContractTypes && IsCustomContractType(contractTypeValue)) return true;
          if (excludedNames != null && excludedNames.Count > 0 && !string.IsNullOrEmpty(contractTypeValue.Name) && excludedNames.Contains(contractTypeValue.Name)) return true;
          break;
        }
      }

      return false;
    }

    public static bool IsExcluded(EncounterLayer_MDD encounterLayer, HashSet<int> excludedIds, bool disableCustomContractTypes, HashSet<string> excludedNames) {
      if (encounterLayer == null) return false;

      ContractType_MDD contractTypeRow = encounterLayer.ContractTypeRow;
      if (contractTypeRow == null) return false;

      if (excludedIds != null && excludedIds.Contains((int)contractTypeRow.ContractTypeID)) return true;
      if (disableCustomContractTypes && IsCustomContractType(contractTypeRow)) return true;

      string name = contractTypeRow.Name;
      if (excludedNames != null && excludedNames.Count > 0 && !string.IsNullOrEmpty(name) && excludedNames.Contains(name)) return true;

      return false;
    }

    public static void ValidateAndLogConfiguredExclusions() {
      if (Main.Settings == null) return;

      if (IsCustomContractTypesDisabled()) {
        Main.Logger.Log("[ContractTypeExclusions] 'CustomContractTypes.Enable' is false. All procedural custom contract types are excluded from contract generation.");
      }

      List<string> configured = Main.Settings.ContractTypes?.ExcludeContractTypes;
      if (configured == null || configured.Count == 0) return;

      List<ContractTypeValue> allTypes = ContractTypeEnumeration.ContractTypeValueList;
      Dictionary<string, ContractTypeValue> byName = new Dictionary<string, ContractTypeValue>(StringComparer.OrdinalIgnoreCase);
      if (allTypes != null) {
        for (int i = 0; i < allTypes.Count; i++) {
          ContractTypeValue contractType = allTypes[i];
          if (contractType != null && !string.IsNullOrEmpty(contractType.Name) && !byName.ContainsKey(contractType.Name)) {
            byName[contractType.Name] = contractType;
          }
        }
      }

      List<string> activeProcedural = new List<string>();
      for (int i = 0; i < configured.Count; i++) {
        string name = configured[i];
        if (string.IsNullOrWhiteSpace(name)) continue;

        if (!byName.TryGetValue(name, out ContractTypeValue matched)) {
          Main.Logger.LogWarning($"[ContractTypeExclusions] Unknown contract type '{name}' in 'ContractTypes.ExcludeContractTypes'. Check spelling against internal ContractType names.");
          continue;
        }

        if (!matched.IsSinglePlayerProcedural) {
          Main.Logger.LogWarning($"[ContractTypeExclusions] Contract type '{matched.Name}' in 'ContractTypes.ExcludeContractTypes' is not a procedural contract type. Story, Flashpoint and other scripted missions are not affected by this setting.");
          continue;
        }

        activeProcedural.Add(matched.Name);
      }

      if (activeProcedural.Count > 0) {
        Main.Logger.Log($"[ContractTypeExclusions] Excluding procedural contract type(s): {string.Join(", ", activeProcedural.ToArray())}");
      }
    }
  }
}
