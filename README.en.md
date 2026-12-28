# DADG Co-op Adapter

[简体中文](README.md) | English

Unofficial compatibility adapter source repository for **DADG (DellarteDellaGuerra)** — the *War of the Roses* total conversion — under Bannerlord Co-op. DADG is the mod's official short name; `WOTR.*` / `WOTR_*` in the repository name, project and assembly names, DLL filenames, environment variables, and class names are historical technical identifiers kept for compatibility with existing deployments. WOTR is only a historical shorthand for *War of the Roses* and is no longer used as the mod's short name.

This repository contains only the adapter, runtime fixes, and tournament compatibility patch written by us. It does **not** include *Mount & Blade II: Bannerlord*, War Sails, Co-op, DADG itself, localization packs, or any third-party DLLs, map data, save files, or game assets. Install the required game and mods legally yourself before use.

> This compatibility layer depends on internal implementations of Co-op, DADG, and the dedicated server, and is a version-sensitive runtime patch. The current source targets the test baseline below; re-verify after upgrading any component.

## Projects

| Project | Location | Purpose |
| --- | --- | --- |
| WOTR.CoopAdapter | `src/WOTR.CoopAdapter` | Core adapter: server-side DADG assembly bridge, map extents, weather grid, movement/pathfinding/town-entry repairs, village bound and ownership repair, privacy-preserving logging policy. |
| WOTR.MotionProbe | `src/WOTR.MotionProbe` | Server-side movement tick compatibility fix. Loaded as the second `SubModule` by the main adapter's `SubModule.xml`; contains no legacy diagnostic sampler and writes no probe logs. |
| WOTR.TournamentCompat | `src/WOTR.TournamentCompat` | Co-op compatibility patch for the DADG fighting tournament (`DadgFightingTournament`), including the mission-side launcher patch. |

`WOTR.MotionProbe.dll` must be placed in the same `bin` directory as `WOTR.CoopAdapter.dll`. Building the source produces three DLLs in total; see build and installation below.

## Tested baseline

The following mod combination was actually used during development (versions taken from the client log):

- Mount & Blade II: Bannerlord `v1.5.7.125802`
- War Sails / NavalDLC `v1.3.7.125802`
- Bannerlord.Harmony `v2.4.3.251`
- Bannerlord.UIExtenderEx `v3.0.3.0`
- Coop `v0.1.9.0`
- DADG (DellarteDellaGuerra) `v0.2.1.0`
- DADG_CNs `v1.1.0.0`
- DADGCrashFixes `v0.1.4.0`
- WOTR.CoopAdapter / WOTR.MotionProbe / WOTR.TournamentCompat `v0.1.0`

Other versions are not guaranteed to work. If upstream methods are renamed, change signature, or get fixed upstream, the adapter may skip the corresponding patch or fail entirely. See [docs/COMPATIBILITY.en.md](docs/COMPATIBILITY.en.md) (English) or [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) (Chinese).

## Prebuilt release packages

Besides the source, GitHub Releases provides prebuilt packages compiled from the source of the corresponding version tag (currently `v0.1.0`) for players who do not want to install the .NET SDK:

| Asset | Contents | Intended for |
| --- | --- | --- |
| `WOTR.Coop.Compat-v0.1.0-client.zip` | `Modules\WOTR.CoopAdapter` (`WOTR.CoopAdapter.dll`, `WOTR.MotionProbe.dll`, `SubModule.xml`) and `Modules\WOTR.TournamentCompat` (`WOTR.TournamentCompat.dll`, `SubModule.xml`) | Client players |
| `WOTR.Coop.Compat-v0.1.0-server.zip` | `Modules\WOTR.CoopAdapter` (`WOTR.CoopAdapter.dll`, `WOTR.MotionProbe.dll`, `SubModule.xml`, under `Win64_Shipping_Server`) | Dedicated server |
| `SHA256SUMS.txt` | SHA-256 checksums of the two archives and three DLLs | Download verification |

The prebuilt packages contain only our own three DLLs and two `SubModule.xml` files. They contain no third-party DLLs, game assets, map data, or save files. **They are not a complete server pack.** Client players can extract the client package and enable the modules. In addition to installing the third-party mods, the host/server operator must provide a clean DADG single-player Day-1 save as the **master single-player save**, plus matching DADG server `Main_map` navmesh/terrain data. Friends joining as clients do not need the master save; Co-op transfers the host's save to them on join. Build instructions from source are below.

