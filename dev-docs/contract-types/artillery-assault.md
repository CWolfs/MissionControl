# Artillery Assault (contract type 10006)

Enemy artillery batteries are shelling a city (`Region_City`, radius 220m). The player drops near the city perimeter to keep enough tagged city buildings standing (`aa_city_building`) and destroy the active gun batteries.

## Files

- `contractTypeBuilds/ArtilleryAssault/common.jsonc` plus six maps: `capitolhill_urbanhightech`, `citycenter_urbanhightech`, `mountainhold_lunarvacuum`, `story2_badlandsparched`, `story4_polarfrozen`, and `story7_lowlandsspring`.
- `overrides/encounterLayers/artilleryassault/` - one layer per map.
- `overrides/contracts/artilleryassault/` - six contracts (`CounterBattery`, `FireMission`, `RainOfIron`, `ShellGame`, `ShellingSeason`, `TurnTheGuns`).
- `src/Core/EncounterRules/ArtilleryAssault/ArtilleryAssaultEncounterRules.cs` - varies `SpawnerPlayerLance` as one compact Leopard formation in a preferred 24-96m band around its authored insertion (widening up to 3 steps or restoring the authored drop if blocked), facing `Spawner_Battery_1` and hard-excluding `Region_City`, enabled `Region_Spotters`, enabled `Region_Approach_1/2`, and enabled `Region_Danger_Close_*` for active batteries; leaves batteries, guards, hidden sites, spotters, reinforcements (`Region_Enemy_Drop`), east/west raiders, and city garrison at their authored positions; enemy additional lances drop in compact formation in a preferred 96-180m band around `Spawner_Battery_1` (hard-excluding `Region_City` and >=200m from the player, with logged last-resort emergency relaxation only if no legal placement exists), allies 25-100m around the player facing `Spawner_Battery_1` (hard-excluding `Region_City` and enabled insertion hazards).
- `overrides/enums/ContractType.json` (10006) and the `ArtilleryAssault` entry in `dialogue/AllyDrop.json`.
- `settings.json` - listed in `AdditionalLances.ExcludeFromAutocomplete` and `ExtendedBoundaries.ExcludeContractTypes`.
