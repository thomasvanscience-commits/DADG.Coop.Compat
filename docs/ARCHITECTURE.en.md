# Architecture and patch notes

[简体中文](ARCHITECTURE.md) | English

## Overview

DADG (DellarteDellaGuerra) is a large total conversion whose map size, factions, village ownership, tournaments, and navmesh differ from vanilla. Several server-side validations, pathfinding fixes, and session sync logic in Bannerlord Co-op v0.1.9 were written for vanilla assumptions; the dedicated server also loads DADG differently from the client. This adapter modifies no third-party files; it only installs in-process patches and corrects runtime object state.

```text
Client Bannerlord
  └─ WOTR.CoopAdapter.dll (SubModule)
       ├─ initialization / role detection / assembly resolution
       ├─ WotrRuntime generic compatibility guards
       ├─ idempotently installs runtime repairs every frame
       └─ second SubModule: WOTR.MotionProbe.dll (server-only effect)

Dedicated server Bannerlord
  └─ WOTR.CoopAdapter.dll (SubModule)
       ├─ loads DADG server assemblies and supplies server DI/fallback paths
       ├─ repairs server map extents, weather grid, pathfinding/town-entry state
       └─ WOTR.MotionProbe: restores the vanilla movement tick with cache write-back

Client/server, as needed
  └─ WOTR.TournamentCompat.dll: Co-op tournament compatibility for DADG fighting tournaments
```

## WOTR.CoopAdapter

Entry point is `SubModule` (`src/WOTR.CoopAdapter/SubModule.cs`):

- `OnSubModuleLoad` calls `Initialise`, identifies client/server, registers the assembly resolver, and calls `WotrRuntime.EnsureLoaded()`.
- `OnApplicationTick` performs only idempotent install/repair calls and does not sample player or faction objects.
- `SubModule.xml` loads the second submodule `WOTR.MotionProbe.dll` after loading `WOTR.CoopAdapter.dll`.

### WotrRuntime.cs

Server lifecycle bridge and generic compatibility layer:

- Client: the original DADG module is loaded by Bannerlord itself; this class only installs generic null/lifecycle guards and returns.
- Server: loads DADG's Integration, Cannons, PrivateWars, and PocColor assemblies from `DellarteDellaGuerra\bin\Win64_Shipping_Server` and invokes their loaders; fills in server DI registrations and fallback paths where needed.
- In-memory compatibility guards include: missing skill data, trade/vanilla quest loading, AI access-target refresh, AutoSync null protection, NavalDLC safe-zone/fishing reinforcements, filtering client-only module validation, campaign lifecycle callback isolation, etc.

### Map and simulation

| Class | Responsibility |
| --- | --- |
| `WotrDedicatedMapPatch` | When WarSails is enabled on the server, the dedicated loader reads NavalDLC's lightweight `Main_map`; a Harmony postfix makes `DedicatedServer.MapExtents` use DADG extents `borderMin [0,0]`, `borderMax [1000,1120]`, `borderMaxHeight 620`, `terrainSize [1120,1120]`. Changes only the in-memory result, not map files. |
| `WotrWeatherGridGuard` | Server weather-node grid bounds protection: server-side clamp of `DefaultMapWeatherModel` node position calculation to avoid out-of-range coordinates causing `IndexOutOfRangeException` that interrupts the movement tick. |
| `WotrNavigationRepair` | Server discrete-command repair: Co-op behavior snapshots may mark inland targets as non-land, which vanilla then treats as a naval target and fails to pathfind. After `MobilePartyBehaviorSnapshot.ApplyBehavior` completes, this class corrects the player's land-navigation domain flag; it also repairs AI movement targets. Does not modify the parallel movement pipeline. |
| `WotrRiverRescue` | Server safety net: periodically checks land parties stuck on river/lake/invalid navmesh faces, moves them to the nearest usable land, and resets their path. |
| `WotrStuckUnsticker` | Fixes DADG town-gate navmesh island deadlocks: moves land parties near their target but with `_aiPathNotFound` (players and AI villagers/patrols) to the nearest valid land navmesh face center and clears the path cache. |
| `WotrSettlementAccessRepair` | Server town-entry validation guard: before validation, aligns the server-side player position to the latest authoritative client position, avoiding rejection and rubber-banding at large town gates due to stale server positions. |
| `WotrForcedPositionGuard` | Intercepts stale Co-op forced-position packets so a player walking on land is not pulled back to an old navmesh face center; intentional teleports larger than 150 units (town/port transitions) are still allowed. |
| `WotrVillageBoundRepair` | Repairs `Village.Bound` links lost after Co-op save deserialization, and initializes town/castle owning factions from DADG's `settlements.xml`; does not overwrite DADG faction ownership already conquered by players. On the server it can also load missing faction/clan data from XML. Game XML is read-only. |

