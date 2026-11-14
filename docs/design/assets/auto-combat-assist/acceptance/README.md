# 战斗辅助验收证据

日期：2026-11-13。核心实现/离线回归通过；真实四职业联机与长期性能待验收。

源码分支 `feat/auto-combat-assist`，基线 `8d94e351665e22c8d415360475a997f17e0ebd3f`，新增代码尚未提交。`manifest.json` 保存当前实现/测试的文件摘要和构建产物摘要，基线提交号不能单独重现未提交修改。

## 验收矩阵

| 项目 | 状态 | 证据 |
| --- | --- | --- |
| Debug、Release 构建；Client x86 | PASS | [build.txt](build.txt) |
| 选怪/设置/执行器 63 项 | PASS | [regression-core.txt](regression-core.txt) |
| 实际主控制器 15 场景 / 75 断言；无窗口无 D3D | PASS | [regression-core.txt](regression-core.txt)，场景/传输为适配替身 |
| 实际客户端战斗接入 571 项 | PASS | [regression-ui.txt](regression-ui.txt)、[场景结果](auto-combat-scene-result.txt)、[悬浮按钮验证](floating-button-verification.txt) |
| 导航搜索、移动门、控制器与真实界面 | PASS | core / UI 日志 |
| 原连接取消、怪物 HUD、布局合约 | PASS | core / UI 日志 |
| Legacy / OfficialV1 六分辨率挂机页 | PASS：布局与隔离操作 | UI 日志及下方两张关键截图，完整截图路径见 manifest |
| 真实 WindowSet、完整离线场景回归 | PASS | UI 日志；既有回环测试使用合成账号/世界 |
| 四职业真实连续在线战斗、自动喝药/辅助共存 | 待验收 | 未使用真实游戏账号/服务端 |
| 高延迟及长时间 x86 性能、可见对象规模/峰值内存 | 待验收 | 已有预算/计数器，未做真实负载测量 |
| 正式发布与 OfficialV1 门禁 | 未执行 | 正式启用门禁保持原值 |

完整实现说明及反馈限制见[实施记录](../../../auto-combat-assist-implementation-record.md)。

## 重现命令

在 worktree 仓库根目录执行。原资源目录只作为隔离测试输入，测试运行使用临时副本。

```powershell
$combatMsbuild = 'D:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe'
& $combatMsbuild '.\Zircon Server.sln' /t:Build /p:Configuration=Debug '/p:Platform=Any CPU' /m /nologo /v:minimal
& $combatMsbuild '.\Zircon Server.sln' /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /m /nologo /v:minimal
& .\tests\Run-AutoCombatTests.ps1
& .\tests\Run-AutoCombatControllerTests.ps1
$combatPackage = 'E:\workspace\Debug\Client\Data\GameUI\OfficialV1.Zl'
$combatData = 'E:\workspace\Debug\Client\Data'
$combatEvidence = Join-Path (Split-Path $PWD -Parent) ('evidence/recheck-' + [guid]::NewGuid().ToString('N'))
& .\tests\Run-AutoCombatSceneTests.ps1 -PackagePath $combatPackage -LegacyDataDirectory $combatData -EvidenceDirectory (Join-Path $combatEvidence 'combat-scene')
& .\tests\Run-NavigationSearchTests.ps1
& .\tests\Run-NavigationMoveGateTests.ps1
& .\tests\Run-MapNavigationControllerTests.ps1
& .\tests\Run-MapNavigationUiTests.ps1
& .\tests\Run-ClientConnectionAttemptTests.ps1
& .\tests\Run-MonsterHudTests.ps1
& .\tests\Run-GameUiLayoutContractTests.ps1
& .\tests\Run-GameUiWindowSetTests.ps1 -PackagePath $combatPackage -EvidenceDirectory (Join-Path $combatEvidence 'window-set')
& .\tests\Run-GameUiFullSceneTests.ps1 -PackagePath $combatPackage -LegacyDataDirectory $combatData -EvidenceDirectory (Join-Path $combatEvidence 'full-scene') -NoScreenshots
git -c core.whitespace=cr-at-eol diff --check
```

完整离线场景的 `-NoScreenshots` 只关闭截图和像素比较，不代表通过最终视觉验收。挂机场景测试自行保存截图；本目录选择两张 1024×768 图片，另有 1280×800、1366×768、1440×900、1600×900、1920×1080 的两种界面截图保存在外部 evidence 目录。

## 关键截图

OfficialV1 使用现有 preview 路径，不改变正式门禁。黑色地图为合成空地图，DX 截图不含 WinForms 原生输入覆盖层，数值框看似空白不能替代原生窗口最终视觉检查。

![OfficialV1 挂机页 1024x768](officialv1-1024x768.png)

![Legacy 挂机页 1024x768](legacy-1024x768.png)

## 可拖动悬浮开关

2026-11-14 更新：使用用户提供的两张截图中的同款圆形双剑图案，裁出 40×40 透明背景 PNG 并嵌入 Client，尺寸与“铺”按钮一致。默认使用第一张图，悬停使用第二张高亮图；保留素材中的“自动”文字。开启自动战斗后，两帧每 450 毫秒交替一次，鼠标悬停时也保持闪烁；后台暂停仍属于已开启状态，继续闪烁。关闭或自动停止后恢复静态悬停/默认图，当前状态、停止原因与操作说明由提示显示。

左键点击启停，按住拖动；超过 5 像素后本次手势只移动。共用挂机页配置，无需打开设置；关闭状态也能拖动，窗口缩小时限制在可见边界内，失焦取消拖动。位置仅在当前游戏场景保留。

真实 Client 场景测试 571 项通过，包含两套皮肤、六种分辨率、拖动与启停、失焦/销毁、默认/悬停图像差异，以及闪烁首帧、450 毫秒切帧、900 毫秒循环和停止恢复静态的实际像素对比。完整离线场景与其他历史回归结果的批次见 [floating-button-verification.txt](floating-button-verification.txt)。

![默认、悬停与开启后的两帧](floating-states.png)
