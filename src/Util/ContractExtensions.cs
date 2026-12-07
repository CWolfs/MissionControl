using System.Collections.Generic;

using BattleTech;

using MissionControl.Data;

public static class ContractExtensions {
  public static void SetTeamFaction(this Contract contract, string teamGuid, int factionId) {
    contract.TeamFactionIDs[teamGuid] = factionId;
  }

  public static HashSet<string> GetContractTags(this Contract contract) {
    return ContractOverrideDataStore.GetTags(contract?.Override);
  }

  public static bool HasContractTag(this Contract contract, string tag) {
    return ContractOverrideDataStore.HasTag(contract?.Override, tag);
  }

  public static bool HasExtraField(this Contract contract, string path) {
    return ContractOverrideDataStore.HasField(contract?.Override, path);
  }

  public static T GetExtraField<T>(this Contract contract, string path, T fallback = default) {
    return ContractOverrideDataStore.GetField<T>(contract?.Override, path, fallback);
  }

  public static Newtonsoft.Json.Linq.JObject GetMissionControlData(this Contract contract) {
    return ContractOverrideDataStore.GetMissionControlData(contract?.Override);
  }
}