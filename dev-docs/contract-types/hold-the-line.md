# Hold the Line (contract type 10003)

A large OpFor column is passing through on its way to a staging ground behind the employer's lines. The player drops
on its flank and has to get in its way: hold it off the staging ground for a number of rounds, or break it. Then
withdraw, either by dropship or by stealing one of the OpFor Leopards sitting on the staging ground.

Built by hand (generated, not in Designer), so the logic is complete but map positions need a Designer pass.

## Files

- `contractTypeBuilds/HoldTheLine/common.jsonc` plus eight maps: storyEncounter7, StoryEncounter2, frostySlopes,
  mountainHold, grandeRiver, escarpmentValley, highway (The Lowway) and alpinePass.
  The first four reuse Blackout's boundaries, turret spots and some spawn points. The other four were laid out from the
  Designer map previews (`Designer/maps/`): world x = (px - 960) * 2048/1200, world z = (600 - py) * 2048/1200.
- Plot lists: the Blackout maps reuse Blackout's. The Lowway and Escarpment Valley match Guerilla Warfare. Grande River
  and Alpine Pass are a vanilla encounter's PlotOverride read out of `BattleTech_Data/level72` and `level18`.
  MC turns every plot off unless listed, and a wrong plot name throws.
- Placement overlays for the preview-placed maps are in the workspace repo at
  `docs/contract-types/hold-the-line/map-overlays/`.
- `overrides/encounterLayers/holdtheline/` - one layer per map
- `overrides/contracts/holdtheline/` - six contracts
- `src/Core/EncounterRules/HoldTheLine/HoldTheLineEncounterRules.cs` - keeps all column wave starts on their routes and varies `SpawnerPlayerLance` as one compact formation in a preferred 24-72m band around its authored flank (widening up to 2 steps or restoring the authored drop), facing `Spawner_Enemy_Wave1_B`; enemy additional lances drop in compact formation in a preferred 72-168m band around `ColumnSupport` (preferring enabled `WaveOneStartB` when >=400m from the player, otherwise picking the enabled wave start furthest from the player, facing the player, avoiding staging and >=200m from the player with logged last-resort emergency relaxation only if needed), allies 25-100m around the player
- `overrides/enums/ContractType.json` (10003) and the `HoldTheLine` entry in `dialogue/AllyDrop.json`

## Flow

1. Intro complete: `Dialogue_MissionStart` plays first (framing `Region_Staging` and, where turrets are enabled,
   `Spawner_Friendly_Turrets`). When `Dialogue_MissionStart` completes, `Trigger_Wave1_Start` fires `SetStatusAtRandom`
   to pick wave 1's start from `Chunk_Wave1_A/B/C`, activates the split column chunk (ignored if the contract turned it
   off) and resets the breach counter stat.
2. Each column lance (tagged `htl_column`) follows a `OneWay` `Route` from its start to `Region_Staging`.
3. Waves 2 and 3 and the ally drop are `Delay`s from the intro (3, 6 and 4 rounds). Wave 1 records its chosen lane in
   encounter stat `htl_wave1_lane` (`1`/`2`/`3`), so Wave 2 always picks randomly from the other two lanes (guaranteed
   different approach angle). Wave 3 picks from all three start chunks. Wave 2 and 3 incoming callouts live inside
   `Chunk_Wave2_A/B/C` and `Chunk_Wave3_A/B/C` so the camera pans to the chosen drop lane (`Far`/`High`,
   `revealRadius: 120`).
4. Primary objective is whichever variant chunk the contract enabled (Delay 8 rounds, Delay 10 rounds, Destroy 2-lance column, Destroy 3-lance column).
   On Destroy variants, `Objective_Destroy` and `Objective_Destroy_Column` use the generic `DestroyXUnits` `CountMode: "AllMatchingUnits"` option gated by `RequireEncounterStatKey` (`htl_wave2_arrived` for 2-lance Destroy, `htl_wave3_arrived` for 3-lance Destroy, with `Trigger_Mark_Wave2_Disabled` / `Trigger_Mark_Wave3_Disabled` setting the stat immediately when a wave chunk is turned off by the contract). This dynamically tracks every spawned `htl_column` unit across all enabled lances (including Extended Lances and understrength lances) without completing early before scheduled reinforcements arrive.
   On Delay variants, wiping every `htl_column` vanguard unit after all scheduled waves have arrived (`htl_wave2_arrived`
   for short Delay, `htl_wave3_arrived` for long Delay) auto-completes the Delay objective on `OnRoundEnd` so the player
   does not have to brace through empty rounds.
