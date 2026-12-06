using System;
using System.Collections.Generic;

using Newtonsoft.Json;

namespace MissionControl.Config {
  public class ContractTypesSettings {
    [JsonProperty("ExcludeContractTypes")]
    public List<string> ExcludeContractTypes { get; set; } = new List<string>();

    public void Normalise() {
      if (ExcludeContractTypes == null) {
        ExcludeContractTypes = new List<string>();
        return;
      }

      List<string> normalised = new List<string>();
      HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      for (int i = 0; i < ExcludeContractTypes.Count; i++) {
        string entry = ExcludeContractTypes[i];
        if (string.IsNullOrWhiteSpace(entry)) continue;

        string trimmed = entry.Trim();
        if (seen.Add(trimmed)) {
          normalised.Add(trimmed);
        }
      }

      ExcludeContractTypes = normalised;
    }
  }
}
