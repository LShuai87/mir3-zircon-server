# mir3-zircon-server

传奇三国际服（Zircon）的开发仓库，包含游戏服务端、Windows 客户端、资源与补丁维护工具，以及独立运行的假人服务。主要使用 C#、**.NET Framework 4.8**、**DevExpress WinForms 24.2.8** 和 SlimDX。

## 项目结构

| 目录 | 用途 |
| --- | --- |
| [`Server/`](Server/) | 游戏服务端、管理界面、地图与角色逻辑。 |
| [`Client/`](Client/) | `Zircon.exe` 客户端，包含游戏界面、渲染、寻路和挂机辅助。 |
| [`Library/`](Library/) | 客户端与服务端共用的网络协议、游戏数据类型和文件数据库实现；根目录的 `MirDB/` 是未加入解决方案的遗留工程。 |
| [`BotService/`](BotService/) · [`BotContracts/`](BotContracts/) | 独立假人服务及其网关契约。它与客户端挂机辅助是两套功能。 |
| [`Launcher/`](Launcher/) · [`Patcher/`](Patcher/) · [`PatchManager/`](PatchManager/) · [`ImageManager/`](ImageManager/) | 启动器、补丁程序及补丁和图像资源管理工具。 |
| [`build/`](build/) · [`tests/`](tests/) · [`docs/`](docs/) | 构建与打包脚本、回归测试、开发文档。 |

## 快速开始

1. **准备环境。** 在 Windows 安装 Visual Studio 2022 的“.NET 桌面开发”工作负载、.NET Framework 4.8 Developer Pack 和 DevExpress WinForms 24.2.8。仓库不附带 DevExpress 商业程序集；若安装路径未被自动识别，参见[编译与调试说明](docs/build-and-debug.md)中的 `DevExpressAssemblyPath` 设置。
2. **编译解决方案。** 在 Visual Studio 打开 `Zircon Server.sln`，选择 `Debug | Any CPU` 后重新生成解决方案；也可在 Visual Studio Developer PowerShell 中，从仓库根目录运行：

   ```powershell
   MSBuild.exe '.\Zircon Server.sln' /t:Build /p:Configuration=Debug '/p:Platform=Any CPU' /m /nologo
   ```

   默认输出到仓库**上一级**的 `Debug\Server\Server.exe`（x64）和 `Debug\Client\Zircon.exe`（x86）。`BotService.exe` 默认输出到仓库内的 `BotService\bin\Debug\`。构建 Release 时，将路径中的 `Debug` 换成 `Release`。
3. **准备运行数据。** 服务端工作目录需要匹配的 `Database\System.db`、地图 `Map\` 和 `Server.ini`；客户端工作目录需要匹配的 `Data\`、`Map\`、`Sound\` 等资源。编译不会生成游戏数据，根目录的 `System.db` 也不会自动复制到服务端。服务端会写入用户数据，请用可恢复的副本联调。
4. **启动本机联调。** 运行 `Server.exe`，在管理界面点击 **Start**；然后直接运行 `Zircon.exe`，不经过启动器或补丁程序。服务端默认监听 `127.0.0.1:7000`，客户端须在 `Zircon.ini` 明确启用本机地址：

   ```ini
   [Network]
   UseNetworkConfig=True
   IPAddress=127.0.0.1
   Port=7000
   ```

   服务端默认启用客户端版本校验。请将 `Server.ini` 中 `[System]` 的 `VersionPath` 指向本次使用的 `Zircon.exe`。工作目录、运行库、资源部署与调试细节见[编译与调试说明](docs/build-and-debug.md)。

## 客户端 UI 与功能文档

- **新旧 UI：** 无显式配置时默认尝试 `OfficialV1`，需要匹配的 `Data\GameUI\OfficialV1.Zl`；资源预检失败时回退旧 UI。可用 `Zircon.exe --game-ui-legacy` 临时启动旧 UI，不改写配置。全量打包使用 [`Build-ClientWithUi.ps1`](build/Build-ClientWithUi.ps1)；已有基础素材的客户端可用[新 UI 增量安装器说明](build/game-ui/README.md#给已有素材的电脑补装新-ui)。
- **客户端功能：** [挂机辅助](docs/design/auto-combat-assist-implementation-record.md)、[地图寻路与 NPC 目录](docs/design/map-navigation-and-npc-directory-design.md)、[移动平滑与地图阴影](docs/design/client-movement-smoothing-design.md)、[死亡回顾](docs/design/player-death-recap-design.md)。
- **独立假人服务：** 通过服务端专用 Bot Gateway 接入，需要显式启用网关；当前同机部署使用回环 HTTP。打包入口为 [`Build-BotService.ps1`](build/Build-BotService.ps1)。实现范围和验收边界见[系统设计](docs/design/dummy-player-system-design.md)、[T20 调查与进度](docs/design/dummy-player-t20-closure-plan.md)。

## 回归测试

从仓库根目录运行相应脚本；移动平滑和 HUD 布局测试默认使用已编译的 Debug 客户端：

```powershell
.\tests\Run-ClientAssetsTests.ps1
.\tests\Run-SmoothMovementTests.ps1
.\tests\Run-GameUiHudLayoutTests.ps1
.\tests\dummy-player\Run-BotGatewayTests.ps1
```

假人持续战斗和容量测试的参数、隔离方式及判定标准见[负载验收说明](tests/dummy-player/CombatLoad.README.md)。仓库保留调查报告、运行清单和摘要；原始性能追踪、转储和运行快照保留在本地，见[诊断证据说明](docs/design/evidence/README.md)。
