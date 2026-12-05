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
- `src/Core/EncounterRules/HoldTheLine/HoldTheLineEncounterRules.cs` - random spawns only shuffle lance members around
  their own spawner (the player drop and start points are part of the design); additional enemy lances spawn around
  wave 1's start B, allies around the player
- `overrides/enums/ContractType.json` (10003) and the `HoldTheLine` entry in `dialogue/AllyDrop.json`

## Flow

1. Intro complete: `SetStatusAtRandom` picks wave 1's start from `Chunk_Wave1_A/B/C`, the split column chunk is set
   active (ignored if the contract turned it off) and the breach counter stat is reset.
2. Each column lance (tagged `htl_column`) follows a `OneWay` `Route` from its start to `Region_Staging`.
3. Waves 2 and 3 and the ally drop are `Delay`s from the intro (3, 6 and 4 rounds). Each wave's trigger chunk picks one
   of its three start chunks.
4. Primary objective is whichever variant chunk the contract enabled (Delay 6 rounds, Delay 9 rounds, Destroy 4, Destroy 8).
5. Breaches: every column unit entering the staging ground adds 1 to the encounter stat `htl_staging_breaches`.
   The first breach fails the bonus objective and warns the player. One short of the limit warns again. At the limit
   (3 for the short delay, 4 for the long one) the Delay objective fails. Destroy variants only lose the bonus.
6. Primary succeeds: `SetStatusAtRandom` over the three ending chunks activates whichever the contract enabled - normal
   extraction, or one of the two Leopard pads at random.

Contract objectives: "Hold the Line" (primary: the variant objective, plus the non-primary artillery objectives),
"Withdraw" (primary: extraction objectives), "Bonus" (secondary: keep the staging ground clear, 25% bonus).

## Optional chunks

| Chunk (contract `chunkList`) | Start status | What it does |
|---|---|---|
| `Chunk_Objective_Delay` / `_Delay_Long` / `_Destroy` / `_Destroy_Column` | Active | Primary objective variants. Exactly one per contract. Destroy 8 needs wave 2 or the split column |
| `Chunk_Optional_Wave2` / `Wave3` | Inactive | Extra waves by Leopard after 3 / 6 rounds, random start |
| `Chunk_Optional_Split_Column` | Inactive | Second lance on `Route_Split`, arrives with wave 1 |
| `Chunk_Optional_Friendly_Turrets` | Active | Employer turrets at the choke point |
| `Chunk_Optional_Enemy_Artillery` | Active | `Artillery` objective shelling the choke point every 3 rounds |
| `Chunk_Optional_Friendly_Artillery` | Active | `Artillery` objective on a kill zone along the routes every 3 rounds |
| `Chunk_Optional_Ally_Reinforcements` | Inactive | Employer lance by Leopard after 4 rounds |
| `Chunk_Optional_Extraction` | Inactive | Normal dropship extraction |
| `Chunk_Optional_Steal_Leopard_A` + `_B` | Inactive | Steal a Leopard ending. Enable both (a pad is picked at random) and turn extraction off |

"Inactive" chunks need `"controlledByContractChunkGroupList": ["Inactive"]` in the contract, otherwise an enabled
`ControlledByContract` chunk starts Active.

## Decisions

- **Routed AI and the staging ground.** In `CoreAITree` the patrol branch comes after every combat branch, so a column
  lance on a `SetPatrolRoute` stops to fight once it is alerted and goes back to the route when nothing is around.
  With a `OneWay` route, a lance that completes it braces where it ends, so it holds the staging ground without a
  `StayInsideRegion` order.
- **A breach is not an instant loss.** One unit slipping through only costs the bonus. The Delay fails after 3 (or 4)
  breaches.
- **The staging Leopards are always there.** A landing spot's `ContractInitialize` runs even when its chunk is turned
  off, so the two pads' Leopards sit landed in every Hold the Line contract, as the OpFor's dropships. They are not
  targetable units, so they cannot be destroyed instead of stolen.
- **Destroy counts assume 4-unit lances.**

## Engine behaviour worth knowing

- Triggers on the same message run in list order (`MessageCenter` iterates subscribers in subscription order), so
  `Trigger_Staging_Breach_Count` sits before the triggers that read the stat. If that ever changed, the reads would lag
  one breach behind rather than double count.
- Objective-completion triggers use `OnObjectiveSucceeded`: forced completions (`CompleteObjective`) do not publish
  `OnObjectiveUpdated`.
- Encounter stats survive saving mid-combat (`CombatStatePersistence`).
- `DelayResult` is not saved, and `OnEncounterIntroComplete` does not fire again on load, so a `Delay` pending at save
  time is lost on load. MC doesn't officially support mid-combat saves, and any fix belongs in MC rather than in the
  contract type. Until then, loading a save made before wave 2 lands can leave the Destroy 8 objective unwinnable.
- MC's `ObjectiveFactory` adds 1 to every `Timer`/`Artillery` `DurationCount` on purpose, so the build's counts are
  the rounds the player sees.
- `Region_Staging` has `AlwaysShowRegionWhenActive` on. No objective is attached to it, so without that it would not draw.
- A unit that leaves the staging ground and comes back counts as a second breach. There is no per-unit state to stop it.

## Designer pass

- PropGroup dropships and spawners with `PreciseSpawnPoints: true` (the friendly turrets) use exact positions, so their Y
  matters. Heights come from the map's `StreamingAssets/data/maps/<mapid>/<MapId>_TerrainData.bin` (same reader as Guerilla
  Warfare; it matches Blackout's known heights). Leopard pads on rough ground were moved to the flattest spot nearby.
  Alpine Pass's extraction is still on uneven ground (no flat spot near the player drop) and needs a look.
- Everything else snaps to the ground, but most positions are best effort and need checking, especially routes.