> **Why a master single-player save is required:** When `warSails=true`, a dedicated server whose target `saveName` does not exist clones `Game Saves\default_new_game_warsails.sav` as the starting point for the new save. The vanilla War Sails blank template does not contain DADG clans, kingdoms, heroes, or settlements; cloning it directly leaves the server world incomplete. Copy a clean Day-1 save from your legally installed single-player DADG into the dedicated server as the `default_new_game_warsails.sav` master (in our tested deployment, the template source `Server\server-data\Game Saves\default_new_game_warsails.sav` and the runtime data directory `_runtime\DedicatedServer\Game Saves\default_new_game_warsails.sav` were the same master file). Do not upload a personal single-player save to this repository.

## Build

### Requirements

- Windows
- .NET SDK 8.0 (other SDKs supporting `net48` may work)
- .NET Framework 4.8 Developer Pack / reference assemblies
- An installed Bannerlord game and Coop (with `GameInterface.dll` and `0Harmony.dll`) for references

DADG is **not required to compile**, but is required at runtime together with its server assemblies.

### Commands

```powershell
# Option 1: environment variable (recommended; replace the placeholder with your actual install root)
$env:BANNERLORD_DIR = '<Bannerlord install root>'
dotnet build .\WOTR.Coop.Compat.sln -c Release

# Option 2: explicit property
dotnet build .\WOTR.Coop.Compat.sln -c Release -p:BannerlordDir="<Bannerlord install root>"
```

`BANNERLORD_DIR` / `BannerlordDir` points to the game installation root (it must contain `bin\Win64_Shipping_Client\TaleWorlds.CampaignSystem.dll` and `Modules\Coop\bin\Win64_Shipping_Client\0Harmony.dll`). The projects contain no hard-coded local paths; if the path is not set, the build fails with a clear error.

Outputs:

```text
src\WOTR.CoopAdapter\bin\Release\net48\WOTR.CoopAdapter.dll
src\WOTR.MotionProbe\bin\Release\net48\WOTR.MotionProbe.dll
src\WOTR.TournamentCompat\bin\Release\net48\WOTR.TournamentCompat.dll
```

## Installation

The main branch hosts source only and does not commit binary files; prebuilt packages are published only on GitHub Releases. If you use a prebuilt package, extract it and verify the directory layout below. If you build from source, copy the outputs into the same layout. Back up your existing mod directories and saves before deploying.

### Client

1. Confirm that the vanilla game, War Sails, Coop, Harmony, UIExtenderEx, DADG, localization, and crash-fix mods are installed as required by your DADG co-op mod pack/launcher.
2. Place the adapter files at:
   - `Modules\WOTR.CoopAdapter\SubModule.xml`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client\WOTR.CoopAdapter.dll`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client\WOTR.MotionProbe.dll`
3. Place the tournament compatibility module (included in the client package; enable it if needed) at:
   - `Modules\WOTR.TournamentCompat\SubModule.xml`
   - `Modules\WOTR.TournamentCompat\bin\Win64_Shipping_Client\WOTR.TournamentCompat.dll`
4. Enable the modules in your mod pack/launcher order. The reference order for the tested combination is: `Bannerlord.Harmony` → `Bannerlord.UIExtenderEx` → official modules → `Coop` → `WOTR.CoopAdapter` → `DellarteDellaGuerra` → localization/crash-fix patches. Follow your actual mod pack and launcher, and do not modify the original DADG files.

### Dedicated server

1. First prepare the DADG server directory, Co-op server assemblies, and dedicated server configuration required by the original mod pack.
2. **Master single-player save (required):** Prepare a clean DADG single-player Day-1 save as the server's `default_new_game_warsails.sav` master (in our tested deployment, `Server\server-data\Game Saves\default_new_game_warsails.sav` and `_runtime\DedicatedServer\Game Saves\default_new_game_warsails.sav` were the same master). On first start with a new `saveName`, the server clones it into an independent co-op save. Do not keep playing directly on the master as if it were the co-op progress save. The vanilla War Sails blank template lacks DADG world data and cannot replace this master.
3. Place the adapter files at:
   - `Modules\WOTR.CoopAdapter\SubModule.xml`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Server\WOTR.CoopAdapter.dll`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Server\WOTR.MotionProbe.dll`
