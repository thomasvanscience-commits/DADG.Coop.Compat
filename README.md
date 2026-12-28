# DADG Co-op Adapter

[简体中文](README.md) | [English](README.en.md)

**DADG（DellarteDellaGuerra，中文社区常称《玫瑰战争》/ War of the Roses）** 在 Bannerlord Co-op 下的非官方兼容适配层源码仓库。DADG 是模组的正式简称；仓库名、项目与程序集名、DLL 文件名、环境变量和类名中的 `WOTR.*` / `WOTR_*` 是历史技术标识，为兼容既有部署而保留。WOTR 仅作为 War of the Roses 的题材缩写，不再用作模组简称。

本仓库只包含我们自己编写的适配器、运行时修复和竞技大赛兼容补丁。它**不包含**《骑马与砍杀 II：霸主》、War Sails、Co-op、DADG 本体、汉化包或任何第三方 DLL、地图数据、存档与游戏资源。使用前请自行合法安装对应游戏与模组。

> 兼容层依赖 Co-op、DADG 与专用服务端内部实现，属于版本敏感的运行时修补。当前源码对应下列测试基线；升级任何一方后应先重新验证。

## 项目组成

| 项目 | 位置 | 作用 |
| --- | --- | --- |
| WOTR.CoopAdapter | `src/WOTR.CoopAdapter` | 核心适配器：服务端 DADG 程序集桥接、地图边界、天气网格、移动/寻路/城镇进入修复、村庄归属与边界修复、隐私日志策略。 |
| WOTR.MotionProbe | `src/WOTR.MotionProbe` | 服务端移动 tick 兼容修复。由主适配器的 `SubModule.xml` 作为第二个 `SubModule` 加载；不包含旧诊断采样器，不写探针日志。 |
| WOTR.TournamentCompat | `src/WOTR.TournamentCompat` | Co-op 对 DADG 竞技大赛（`DadgFightingTournament`）的兼容补丁，含任务侧启动补丁。 |

`WOTR.MotionProbe.dll` 必须与 `WOTR.CoopAdapter.dll` 放在同一 `bin` 目录。源码编译后共得到 3 个 DLL，详见下方构建与安装。

## 测试基线

以下为开发时实际运行的模组组合（版本号取自客户端日志）：

- Mount & Blade II: Bannerlord `v1.5.7.125802`
- War Sails / NavalDLC `v1.3.7.125802`
- Bannerlord.Harmony `v2.4.3.251`
- Bannerlord.UIExtenderEx `v3.0.3.0`
- Coop `v0.1.9.0`
- DADG（DellarteDellaGuerra）`v0.2.1.0`
- DADG_CNs `v1.1.0.0`
- DADGCrashFixes `v0.1.4.0`
- WOTR.CoopAdapter / WOTR.MotionProbe / WOTR.TournamentCompat `v0.1.0`

其他版本不保证可用。内部方法改名、签名变化或上游修复后，适配器可能跳过对应补丁或直接失效，详见 [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md)。

## 预编译发布包

除源码外，GitHub Releases 提供由对应版本 tag 的源码编译的预编译包（当前版本 `v0.1.0`），适合不想安装 .NET SDK 的玩家：

| 发布物 | 内容 | 适用对象 |
| --- | --- | --- |
| `WOTR.Coop.Compat-v0.1.0-client.zip` | `Modules\WOTR.CoopAdapter`（`WOTR.CoopAdapter.dll`、`WOTR.MotionProbe.dll`、`SubModule.xml`）与 `Modules\WOTR.TournamentCompat`（`WOTR.TournamentCompat.dll`、`SubModule.xml`） | 客户端玩家 |
| `WOTR.Coop.Compat-v0.1.0-server.zip` | `Modules\WOTR.CoopAdapter`（`WOTR.CoopAdapter.dll`、`WOTR.MotionProbe.dll`、`SubModule.xml`，位于 `Win64_Shipping_Server`） | 专用服务端 |
| `SHA256SUMS.txt` | 两个压缩包与三个 DLL 的 SHA-256 校验值 | 下载校验 |

预编译包只包含本项目自有的 3 个 DLL 与 2 个 `SubModule.xml`，不包含任何第三方 DLL、游戏本体资源、地图数据或存档。**它不是完整的开服包**：客户端玩家解压并启用模块即可；服主/主机除安装第三方模组外，还必须自行准备干净的 DADG 单机 Day-1 存档作为**母版单机存档**，以及匹配的 DADG 服务端 `Main_map` 网格/地形数据。普通加入的朋友不需要母版存档，加入时由 Coop 传输主机存档。源码构建方式见下文。