### Privacy and logging

- `WotrPrivacy`: normal logs redact Windows paths and coordinate pairs; exception logs record only exception type names.
- `SubModule.Log` / `BootLog`: write to the module directory's `logs\`, containing stage status, method names, counts, and exception types; no command-line arguments, player names, SteamIDs, tokens, server addresses, or full exception stacks.
- `SubModule.Diag` is a retained redacted diagnostic helper with no callers by default and enables no samplers.

## WOTR.MotionProbe

`src/WOTR.MotionProbe/MotionProbe.cs` is an independent project loaded as the second submodule by the main adapter's `SubModule.xml`.

- Runs only in the server role (`WOTR_COOP_SERVER=1` or dedicated-server command line).
- Reflectively locates `CampaignTickCacheDataStore.ParallelTickMovingParties`, finds the prefix owners installed by Co-op `ParallelRobustnessPatches` through Harmony patch info, and removes only those prefixes so the vanilla tick with cache write-back executes again.
- If Co-op prefixes are not installed yet or still remain after removal, retries at low frequency in the application tick; does nothing further after success.
- Does not install the legacy `motion_probe.log` coordinate/faction sampling patches and writes no files; prints only the removal count or exception type to the console.
- Unlike the old same-named tick fix in `WotrRuntime`, this project is the only remaining movement-tick repair implementation in the repository, avoiding duplicate removal.

## WOTR.TournamentCompat

`TournamentCompatPatches.EnsureInstalled()` is called idempotently from `SubModule.OnSubModuleLoad` and `OnGameStart`:

- Installs type-checking transpilers on Co-op `GameInterface` methods: `TournamentGameInterface.TryResolveFreezeContext`, `TryApplyLockedPrize`, `TournamentSessionHandler.TryResolveJoinSession`, `TournamentStateSyncHandler.CreateStateSnapshot`.
- Type checks are widened from only vanilla `FightTournamentGame` to accept either vanilla `FightTournamentGame` or DADG `DadgFightingTournament`.
- The prefix on `CoopTournamentCampaignBehavior.IsSupportedTournament` likewise allows DADG fighting tournaments; the `TournamentGameInterface.LockPrizeForFrozenRoster` prefix preserves DADG prizes.
- When client `Missions` exists, installs the same transpiler on `Missions.Tournaments.CoopTournamentLauncher.OpenCoopTournament`; when the dedicated server lacks `Missions`, skips automatically and records it.
- Outputs only to Console/Debug and creates no log files. Can be disabled through `WOTR_TOURNAMENT_COMPAT_DISABLE` or `WOTR_TOURNAMENT_COMPAT`.

## Build structure

- `Directory.Build.props` resolves the game path uniformly from `BannerlordDir` / `BANNERLORD_DIR` and fails the build when the path is missing or invalid.
- All three projects target `net48`, reference game and Co-op assemblies with `Private=false`, and do not copy third-party DLLs to the output directory.
- Solution: `WOTR.Coop.Compat.sln`.