4. The server also needs the installed DADG server assemblies (the adapter loads `DellarteDellaGuerra.Integration.dll`, `Bannerlord.Cannons.dll`, `Bannerlord.PrivateWars.dll`, and `PocColor.Integration.dll` from `Modules\DellarteDellaGuerra\bin\Win64_Shipping_Server`). These files are not in this repository.
5. **Map data:** `WotrDedicatedMapPatch` only aligns the map extents to the DADG range in server memory; it does not copy or rewrite any map files. The matching map data required by the server (such as the replaced `Main_map` navmesh/terrain files) must be prepared separately according to the original mod pack/server installation steps.
6. When starting the server, explicitly setting `WOTR_COOP_SERVER=1` is recommended. If the server directory layout is not the standard `<Game>\Modules\...`, also set `WOTR_COOP_SERVER_MODULES`, `WOTR_COOP_CLIENT_ROOT`, etc. as needed.
7. The server does not need `WOTR.TournamentCompat`; when Missions is missing, that module automatically skips the client mission-side patches.

> Important: the client, server, and all players must use the same DADG, Co-op, and adapter build versions. A missing DADG master single-player save leaves a newly created server world incomplete; mismatched map data/navmesh causes pathfinding or position-validation problems. Do not deploy DLLs alone while ignoring master save and map data preparation.

## Environment variables

| Variable | Applies to | Description |
| --- | --- | --- |
| `WOTR_COOP_SERVER` | Server | Set to `1` to force dedicated-server mode; otherwise the adapter tries to detect `dedicatedcustomserver` / `DedicatedServer.Windows` from the command line. |
| `WOTR_COOP_ADAPTER_HOME` | Both | Override the adapter module directory (defaults to the directory containing the DLL). |
| `WOTR_COOP_ADAPTER_LOG_DIR` | Both | Override the boot log directory (default `<module directory>\logs`). |
| `WOTR_COOP_SERVER_MODULES` | Server | Override the server `Modules` root; defaults to inferring it upward from the module directory. |
| `WOTR_COOP_CLIENT_ROOT` | Server | Point to the client game root used to resolve client-only UI/reflection assemblies; the standard client layout is auto-detected. |
| `WOTR_COOP_WINDOWSDESKTOP_DIR` | Server | Directory containing desktop assemblies such as `System.Windows.Forms` when missing on the server. |
| `WOTR_TOURNAMENT_COMPAT_DISABLE` | Client | Set to `1`/`true`/`yes`/`on` to disable the tournament compatibility patch. |
| `WOTR_TOURNAMENT_COMPAT` | Client | Set to `0`/`false`/`off`/`disabled` to disable the tournament compatibility patch. |

## Logging and privacy

- `WOTR.CoopAdapter` writes runtime status by default only to `logs\adapter.log` and `logs\adapter_boot.log` under the module directory; the log path can be overridden with an environment variable.
- Normal logs keep only aggregate information such as stages, results, exception type names, and counts. They do not record command-line arguments, SteamIDs, player names, server addresses, tokens, raw coordinates, full exception stacks, or local absolute paths. Output also passes through `WotrPrivacy` path/coordinate redaction.
- `WOTR.MotionProbe` prints one type/count status line to the console only when removing the Co-op prefix succeeds or fails. It does not install the legacy `motion_probe.log` diagnostic sampler and writes no files.
- `WOTR.TournamentCompat` writes patch status only to Console/Debug and creates no log files.
- Logs written by third-party mods (Co-op, DADG, dedicated server, etc.) are outside this repository's control.

## Development and documentation

- [docs/ARCHITECTURE.en.md](docs/ARCHITECTURE.en.md): module structure, patch responsibilities, startup flow, and logging policy (English)
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): Chinese original
- [docs/COMPATIBILITY.en.md](docs/COMPATIBILITY.en.md): version baseline, version-sensitive points, known limitations, and troubleshooting (English)
- [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md): Chinese original

Before committing, run at least:

```powershell
dotnet build .\WOTR.Coop.Compat.sln -c Release
```

## License and notices

Our own code in this repository is licensed under the [MIT License](LICENSE). Names and code of Bannerlord, War Sails, Co-op, DADG (DellarteDellaGuerra), Harmony, UIExtenderEx, etc. belong to their respective owners; this repository is not affiliated with or endorsed by TaleWorlds, the Co-op authors, or the DADG team. Do not commit third-party game assets to this repository.
