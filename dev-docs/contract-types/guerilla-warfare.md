# Guerilla Warfare (contract type 10004)

A fast lance raids three target sites in turn. At each site it destroys tagged buildings, a response lance
is sent, and the lance falls back to a rally point before the next site opens. After the last site it
returns to the guerilla base and extracts.

Built by hand (generated, not in Designer), so the logic is complete but map positions need a Designer pass.

## Files

- `contractTypeBuilds/GuerillaWarfare/common.jsonc` plus seven maps: escarpmentValley, alpineCathedral, boulderField,
  Panzyr, highway, theMine and desertDam. Maps Blackout already uses are left out on purpose so the two types don't share
  maps. Maps were picked from the Designer map previews (`Designer/maps/`) for three spread bases. A preview's drawn area
  is the full 2048x2048 map: world x = (px - 960) / 0.586, world z = (600 - py) / 0.586. Every computed position is
  clamped 60m inside the boundary.
- escarpmentValley and alpineCathedral take their plot lists from Dead Claim builds. For boulderField, Panzyr, highway, theMine and
  desertDam they were read out of the vanilla encounter layers in the map scenes (`BattleTech_Data/levelN` hold each
  encounter's PlotOverride as plain (plot, variant) string pairs). MC turns every plot off unless listed, and a wrong
  plot name throws, so these names matter.
- Placement overlays for every map (all nodes drawn on the Designer previews) are in the workspace repo at
  `docs/contract-types/guerilla-warfare/map-overlays/`.
- `overrides/encounterLayers/guerillawarfare/` - one layer per map
- `overrides/contracts/guerillawarfare/` - six contracts
- `src/Core/EncounterRules/GuerillaWarfare/GuerillaWarfareEncounterRules.cs` - keeps the player at the authored base (`Region_Extraction` coincides on all 7 maps) and varies each ordinary site response lance in a preferred 24-72m band around its own authored landing point (widening up to 2 steps or restoring the authored drop, facing its site, preserving the authored side relative to the rally, hard-excluding enabled rallies/extraction, and skipping/excluding Site C response when `Chunk_Site_C` is disabled); enemy additional lances drop in compact formation in a preferred 96-180m band around `Region_Site_B` (avoiding rallies/extraction and >=200m from the player, with logged last-resort emergency relaxation only if needed), allies 25-100m around the player
- `overrides/enums/ContractType.json` (10004) and the `GuerillaWarfare` entry in `dialogue/AllyDrop.json`

## Flow

1. Round 1: `SetStatusAtRandom` picks the first site from `Chunk_Site_A/B/C`.
2. Site goes active: buildings in `Region_Site_X` are tagged `gw_target_x` and moved to `Target` (`SetUnitsInRegionToBeTaggedObjectiveTargets`, up to 4). `Objective_Destroy_Site_X` is `DestroyXUnits` on that tag, 2 needed.
3. Target destroyed: the site region finishes, `Chunk_Site_X_Rally` opens and `Chunk_Site_X_Response` lands (Leopard).
4. Rally reached (`OccupyRegion`, 1 unit): tag `gw_site_x_done`. The next site is chosen from whichever of the other two are not done. A guard tag `gw_next_from_x` stops a second choice firing later.
5. `Trigger_Activate_Extraction` uses `ObjectiveStatuses` on the three rally objectives with `NotInContractObjectivesAreSuccesses`, so a site the contract turns off counts as done.
6. `Objective_Extract` - all units into the evac zone at the base, by dropship (`AfterMoveComplete`).

Contract objectives: "Hit the targets" (primary: destroy and rally objectives), "Get back to the base" (primary), "Bonus objectives" (secondary: alarm generators, supply convoy, timer). Secondaries live in their own contract objective so they never block completion.

## Optional chunks

| Chunk (contract `chunkList`) | What it does |
|---|---|
| `Chunk_Site_X_Turrets` | Turret lance per site, tagged `gw_site_x_turret` |
| `Chunk_Site_C` + `Chunk_Site_C_Rally` off | Two targets only. A site and its rally chunk must always be toggled together |
| `Chunk_Hunter_Lance` | Lance on a `Circuit` route between the three sites |
| `Chunk_Target_Of_Opportunity` | Vehicle convoy on a `PingPong` route, bonus `DestroyXUnits` (2) |
| `Chunk_Raid_Timer` | Bonus 25 round `Timer`. Succeeds when extraction opens, otherwise fails and drops `Chunk_Lockdown` near the base |
| `Chunk_Site_X_Alarm` (all three) | A `PowerGenerator` on the placed generator prop (`gw_site_x_alarm`) that disables that site's turrets, and a bonus objective to destroy it. Destroyed before the target, the response lands 2 rounds late |
| `Chunk_Site_X_Heavy_Response` (all three) | After each target a heavy lance drop pods in a round later. Always if the player lance is 300t+ (`PlayerTonnage`), otherwise `TriggerResultAtRandom` 50/50 |
| `Chunk_Decoy_Pick_X` (all three) | On round 1 `SetStatusAtRandom` picks one as the decoy. That site has no targets: an ambush lance drop pods in, the destroy objective is completed for the player and the rally opens |
| `Chunk_Site_X_Burned_Rally` (all three) | Each rally point has a 50/50 chance of an enemy lance already sitting on it |

Variant chunks are per site and start `Inactive`; they are only ever activated through `SetStatusAtRandom`, which skips
chunks the contract turned off. That is the on/off check - there are no flag chunks.

Tonnage cap is per contract (`lanceMaxTonnage`).

## Decisions

- **Targets are existing map buildings, not `DestroyXDestructibles`.** MC's `DestroyXDestructiblesObjective` only tracks `envPrfGrbl_`/`envPrfDeco_` clutter props in a region and never succeeds if it finds none, so it is a soft lock risk as a primary. Buildings are tagged on site activation instead, the same way Blackout tags buildings for 3b. Each site region must hold at least 2 destructible buildings.
- **Target order is random.** Player's choice was considered (all three live at once) but it loses the hit, fall back, move on rhythm. Fixed order would play the same every time.
- **Per-site variant chunks, not flag chunks.** `EncounterObjectMatchesState` only matches the object named in the
  current state-change message, so it cannot test whether some other chunk is on. Variants are per-site
  `ControlledByContract` chunks activated through `SetStatusAtRandom` instead.

## Engine behaviour worth knowing

- Prop groups and `PreciseSpawnPoints` spawners are placed at their exact world position with no terrain snap, so they
  need real heights. The alarm generator heights are read from each map's `_TerrainData.bin` (8 strings, X and Z cell
  counts, then 15-byte cells whose first float is terrain height, on a 4m grid from -1024). Turret lances use
  `PreciseSpawnPoints: false` so they snap to the ground; vanilla spawns turrets 2m below their spawn point.