5. When Wave 1 activates, `Dialogue_Wave1_Approach_A/B/C` (`OnActiveExecute` inside the chosen wave 1 chunk) frames
   that lane's mid-corridor waypoint (`Medium`/`Default`, `revealRadius: 140`) with a temporary FoW spotlight and a
   Darius callout showing where the lead column is approaching from without revealing the units further back. Where the
   split column is enabled, `Dialogue_Split_Column` similarly spotlights `Route_Split`'s mid-corridor waypoint.
6. Breaches: every column unit entering the staging ground adds 1 to the encounter stat `htl_staging_breaches`.
   The first breach fails the bonus objective and warns the player. One short of the limit warns again. At the limit
   (3 for the short delay, 4 for the long one) the Delay objective fails. Destroy variants only lose the bonus.
7. Primary succeeds: `SetStatusAtRandom` over the three ending chunks activates whichever the contract enabled - normal
   flyby dropship extraction (`OccupyRegion` with `UseDropship: true` and `DurationType: AfterMoveComplete`, waiting for all surviving player units), or one
   of the two landed OpFor Leopard pads at random (also `AfterMoveComplete`). On Delay variants, surviving column units continue their staging-ground march while the
   player withdraws. At the same time, Darius warns that the main column is 4 rounds out, and a 4-round `Delay`
   activates `Chunk_Optional_Main_Force` (three `+2` difficulty `CoreAITree` lances dropping by Leopard across
   `Start A/B/C`, tagged `htl_main_force`) to force the player off the field.

Contract objectives: "Hold the Line" (primary: the variant objective, non-primary artillery objectives, and the
secondary 25% bonus "Keep the staging ground clear" attached directly so it appears once on the Mission Report) and
"Withdraw" (primary: extraction objective).

## Optional chunks

| Chunk (contract `chunkList`) | Start status | What it does |
|---|---|---|
| `Chunk_Objective_Delay` / `_Delay_Long` / `_Destroy` / `_Destroy_Column` | Active | Primary objective variants. Exactly one per contract. Both Destroy variants use `CountMode: "AllMatchingUnits"` gated on `htl_wave2_arrived` / `htl_wave3_arrived` so every vanguard unit across all enabled lances must be destroyed |
| `Chunk_Optional_Wave2` / `Wave3` | Inactive | Extra waves by Leopard after 3 / 6 rounds, random start |
| `Chunk_Optional_Split_Column` | Inactive | Second lance on `Route_Split`, arrives with wave 1 |
| `Chunk_Optional_Friendly_Turrets` | Active | Employer turrets at the choke point |
| `Chunk_Optional_Enemy_Artillery` | Active | Dynamic enemy artillery: every 3 rounds (`Trigger_Enemy_Artillery_Arm`/`Fire`/`Reload`), moves `Region_Enemy_Artillery_1` onto a random living player unit (`MoveRegionToUnit`) and reveals the red `DangerZone` for 1 round before firing (`Artillery`, 30 damage per location / 10 heat / 20 stability) and hiding it between volleys |
| `Chunk_Optional_Friendly_Artillery` | Active | Dynamic employer artillery: every 3 rounds (`Trigger_Friendly_Artillery_Arm`/`Fire`/`Reload`), moves `Region_Kill_Zone` onto a random living `htl_column` unit (`MoveRegionToUnit`) and reveals the red `DangerZone` for 1 round before firing (`Artillery`, 45 damage per location / 15 heat / 30 stability) and hiding it between volleys. Stops arming once all `htl_column` units are destroyed (an already-telegraphed volley still impacts on schedule and clears the zone) |
| `Chunk_Optional_Ally_Reinforcements` | Inactive | Employer lance by Leopard after 4 rounds |
| `Chunk_Optional_Extraction` | Inactive | Normal dropship extraction |
| `Chunk_Optional_Steal_Leopard_A` + `_B` | Inactive | Steal a Leopard ending. Enable both (a pad is picked at random) and turn extraction off |

"Inactive" chunks need `"controlledByContractChunkGroupList": ["Inactive"]` in the contract, otherwise an enabled
`ControlledByContract` chunk starts Active.

