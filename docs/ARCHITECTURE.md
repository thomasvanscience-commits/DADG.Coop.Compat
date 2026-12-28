# 架构与补丁说明

[简体中文](ARCHITECTURE.md) | [English](ARCHITECTURE.en.md)

## 总览

DADG（DellarteDellaGuerra）是大型 total conversion，地图尺寸、势力、村庄归属、竞技大赛与寻路网格都不同于原版。Bannerlord Co-op v0.1.9 的若干服务端校验、寻路修复和会话同步按原版假设编写；专用服务端对 DADG 的加载路径又与客户端不同。本适配器不修改任何第三方文件，只在进程内加载补丁并修正运行期对象状态。

```text
客户端 Bannerlord
  └─ WOTR.CoopAdapter.dll (SubModule)
       ├─ 初始化/角色识别/程序集解析
       ├─ WotrRuntime 通用兼容守卫
       ├─ 每帧幂等安装各类运行期修复
       └─ 第二 SubModule: WOTR.MotionProbe.dll (仅服务端生效)

专用服务端 Bannerlord
  └─ WOTR.CoopAdapter.dll (SubModule)
       ├─ 加载 DADG 服务端程序集并补齐服务端 DI/回退路径
       ├─ 修复服务端地图边界、天气网格、寻路/进入城镇状态
       └─ WOTR.MotionProbe: 恢复带缓存回写的原版移动 tick

客户端/服务端按需
  └─ WOTR.TournamentCompat.dll: Co-op 竞技大赛对 DADG 战斗型赛事的兼容
```

## WOTR.CoopAdapter

入口为 `SubModule`（`src/WOTR.CoopAdapter/SubModule.cs`）：

- `OnSubModuleLoad` 调用 `Initialise`，识别客户端/服务端、注册程序集解析并调用 `WotrRuntime.EnsureLoaded()`。
- `OnApplicationTick` 只做幂等的安装/修复调用，不采样玩家或派系对象。
- `SubModule.xml` 在加载 `WOTR.CoopAdapter.dll` 后加载第二个子模块 `WOTR.MotionProbe.dll`。

### WotrRuntime.cs

服务端生命周期桥接与通用兼容层：

- 客户端：原版 DADG 模块由 Bannerlord 自己加载，本类只安装通用空值/生命周期守卫后返回。
- 服务端：从 `DellarteDellaGuerra\bin\Win64_Shipping_Server` 加载 DADG 的 Integration、Cannons、PrivateWars、PocColor 程序集并调用其加载器；必要时补齐服务端 DI 注册与回退路径。
- 内存中的兼容守卫包括：技能数据缺失、贸易/原版任务加载、AI 访问目标刷新、AutoSync 空值保护、NavalDLC 安全区/捕鱼增援、客户端专属模块校验过滤、战役生命周期回调隔离等。

### 地图与模拟

| 类 | 职责 |
| --- | --- |
| `WotrDedicatedMapPatch` | 服务端启用 WarSails 时专用加载器读取的是 NavalDLC 的轻量 `Main_map`；用 Harmony postfix 让 `DedicatedServer.MapExtents` 采用 DADG 边界 `borderMin [0,0]`、`borderMax [1000,1120]`、`borderMaxHeight 620`、`terrainSize [1120,1120]`。只改内存结果，不改地图文件。 |
| `WotrWeatherGridGuard` | 服务端天气节点网格越界保护：对 `DefaultMapWeatherModel` 的节点位置计算做服务端 clamp，避免越界坐标造成 `IndexOutOfRangeException` 使移动 tick 中断。 |
| `WotrNavigationRepair` | 服务端离散命令修复：Co-op 行为快照可能把内陆目标标成非陆地，原版将其当航海目标寻路失败。该类在 `MobilePartyBehaviorSnapshot.ApplyBehavior` 完成后修正玩家的陆地导航域标志；另修复 AI 移动目标点。不修改并行移动管线。 |
| `WotrRiverRescue` | 服务端安全网：定期检查卡在河流/湖泊/无效网格面的陆地队伍，移到最近可用陆地并重置路径。 |
| `WotrStuckUnsticker` | 修复 DADG 城镇大门网格孤岛死锁：对已在目标附近但 `_aiPathNotFound` 的陆地队伍（玩家与 AI 村民/巡逻队）移动到最近有效陆地网格中心并清空路径缓存。 |
| `WotrSettlementAccessRepair` | 服务端城镇进入校验守卫：校验前把服务端玩家位置对齐到客户端最新权威位置，避免大城镇入口因服务端位置滞后被拒绝并回弹。 |
| `WotrForcedPositionGuard` | 拦截 Co-op 的过期强制位置包，避免陆地行走中的玩家被拉回旧网格面中心；大于 150 单位的主动传送（城镇/港口切换）仍放行。 |
| `WotrVillageBoundRepair` | 修复 Co-op 生成存档反序列化后丢失的 `Village.Bound` 链接，并从 DADG 的 `settlements.xml` 初始化城镇/城堡所属派系；不覆盖已被玩家征服的 DADG 派系归属。服务端另可从 XML 加载缺失的派系/家族数据。只读游戏 XML。 |