- A plot name is a path under `PlotParent` resolved with `Transform.Find`. Panzyr's plots sit under `Panzyr Plots/`.
- `ObjectiveStatus` reads the objective's stored status on any message of the trigger's type, so a trigger keyed on
  "target succeeded" can fire again on a later, unrelated success. The response and heavy triggers set a guard tag.
- `DelayResult` counts `OnRoundBegin` and fires when the count passes `Rounds`. Started mid-round (all the delays here
  start from objective triggers) `Rounds: 1` fires at the start of the round after next; started before round 1 begins
  (e.g. `OnEncounterIntroComplete`) it is exact. Active delays are persisted and restored by `CombatStatePersistence`
  (matching delay IDs in save pass two).

- `CompleteObjective` (forced completion) publishes `ObjectiveSucceeded`/`ObjectiveFailed` but not `ObjectiveUpdated`.
  Every objective-driven trigger here uses `OnObjectiveSucceeded` or `OnObjectiveFailed`.
- `EncounterObjectMatchesState` is message-matching: true only when the incoming `OnEncounterStateChanged` message is
  for that GUID. Never use two in one trigger.

- An enabled `ControlledByContract` chunk has its `StartingStatus` rewritten by `EncounterChunkGameLogicApplyContractOverridePatch` (to `Active`, or the first `controlledByContractChunkGroupList` entry). So `SetStatusAtRandom` and `IsAnInactiveContractControlledObjective` only treat contract-*disabled* chunks as skippable. Finishing an enabled chunk at runtime does not take it out of `SetStatusAtRandom`'s pool - hence the done tags.
- Conflicting branches that never activate must not be primary objectives in a contract objective, or the contract can never complete. This type avoids them: every primary objective either succeeds or sits in a contract-disabled chunk.
