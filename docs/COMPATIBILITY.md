# 兼容性与限制

## 验证基线

| 组件 | 版本 |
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

## 版本敏感点

适配器通过 Harmony 与反射定位上游实现。以下位置变更会直接影响对应功能：

- Co-op v0.1.9 的 `GameInterface.Services.MobileParties.Patches.ParallelRobustnessPatches` 对 `CampaignTickCacheDataStore.ParallelTickMovingParties` 的 prefix（`WOTR.MotionProbe` 依赖此类型名）。
- 专用服务端 `DedicatedServer.Core` 的 `A.i` 地图范围描述结构、`DedicatedServer.MapExtents.A(i)` 与 `Parse(string)`（`WotrDedicatedMapPatch`）。
- 原版 `DefaultMapWeatherModel.GetNodePositionForWeather` 及天气缓存字段（`WotrWeatherGridGuard`）。
- Co-op 的 `MobilePartyBehaviorSnapshot.ApplyBehavior`、`PartyNavigationRepair`、`SettlementEncounterDistanceValidator`、`MobileParty.ApplyForcedPosition`、`ParallelRobustnessPatches` 相关类型与方法名（多个运行期修复）。
- Co-op 的 `GameInterface.Services.Tournaments.*`、`Missions.Tournaments.CoopTournamentLauncher` 与 DADG 的 `DellarteDellaGuerra.Tournament.Api.DadgFightingTournament`（竞技大赛补丁）。
- WOTR 的 `DellarteDellaGuerra.Integration.SubModule`、`Bannerlord.Cannons.SubModule`、`Bannerlord.PrivateWars.SubModule`、`PocColor.PocColorSubModule`（服务端桥接）。

若上游方法缺失，适配器会尽量跳过对应补丁并在日志中记录状态，而不是修改游戏文件。不能保证升级后功能自动恢复。

## 已知限制

- **不是完整联机模组**：本仓库只包含兼容适配层。WOTR 本体、Co-op、Harmony、UIExtenderEx、War Sails、本地化与崩溃修复等均需另行安装。
- **服务端地图数据需单独准备**：`WotrDedicatedMapPatch` 只改内存地图边界；不包含、不复制、不改写服务端 `Main_map` 网格/地形数据。缺少匹配数据仍可能出现寻路、进入城镇或位置同步异常。
- **版本必须一致**：客户端、服务端与所有玩家应使用同一 WOTR/Co-op/适配器版本。不同版本或不同地图数据混用可能造成不可预测的卡死、回弹或存档问题。
- **存档兼容性**：修复在运行期作用于对象图与内存状态；升级模组或适配器前请备份存档。不能保证旧存档在所有版本间可迁移。
- **仅 Windows / net48 目标**：专用服务端环境需提供 .NET 8 运行时与所需桌面程序集解析路径，见 README 环境变量。
- **无游戏内测试自动化**：仓库只保证源码可编译；联机行为需在实际客户端与服务端环境中验证。

## 故障排查

1. 确认构建时 `BANNERLORD_DIR` 指向正确安装根目录，且 Co-op 的 `GameInterface.dll`、`0Harmony.dll` 存在。
2. 检查客户端/服务端 `Modules\WOTR.CoopAdapter\logs\adapter.log`、`adapter_boot.log` 中的安装状态与异常类型名。
3. 确认 `WOTR.MotionProbe.dll` 与 `WOTR.CoopAdapter.dll` 位于同一 `bin` 目录，且 `SubModule.xml` 包含第二个子模块。
4. 服务端确认 `WOTR_COOP_SERVER=1`（或命令行含专用服务端标识）、WOTR 服务端程序集路径与地图数据准备完整。
5. 竞技大赛补丁异常时，可先设置 `WOTR_TOURNAMENT_COMPAT_DISABLE=1` 判断是否为该补丁导致。
6. 不要公开上传含个人 SteamID、服务器地址、令牌或本机路径的第三方日志；本适配器自身日志已做脱敏。

## 许可

自有代码采用 MIT License；第三方名称、游戏资源与模组代码归各自权利人所有。本仓库不授予任何第三方游戏资源的再分发权。