> **为什么必须有母版单机存档**：`warSails=true` 时，专用服务端在目标 `saveName` 不存在时会克隆 `Game Saves\default_new_game_warsails.sav` 作为新档起点。原版 War Sails 空白模板不含 DADG 的家族、王国、英雄与定居点数据，直接克隆会导致服务端世界不完整。应把合法单机 DADG 安装中保存的干净 Day-1 存档复制为专用服务端的 `default_new_game_warsails.sav` 母版（本次实测部署中，模板来源 `Server\server-data\Game Saves\default_new_game_warsails.sav` 与运行数据目录 `_runtime\DedicatedServer\Game Saves\default_new_game_warsails.sav` 均为同一份母版）。不要将含个人信息的单机存档上传到本仓库。

## 构建

### 环境

- Windows
- .NET SDK 8.0（其他支持 `net48` 的 SDK 也可尝试）
- .NET Framework 4.8 Developer Pack / 参考程序集
- 已安装 Bannerlord 游戏本体，以及 Coop（含 `GameInterface.dll`、`0Harmony.dll`）用于引用

不需要安装 DADG 才能**编译**，但运行时需要 DADG 本体及其服务端程序集。

### 命令

```powershell
# 方式一：环境变量（推荐；把占位符替换为实际安装根目录）
$env:BANNERLORD_DIR = '<Bannerlord 安装根目录>'
dotnet build .\WOTR.Coop.Compat.sln -c Release

# 方式二：显式属性
dotnet build .\WOTR.Coop.Compat.sln -c Release -p:BannerlordDir="<Bannerlord 安装根目录>"
```

`BANNERLORD_DIR` / `BannerlordDir` 指向游戏安装根目录（其下应有 `bin\Win64_Shipping_Client\TaleWorlds.CampaignSystem.dll` 和 `Modules\Coop\bin\Win64_Shipping_Client\0Harmony.dll`）。项目内没有任何硬编码的本机路径；未设置该路径时构建会直接给出明确错误。

产物：

```text
src\WOTR.CoopAdapter\bin\Release\net48\WOTR.CoopAdapter.dll
src\WOTR.MotionProbe\bin\Release\net48\WOTR.MotionProbe.dll
src\WOTR.TournamentCompat\bin\Release\net48\WOTR.TournamentCompat.dll
```

## 安装

仓库主分支只托管源码，不提交二进制文件；预编译包仅在 GitHub Releases 发布。直接使用预编译包的玩家解压后按下列目录结构确认文件即可；自行编译时按同样的目录结构复制产物。部署前请备份现有模组目录与存档。

### 客户端

1. 确认已按 DADG 联机整合包/启动器要求安装好原版游戏、War Sails、Coop、Harmony、UIExtenderEx、DADG、汉化与修复模组。
2. 将适配器文件放到以下位置：
   - `Modules\WOTR.CoopAdapter\SubModule.xml`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client\WOTR.CoopAdapter.dll`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client\WOTR.MotionProbe.dll`
3. 竞技大赛兼容模块（客户端发布包已附带，可按需启用）放入：
   - `Modules\WOTR.TournamentCompat\SubModule.xml`
   - `Modules\WOTR.TournamentCompat\bin\Win64_Shipping_Client\WOTR.TournamentCompat.dll`
4. 按整合包/启动器的顺序启用模块。测试组合的参考顺序为：`Bannerlord.Harmony` → `Bannerlord.UIExtenderEx` → 官方模块 → `Coop` → `WOTR.CoopAdapter` → `DellarteDellaGuerra` → 本地化/崩溃修复补丁；实际请以你使用的整合包和启动器为准，不要改动原有 DADG 文件。

### 专用服务端