### 隐私与日志

- `WotrPrivacy`：正常日志脱敏 Windows 路径与坐标对；异常日志只记录异常类型名。
- `SubModule.Log` / `BootLog`：写模块目录 `logs\`，内容为阶段状态、方法名、计数与异常类型；不记录命令行参数、玩家名、SteamID、令牌、服务器地址或完整异常堆栈。
- `SubModule.Diag` 是保留的脱敏诊断辅助方法，默认无调用者、不开启任何采样器。

## WOTR.MotionProbe

`src/WOTR.MotionProbe/MotionProbe.cs` 是独立项目，由主适配器 `SubModule.xml` 作为第二个子模块加载。

- 仅在服务端角色运行（`WOTR_COOP_SERVER=1` 或专用服务端命令行）。
- 反射定位 `CampaignTickCacheDataStore.ParallelTickMovingParties`，通过 Harmony 补丁信息找到 Co-op `ParallelRobustnessPatches` 安装的 prefix owner，并只移除这些 prefix，让原版带缓存回写的 tick 恢复执行。
- 若 Co-op prefix 尚未安装或移除后仍残留，则在应用 tick 中低频重试；成功后不再操作。
- 不安装旧版 `motion_probe.log` 坐标/派系采样补丁，不写任何文件；只在控制台打印移除计数或异常类型。
- 与 `WotrRuntime` 中的旧同名 tick 修复不同，本项目是仓库中唯一保留的移动 tick 修复实现，避免重复卸载。

## WOTR.TournamentCompat

`TournamentCompatPatches.EnsureInstalled()` 在 `SubModule.OnSubModuleLoad` 与 `OnGameStart` 幂等调用：

- 对 Co-op `GameInterface` 的以下方法安装类型检查 transpiler：`TournamentGameInterface.TryResolveFreezeContext`、`TryApplyLockedPrize`、`TournamentSessionHandler.TryResolveJoinSession`、`TournamentStateSyncHandler.CreateStateSnapshot`。
- 类型检查由只接受原版 `FightTournamentGame` 扩展为接受原版 `FightTournamentGame` 或 DADG `DadgFightingTournament`。
- 前缀 `CoopTournamentCampaignBehavior.IsSupportedTournament` 同样放行 DADG 战斗赛事；`TournamentGameInterface.LockPrizeForFrozenRoster` 前缀保留 DADG 奖品。
- 客户端 `Missions` 存在时，对 `Missions.Tournaments.CoopTournamentLauncher.OpenCoopTournament` 安装同一 transpiler；专用服务端没有 `Missions` 时自动跳过并记录。
- 只向 Console/Debug 输出，不创建日志文件。可通过 `WOTR_TOURNAMENT_COMPAT_DISABLE` 或 `WOTR_TOURNAMENT_COMPAT` 禁用。

## 构建结构

- `Directory.Build.props` 统一从 `BannerlordDir` / `BANNERLORD_DIR` 解析游戏路径，并在路径缺失或无效时让构建失败。
- 三个项目均为 `net48`，引用游戏与 Co-op 程序集但设置 `Private=false`，不把第三方 DLL 复制到输出目录。
- 解决方案：`WOTR.Coop.Compat.sln`。