## Decisions

- **Routed AI and the staging ground.** All ten enemy column spawners use `BreakthroughAITree` (MC custom behaviour tree ID `1000`) paired with `SetPatrolRoute` (`OneWay`, `ShouldSprint: false`, `StartAtClosestPoint: false`). While a column unit still has an incomplete route, `BreakthroughMoveAlongRouteNode` automatically sprints out of contact to close across empty ground quickly, then drops to walking once a hostile is in direct LOS within direct weapon + walk range, spotted/sensor-locked within indirect weapon + walk range, or sensor-detected within 240 m close-contact range, taking opportunistic ranged fire on the move (respecting overheat/unsteady bracing, ECM ghosting, priority targets, Sensor Lock fallback, and CleverGirl/BetterAI/RolePlayer/CAC/CBTBE patches without detouring or jumping off-route). As soon as an individual unit finishes its route at the staging ground, it switches cleanly to normal `CoreAITree` combat to contest the area.
- **A breach is not an instant loss.** One unit slipping through only costs the bonus. The Delay fails after 3 (or 4)
  breaches.
- **The staging Leopards are always there.** A landing spot's `ContractInitialize` runs even when its chunk is turned
  off, so the two pads' Leopards sit landed in every Hold the Line contract, as the OpFor's dropships. They are not
  targetable units, so they cannot be destroyed instead of stolen.
- **Destroy counts scale automatically with all matching vanguard units.** `Objective_Destroy` and `Objective_Destroy_Column` use `DestroyXUnits`'s generic `CountMode: "AllMatchingUnits"` paired with `RequireEncounterStatKey` (`htl_wave2_arrived` / `htl_wave3_arrived`), with `Trigger_Mark_Wave2_Disabled` / `Trigger_Mark_Wave3_Disabled` listening on `OnEncounterStateChanged` (`Finished`) to set the stat immediately when a wave chunk is disabled by the contract. This dynamically tracks all spawned `htl_column` units (handling Extended Lances, understrength lances, and combat saves created with Mission Control's stat/delay persistence) while waiting for all enabled waves to arrive before allowing completion.

## Engine behaviour worth knowing

- Triggers on the same message run in list order (`MessageCenter` iterates subscribers in subscription order), so
  `Trigger_Staging_Breach_Count` sits before the triggers that read the stat. If that ever changed, the reads would lag
  one breach behind rather than double count.
- Objective-completion triggers use `OnObjectiveSucceeded`: forced completions (`CompleteObjective`) do not publish
  `OnObjectiveUpdated`.
- Encounter stats and active `DelayResult` timers survive saving mid-combat (`CombatStatePersistence` stores elapsed
  round/phase counts, remaining time, and completion state for matching delay IDs and restores them in save pass two).
- MC's `ObjectiveFactory` adds 1 to every `Timer` `DurationCount` on purpose, so the build's counts are one
  less than the rounds the player sees (`7` -> 8 rounds, `9` -> 10 rounds). Both enemy and friendly artillery use
  trigger-driven 3-round telegraph-and-fire cycles (`MoveRegionToUnit` + `Artillery`) instead of static `ArtilleryObjective`s.
- `Region_Staging` has `AlwaysShowRegionWhenActive` on and is linked to `Objective_Keep_Staging_Clear` via `RegionGuid`.
- Breach deduplication: column spawners carry both `htl_column` and `htl_unbreached`. After `Trigger_Staging_Breach_Count`
  and the warning/failure triggers evaluate on `OnRegionEntered`, `Trigger_Staging_Clear_Unbreached` strips
  `htl_unbreached` via `TagUnitsInRegion` (`RemoveTags: true`), so a unit leaving and re-entering the staging ground
  cannot count twice (and `EncounterTags` persist across saves).

## Designer pass

- PropGroup dropships and spawners with `PreciseSpawnPoints: true` (the friendly turrets) use exact positions, so their Y
  matters. Heights come from the map's `StreamingAssets/data/maps/<mapid>/<MapId>_TerrainData.bin` (same reader as Guerilla
  Warfare; it matches Blackout's known heights). Leopard pads on rough ground were moved to the flattest spot nearby.
  Alpine Pass's extraction is still on uneven ground (no flat spot near the player drop) and needs a look.
- Everything else snaps to the ground, but most positions are best effort and need checking, especially routes.