1. 先准备原整合包要求的 DADG 服务端目录、Coop 服务端程序集与专用服务端配置。
2. **母版单机存档（必须）**：将干净的 DADG 单机 Day-1 存档准备为服务端的 `default_new_game_warsails.sav` 母版（本次实测中，`Server\server-data\Game Saves\default_new_game_warsails.sav` 与 `_runtime\DedicatedServer\Game Saves\default_new_game_warsails.sav` 使用同一份母版）。首次用新 `saveName` 启动时，服务端会克隆它生成独立联机存档；不要把母版当作联机进度直接继续写。原版 War Sails 空白模板不含 DADG 世界数据，不能替代该母版。
3. 将适配器文件放到以下位置：
   - `Modules\WOTR.CoopAdapter\SubModule.xml`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Server\WOTR.CoopAdapter.dll`
   - `Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Server\WOTR.MotionProbe.dll`
4. 服务端同样需要已安装的 DADG 服务端程序集（适配器会从 `Modules\DellarteDellaGuerra\bin\Win64_Shipping_Server` 加载 `DellarteDellaGuerra.Integration.dll`、`Bannerlord.Cannons.dll`、`Bannerlord.PrivateWars.dll`、`PocColor.Integration.dll`）。这些文件不在本仓库中。
5. **地图数据**：`WotrDedicatedMapPatch` 只会在服务端内存中把地图边界对齐到 DADG 范围，不会复制或改写任何地图文件。服务端所需的匹配地图数据（如替换后的 `Main_map` 网格/地形文件）必须按原整合包/服务端安装步骤另行准备。
6. 启动服务端时建议显式设置 `WOTR_COOP_SERVER=1`。若服务端目录结构不是标准 `<Game>\Modules\...`，再按需设置 `WOTR_COOP_SERVER_MODULES`、`WOTR_COOP_CLIENT_ROOT` 等变量。
7. 服务端不需要 `WOTR.TournamentCompat`；该模块缺少 Missions 时会自动跳过客户端任务侧补丁。

> 重要：客户端、服务端和所有联机玩家必须使用相同版本的 DADG、Co-op 与适配器源码构建产物。服务端缺少 DADG 母版单机存档会导致新建联机世界数据不完整；地图数据/网格不一致会导致寻路或位置校验问题。不能只部署 DLL 而忽略母版存档与地图数据准备。

## 环境变量

| 变量 | 适用角色 | 说明 |
| --- | --- | --- |
| `WOTR_COOP_SERVER` | 服务端 | 设为 `1` 强制按专用服务端运行；否则会尝试从命令行识别 `dedicatedcustomserver` / `DedicatedServer.Windows`。 |
| `WOTR_COOP_ADAPTER_HOME` | 两端 | 覆盖适配器模块目录（默认取 DLL 所在目录）。 |
| `WOTR_COOP_ADAPTER_LOG_DIR` | 两端 | 覆盖启动日志目录（默认 `<模块目录>\logs`）。 |
| `WOTR_COOP_SERVER_MODULES` | 服务端 | 覆盖服务端 `Modules` 根目录；默认从模块目录向上推算。 |
| `WOTR_COOP_CLIENT_ROOT` | 服务端 | 指向客户端游戏根目录，用于解析仅客户端提供的 UI/反射程序集；标准客户端布局会自动探测。 |
| `WOTR_COOP_WINDOWSDESKTOP_DIR` | 服务端 | 当服务端缺少 `System.Windows.Forms` 等桌面程序集时，指定其所在目录。 |
| `WOTR_TOURNAMENT_COMPAT_DISABLE` | 客户端 | 设为 `1`/`true`/`yes`/`on` 可禁用竞技大赛兼容补丁。 |
| `WOTR_TOURNAMENT_COMPAT` | 客户端 | 设为 `0`/`false`/`off`/`disabled` 可禁用竞技大赛兼容补丁。 |

## 日志与隐私

- `WOTR.CoopAdapter` 默认只向模块目录下的 `logs\adapter.log` 与 `logs\adapter_boot.log` 写运行状态，日志路径可通过环境变量覆盖。
- 正常日志只保留阶段、结果、异常类型名、计数等聚合信息；不记录命令行参数、SteamID、玩家名、服务器地址、令牌、原始坐标、完整异常堆栈或本机绝对路径。日志输出前还会经过 `WotrPrivacy` 的路径/坐标脱敏。
- `WOTR.MotionProbe` 只在成功移除 Coop 前缀或失败时向控制台输出一条类型/计数状态，不安装旧版 `motion_probe.log` 诊断采样器，也不写文件。
- `WOTR.TournamentCompat` 仅向控制台/Debug 输出补丁状态，不创建日志文件。
- 第三方模组（Coop、DADG、专用服务端等）自己的日志不在本仓库控制范围内。

## 开发与文档

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)：模块结构、补丁职责、启动流程与日志策略
- [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md)：版本基线、版本敏感点、已知限制与故障排查

提交前请至少运行：

```powershell
dotnet build .\WOTR.Coop.Compat.sln -c Release
```

## 许可与声明

本仓库自有代码采用 [MIT License](LICENSE)。Bannerlord、War Sails、Co-op、DADG（DellarteDellaGuerra）、Harmony、UIExtenderEx 等名称与代码归各自权利人所有；本仓库与 TaleWorlds、Co-op 作者及 DADG 制作组无隶属或官方关联。请勿将第三方游戏资源提交到本仓库。
