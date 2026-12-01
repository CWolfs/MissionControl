# SpawnHarness

Offline `.NET 8` verification and benchmarking harness for `MissionControl`'s RandomSpawns and pathfinding logic.

It reads all 85 vanilla HBS BattleTech maps (`*_TerrainData.bin`, `*_LayerData_RaycastInfo.bin`, and `designMasks/*.json`) directly from your local BattleTech install and runs vanilla `PathNodeGrid` / `LongRangePathfinder` alongside `MissionControl`'s `SpawnNavigationMap`, bounded local-grid checks, vehicle-aware navigation, `EncounterRules` simulations, and soft spacing rules outside the game.

## Usage

```bash
# Core Suites 1-5 (map load, graph parity, 4/8/12u multi-lance stress, Legacy vs New benchmark, deep audit)
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release

# Full sweep (Core Suites 1-5 + all extended suites in a single pass)
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --all

# Individual suites
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --compare
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --stress-lances
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --breaking-point
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --encounter-rules
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --vehicle-audit
dotnet run --project tools/SpawnHarness/SpawnHarness.csproj -c Release -- --inspect-local
```

By default, the harness reads from `D:\Program Files (x86)\Steam\steamapps\common\BATTLETECH`. Override with `--game-dir <path>` or the `BATTLETECH_DIR` environment variable.
