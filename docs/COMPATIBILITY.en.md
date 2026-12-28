# Compatibility and limitations

[简体中文](COMPATIBILITY.md) | English

## Verified baseline

| Component | Version |
| --- | --- |
| Mount & Blade II: Bannerlord | v1.5.7.125802 |
| War Sails / NavalDLC | v1.3.7.125802 |
| Bannerlord.Harmony | v2.4.3.251 |
| Bannerlord.UIExtenderEx | v3.0.3.0 |
| Coop | v0.1.9.0 |
| DellarteDellaGuerra (WOTR) | v0.2.1.0 |
| DADG_CNs | v1.1.0.0 |
| DADGCrashFixes | v0.1.4.0 |
| WOTR.CoopAdapter / WOTR.MotionProbe / WOTR.TournamentCompat | v0.1.0 |

## Version-sensitive points

The adapter locates upstream implementations through Harmony and reflection. Changes at the following locations directly affect the corresponding feature:

- The prefix installed by Co-op v0.1.9 `GameInterface.Services.MobileParties.Patches.ParallelRobustnessPatches` on `CampaignTickCacheDataStore.ParallelTickMovingParties` (`WOTR.MotionProbe` depends on this type name).
- The `A.i` map-extents descriptor structure, `DedicatedServer.MapExtents.A(i)`, and `Parse(string)` in dedicated-server `DedicatedServer.Core` (`WotrDedicatedMapPatch`).
- Vanilla `DefaultMapWeatherModel.GetNodePositionForWeather` and its weather cache fields (`WotrWeatherGridGuard`).
- Co-op `MobilePartyBehaviorSnapshot.ApplyBehavior`, `PartyNavigationRepair`, `SettlementEncounterDistanceValidator`, `MobileParty.ApplyForcedPosition`, and `ParallelRobustnessPatches` related type and method names (multiple runtime repairs).
- Co-op `GameInterface.Services.Tournaments.*`, `Missions.Tournaments.CoopTournamentLauncher`, and DADG `DellarteDellaGuerra.Tournament.Api.DadgFightingTournament` (tournament patch).
- WOTR `DellarteDellaGuerra.Integration.SubModule`, `Bannerlord.Cannons.SubModule`, `Bannerlord.PrivateWars.SubModule`, and `PocColor.PocColorSubModule` (server bridge).

When upstream methods are missing, the adapter tries to skip the affected patch and record its status in the log instead of modifying game files. There is no guarantee that functionality recovers automatically after an upgrade.

## Known limitations

- **Not a complete co-op mod:** This repository contains only the compatibility adapter layer. WOTR itself, Co-op, Harmony, UIExtenderEx, War Sails, localization, crash fixes, etc. must be installed separately.
- **A WOTR master single-player save is required to create a new co-op save:** Neither this repository nor the prebuilt packages contain a save file. When `warSails=true` and the target `saveName` does not exist, the server clones `Game Saves\default_new_game_warsails.sav`. The vanilla War Sails blank template does not contain WOTR clans, kingdoms, heroes, or settlements; cloning it directly leaves the server world incomplete. The server operator must first save a clean Day-1 save in their own legally installed single-player WOTR, place it as the `default_new_game_warsails.sav` master in the dedicated server (in our testing, `Server\server-data\Game Saves\` and the runtime data directory `_runtime\DedicatedServer\Game Saves\` used the same master), then start with a new `saveName` for the first time so an independent co-op save is generated. Ordinary client players do not need the master; Co-op transfers the host save when they join. Do not upload the master publicly to this repository.
- **Server map data must be prepared separately:** `WotrDedicatedMapPatch` changes only in-memory map extents. It does not include, copy, or rewrite server `Main_map` navmesh/terrain data. Without matching data, pathfinding, town entry, or position sync problems can still occur.
- **Versions must match:** Clients, the server, and all players should use the same WOTR/Co-op/adapter versions. Mixing versions or different map data can cause unpredictable freezes, rubber-banding, or save issues.
- **Save compatibility:** Fixes act on the object graph and in-memory state at runtime; back up saves before upgrading mods or the adapter. Old saves are not guaranteed to migrate across all versions.
- **Windows / net48 target only:** The dedicated server environment must provide the .NET 8 runtime and the required desktop assembly resolution paths; see the README environment variables.
- **No automated in-game tests:** The repository only guarantees that the source compiles; co-op behavior must be verified in a real client and server environment.

## Troubleshooting

1. Confirm `BANNERLORD_DIR` points to the correct installation root at build time and that Co-op's `GameInterface.dll` and `0Harmony.dll` exist.
2. Check `Modules\WOTR.CoopAdapter\logs\adapter.log` and `adapter_boot.log` on the client/server for installation status and exception type names.
3. Confirm `WOTR.MotionProbe.dll` is in the same `bin` directory as `WOTR.CoopAdapter.dll`, and that `SubModule.xml` includes the second submodule.
4. On the server, confirm `WOTR_COOP_SERVER=1` (or the dedicated-server marker on the command line), the WOTR server assembly paths, and complete map data preparation.
5. If the tournament patch causes problems, first set `WOTR_TOURNAMENT_COMPAT_DISABLE=1` to determine whether that patch is the cause.
6. Do not publicly upload third-party logs containing personal SteamIDs, server addresses, tokens, or local paths; this adapter's own logs are redacted.

## License

Our own code is licensed under the MIT License; third-party names, game assets, and mod code belong to their respective owners. This repository grants no redistribution rights for any third-party game assets.
