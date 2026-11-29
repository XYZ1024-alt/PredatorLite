<p align="right">
  <a href="README.md">English</a> | <b>简体中文</b>
</p>

<div align="center">
  <img src="src/PredatorLite.App/Assets/PredatorLiteFluent.png" alt="PredatorLite 图标" width="96" height="96" />
  <h1>PredatorLite</h1>
  <p><strong>轻量、普通用户权限、安全优先的 Acer Predator 设备 PredatorSense 替代方案。</strong></p>
  <p>
    <a href="https://github.com/XYZ1024-alt/PredatorLite/releases"><img src="https://img.shields.io/badge/release-v1.3.0-0284C7" alt="版本 v1.3.0" /></a>
    <a href="https://github.com/XYZ1024-alt/PredatorLite/actions/workflows/build.yml"><img src="https://github.com/XYZ1024-alt/PredatorLite/actions/workflows/build.yml/badge.svg" alt="构建状态" /></a>
    <img src="https://img.shields.io/badge/Windows%2011-24H2%20x64-0078D4" alt="Windows 11 24H2 x64" />
    <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT 许可证" /></a>
  </p>
  <p>
    <a href="#下载与安装">下载安装</a> ·
    <a href="#功能特性">功能特性</a> ·
    <a href="#兼容性">兼容性</a> ·
    <a href="#安全模型">安全模型</a> ·
    <a href="#acer-服务依赖">服务依赖</a> ·
    <a href="#从源码构建">源码构建</a>
  </p>
</div>

<p align="center">
  <img src="docs/images/readme-zh-CN.png" alt="PredatorLite 界面截图（简体中文）" width="840" />
</p>

PredatorLite 是面向 Acer Predator 设备的独立、非官方 Windows 11 控制工具。它基于 .NET 10 与 WinUI 3 Fluent 2 视觉体系构建，以普通用户权限提供运行模式、风扇曲线、RGB 灯光、显卡连接方式、屏幕与电池控制以及实时硬件监控，并通过实时后端能力探测逐项开放硬件写入，而非盲目写入固件。

> [!NOTE]
> PredatorLite 不是 Acer 官方产品，也不隶属于或代表 Acer 授权。硬件控制存在一定风险，使用前请阅读[硬件安全边界](docs/hardware-safety.md)。

## 下载与安装

PredatorLite 提供两个相互替代的分发渠道，每个正式版本均从同一版本号与同一源码提交构建：

| | [GitHub Releases](https://github.com/XYZ1024-alt/PredatorLite/releases) | [Microsoft Store（`9PBFRHTRXL2Q`）](https://apps.microsoft.com/detail/9PBFRHTRXL2Q) |
| --- | --- | --- |
| **发布通道** | Stable、RC、Beta | 仅 Stable 正式版 |
| **分发格式** | Inno Setup 安装程序（`.exe`）与便携 ReadyToRun `.zip`（附带 `.sha256` 校验文件） | MSIX 安装包（自带 `.NET 10` 运行时） |
| **运行库前提** | 需安装 [.NET 10 Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0) 与 [Windows App Runtime 2.3 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) | 由 Microsoft Store 自动管理 |
| **更新方式** | 应用内手动检查 Stable 更新，经 SHA-256 校验后下载安装程序 | 由 Microsoft Store 自动更新 |
| **冲突服务管理** | 包含（`PredatorLite.ElevatedHelper`，需安装于 `%ProgramFiles%\PredatorLite` 等受保护目录） | 已移除（不包含提权辅助程序） |
| **FanGuard 风扇守护** | 包含（`PredatorLite.FanGuard.exe`） | 包含（`PredatorLite.FanGuard.exe`） |
| **开机启动** | `HKCU\...\Run\PredatorLite` | 打包版 `PredatorLiteStartup` StartupTask |

**安装说明：**

- **操作系统要求：** 需要原生 x64 **Windows 11 24H2（build 26100+）**，不支持 ARM64 或 x86 系统。
- **安装程序与便携 ZIP：** GitHub Inno Setup 安装程序会请求管理员权限，将程序安装到 `%ProgramFiles%\PredatorLite` 等受保护目录，防止非管理员进程替换 `PredatorLite.ElevatedHelper.exe`；安装完成后，**主程序 `PredatorLite.exe` 始终以普通用户权限（`asInvoker`）运行**。如使用便携 ZIP，请完整保留解压目录（不可仅复制 `PredatorLite.exe`）；用户可写目录会被主动禁止调用提权冲突服务管理。
- **SmartScreen 与 SHA-256 校验：** 首次运行新发布的 GitHub 版本时，Windows 可能弹出 SmartScreen 信誉提示。运行前请务必使用配套 `.sha256` 文件核验下载的 `.exe` 或 `.zip`（`Get-FileHash <文件> -Algorithm SHA256`）。
- **渠道隔离：** Microsoft Store 认证最长可能需要三个工作日，因此同一 Stable 版本的 GitHub Release 与 Store 上架无需在同一分钟公开。两个渠道不支持同时运行，设置也不会自动迁移或共享。请参阅[隐私声明](PRIVACY.md)与 [Microsoft Store 提交指南](docs/store-submission.md)。

## 功能特性

| 模块 | 能力说明 |
| --- | --- |
| **Fluent 2 WinUI 3 界面** | 基于 Mica BaseAlt（自动回退 Desktop Acrylic）的分层 Fluent 2 卡片界面，自适应深色、浅色与高对比度主题，配备全新 Fluent 2 应用图标、底部五标签导航（主页 / 散热 / 灯光 / 监控 / 设置）与实时中英文切换。 |
| **运行模式与自动化** | 主页提供安静、均衡、性能、极速四模式磁贴，支持电池供电自动进入节能模式及按供电状态自动切换屏幕刷新率；启动与睡眠唤醒时仅恢复已保存的运行模式。 |
| **散热与风扇控制** | 支持自动、全速与自定义风扇模式，配备带实时温度标记的 CPU/GPU 矢量风扇曲线预览图、行内范围/单调性校验（`20–95 °C`、`20–100%`，锁定 `95 °C / 100%` 安全端点）以及 `FanGuard` 故障恢复守护。 |
| **显卡、显示与电池** | 支持混合显卡 / 独显直连 MUX 切换与重启确认（`Discrete = 1`；`Hybrid` 按 `SUPPORT_GPU_MODE_CAPABILITY` 位掩码自动解析为 `2` Advanced Optimus 或 `0` Optimus，并执行精确线值回读）、屏幕刷新率选择、**LCD 响应加速**（失败时自动回滚刷新率）以及 **80% 充电上限**。 |
| **键盘与机身标志灯光** | 交互式四区静态键盘色板预览与动态单主色预览，覆盖 8 种灯效（静态、呼吸、霓虹、波浪、涟漪、缩放、流星、闪烁），支持亮度（`1–5`）、动画速度（`1–5`）、方向（`1–4`）以及按实时能力探测门控的可选机身标志灯（`device: 4`）。 |
| **实时遥测与性能浮窗** | 分组展示 CPU（温度、负载、频率、风扇转速）、GPU（温度、负载、功耗、频率、风扇转速）与系统（内存、显存、电量、供电状态、刷新率、当前模式）数据，支持陈旧数据提示与可选置顶鼠标穿透性能浮窗（OSD）。全程普通用户权限运行，兼容 Windows 内存完整性（HVCI）。 |
| **窗口、托盘与快捷操作** | 每次唤出自动停靠鼠标所在显示器右下角，关闭时最小化到系统托盘，支持单实例激活、全局快捷键（`Ctrl+Alt+F11` 唤出窗口、`Ctrl+Alt+F12` 循环切换模式）、运行期接管专用 **PredatorSense 键** 以及可选物理 **Mode 键** 监听。 |
| **服务状态与诊断** | 只读 Acer 服务状态清单、GitHub 版显式冲突服务备份/停用/恢复、本地日志目录快捷入口与脱敏诊断包（ZIP）导出。 |

> [!IMPORTANT]
> **明确排除的功能：** PredatorLite **不提供** CPU/GPU 超频、降压、PL1/PL2 功耗墙修改、纯核显 / Endurance 模式、禁用 Windows 显卡设备、PawnIO/IntelMSR/任意 EC 写入、NVAPI 写入、BIOS/vBIOS 刷写或厂商固件/ROM 分发；且不包含广告、分析埋点、账号系统、云同步或自动诊断上传。

## 兼容性

硬件写入按控制项由当前设备的**实时后端能力探测**（`AASSvc`/AcerService、Acer WMI、Acer Care Center `wss://localhost:4343/` 或 Windows 显示 API）授权开放，而非仅凭营销机型名称放行。

- **已完整物理验证的参考 Profile（`acer-predator-phn16-71-v1.20`）：**
  - **设备：** Acer Predator PHN16-71
  - **BIOS：** V1.20
  - **系统：** Windows 11 24H2（build 26100+）x64
- **其他 Acer Predator 机型与 BIOS 版本（`acer-generic-unverified`）：**
  - 其他设备会自动回退至通用 Profile，沿用相同的控制面、PredatorSense 5.x `AASSvc`（`127.0.0.1:46933`）质询 JWT/AES 支持、动态能力探测（如可选 `device: 4` 机身标志灯门控与 `SUPPORT_GPU_MODE_CAPABILITY` 位掩码）、回读验证与 FanGuard 安全保护。
  - 由于不同机型或 BIOS 版本的 Acer 服务接口可能存在细微差异，个别控制项在未经物理验证的硬件上可能表现不同或保持不可用。如遇异常，欢迎提交 Issue 并附上机型、BIOS 版本与脱敏诊断包。

参考 Profile 的验证标准详见[硬件安全边界](docs/hardware-safety.md)与[硬件 Profile 模板](docs/hardware-profile-template.md)。

## 安全模型

- **实时能力探测门控：** 各控制项仅在对应后端能力探测成功后开放写入；不可达或不受支持的接口保持只读/禁用。
- **最小化启动与唤醒恢复：** 主实例启动及 Windows 睡眠唤醒（`PBT_APMRESUMEAUTOMATIC`）时，仅自动恢复上次保存的非节能运行模式（若启用电池自动节能且当前为电池供电，则切换为节能）。若硬件已处于目标模式，不发送任何 Acer 写入，仅同步 Windows 电源叠加层。风扇、灯光、显卡路由、充电上限和显示设置永不自动重放。
- **显式写入与结果回读：** 每次硬件写入均源自明确的用户操作、用户主动启用的供电自动化或上述运行模式恢复。操作严格串行化，支持查询的端点均执行回读校验，多步操作部分失败时绝不伪报为完整成功。
- **受限显卡路由：** 仅走 AcerService 且必须经用户重启确认；仅允许 `Discrete = 1` 与按 `SUPPORT_GPU_MODE_CAPABILITY` 位掩码解析的 `Hybrid = 2`（Advanced Optimus）或 `0`（Optimus），并做精确线值回读，不提供纯核显或禁用显卡设备的路径。
- **FanGuard 看门狗与曲线不变量：** 启用全速或自定义风扇前，必须先启动独立普通用户进程 `PredatorLite.FanGuard.exe` 并建立命名管道租约；若主程序失联 5 秒或异常退出，FanGuard 自动恢复 EC 自动风扇。曲线强制温度严格递增、转速非递减（`20–100%`）、锁定 `95 °C / 100%` 安全端点；传感器温度缺失时按 `95 °C`（`100%` 转速）处理，绝不静默降速。
- **最小权限边界：** 主程序始终以普通用户权限（`asInvoker`）运行。`PredatorLite.ElevatedHelper.exe`（仅 GitHub 版，并校验位于受保护安装目录）不含任何硬件协议代码，仅接受 `disable` / `restore` 两个子命令、固定服务白名单以及固定路径 `%ProgramData%\PredatorLite\service-backup.json`。
- **密钥与隐私隔离：** 本机 AES 注册表键值、派生的 `PacketId = 0` JWT 签名密钥与质询令牌绝不写入日志、提交仓库或导出到诊断包。

更多实现细节见[架构说明](docs/architecture.md)与[硬件安全边界](docs/hardware-safety.md)。

## Acer 服务依赖

PredatorLite 复用设备上已安装的 Acer 官方驱动与服务，不附带、不自动安装也不替换厂商组件或固件：

| 组件 | 端点 / 职责 | 要求 |
| --- | --- | --- |
| `AASSvc` | Acer Agent Service（`127.0.0.1:46933`）；负责运行模式、风扇控制、显卡路由、灯光与 PredatorSense/NitroSense 5.x 控制（支持 `PacketId = 0` HS256 JWT 质询认证与可选注册表 AES） | AcerService 控制必需 |
| `AcerLightingService` | 路由键盘与机身标志灯光命令 | 灯光控制必需 |
| `ASMSvc` | Acer System Monitor（`127.0.0.1:46753`）；普通用户权限的 CPU/GPU 温度、频率、负载、内存与风扇转速遥测 | 推荐（完整遥测来源） |
| `AcerCCAgentSvis` | Acer Care Center（`wss://localhost:4343/`）；当 `BatteryControl` WMI 不可用或被拒时的普通用户 **80% 电池充电上限**回退通道（`BatteryHealthy`，含 `Get` 回读） | WMI 充电上限不可用时必需 |
| `AcerApplicationBaseDriver_Device` | Acer ACPI/WMI 桥接驱动，供官方服务与 WMI 回退使用 | Acer WMI 功能必需 |
| `AcerQAAgentSvis` | Quick Access（`wss://localhost:5141/`）；仅用于物理性能 **Mode 键** 通知（界面控制、`Ctrl+Alt+F12` 与 PredatorSense 键不依赖它） | 可选 |
| `AcerServiceSvc` | 厂商遥测/清单组件，保留在服务清单中用于兼容性检查 | 仅观测（永不停用） |

- **WMI 权限与遥测回退：** 部分 `root\WMI` 方法在 `asInvoker` 下可能因驱动 ACL 返回拒绝。PredatorLite 绝不为遥测或电池轮询请求管理员权限：**80% 充电上限**自动回退至普通用户 `AcerCCAgentSvis`（`wss://localhost:4343/`）；主遥测由 `ASMSvc`（`127.0.0.1:46753`）提供，并以 Windows 处理器计数器及受限 GPU/内存 `LibreHardwareMonitorLib`（禁用 CPU/PawnIO/MSR）作为部分回退。缺少可用后端的控件或传感器会直接显示为不可用，自定义风扇在温度缺失时按 `95 °C`（`100%` 转速）处理。
- **显式冲突服务管理（仅 GitHub 版）：** PredatorLite 不会停用上述必需组件，也不会在启动时静默修改任何服务。在设置页中，用户可通过 `PredatorLite.ElevatedHelper.exe` 显式停用或恢复已知 PredatorSense 冲突组件，并先将原启动方式与任务状态备份至 `%ProgramData%\PredatorLite\service-backup.json`：
  - `disable` 仅作用于 `AcerDIAgentSvis`、`AcerDeviceEnablingServiceV2`、`PredatorService`（旧版）以及 `\PredatorSenseLauncher` 计划任务。
  - **永不停用 `AcerCCAgentSvis`**，确保普通用户充电上限回退通道持续可用；同时 `restore` 仍保留对旧版备份中 `AcerCCAgentSvis` 条目的白名单兼容，保证早期备份可正常恢复。

详见 [Acer 服务依赖说明](docs/service_dependencies.md)。

## 从源码构建

需要原生 x64 **Windows 11 24H2（build 26100+）** 与 [`global.json`](global.json) 固定的 **.NET SDK `10.0.302`**。所有 Windows 项目面向 `net10.0-windows10.0.26100.0`，界面使用稳定版 **Microsoft Windows App SDK `2.3.1`**。

```powershell
dotnet restore PredatorLite.slnx
dotnet build PredatorLite.slnx -c Release --no-restore
dotnet test PredatorLite.slnx -c Release --no-build
$env:Configuration = "Release"
dotnet format PredatorLite.slnx --verify-no-changes --no-restore
```

以普通用户权限从源码启动本地界面：

```powershell
dotnet run --project src\PredatorLite.App\PredatorLite.App.csproj
```

启动性能基准与完整发布前核查见[性能验证记录](docs/performance.md)与[手动测试清单](docs/manual-testing.md)。

<details>
<summary><strong>发布打包、ReadyToRun 布局与代码签名门禁（维护者参考）</strong></summary>

### 平衡型 ReadyToRun 发布

```powershell
.\build\publish.ps1
```

输出至 `publish\win-x64`，包含主程序、`PredatorLite.FanGuard` 与 `PredatorLite.ElevatedHelper`。该目录为免安装、框架依赖的 x64 便携布局（非 MSIX），须整体保留；目标机器需已安装 **.NET 10 Runtime x64** 与 **Windows App Runtime 2.3 x64**。

发布脚本分别发布三个可执行项目并仅合并各自拥有的文件，默认生成经过实测验证的平衡型 ReadyToRun 布局：启动关键程序集启用 R2R，延迟遥测与未使用的 AI/ML/Widgets 托管投影保持 IL。脚本会拒绝非 AMD64 原生 PE、32 位托管程序集、ARM/x86 子目录、TraceEvent 残留以及框架依赖布局中不应本地携带的 Windows ML 原生运行库，并执行 **80 MiB** R2R 体积预算。可通过 `.\build\publish.ps1 -ReadyToRun:$false` 生成 IL 对照布局（**65 MiB** 预算）；正式发布资产固定采用 ReadyToRun 布局。

[`Directory.Build.props`](Directory.Build.props) 维护三段基础版本（`1.3.0`）；发布脚本按 `Beta`、`RC` 或 `Stable` 通道派生 `1.3.0-beta.1`、`1.3.0-rc.1` 或 `1.3.0`（由 `.\build\test-release-version.ps1` 校验）。

### 本地准备发布资产

```powershell
.\build\prepare-release.ps1 -Version 1.3.0 -Channel Stable
.\build\prepare-release.ps1 -Version 1.3.0 -Channel RC -Iteration 1
.\build\prepare-release.ps1 -Version 1.3.0 -Channel Beta -Iteration 1
```

每次执行会在 `publish\release` 输出且仅输出四个资产（以 `1.3.0-rc.1` 为例）：

- `PredatorLite-1.3.0-rc.1-win-x64-portable.zip`
- `PredatorLite-1.3.0-rc.1-win-x64-portable.zip.sha256`
- `PredatorLite-Setup-1.3.0-rc.1-win-x64.exe`
- `PredatorLite-Setup-1.3.0-rc.1-win-x64.exe.sha256`

### 本地未签名安装测试包

```powershell
.\build\build-installer.ps1 -SkipSigning
```

产物输出至被 Git 忽略的 `artifacts\installer\unsigned\PredatorLite-Setup-1.3.0-win-x64-unsigned.exe`，不会读写 `publish`。该路径仅用于本地测试与签名门禁，严禁作为正式发布资产对外分发。公开 CI（[`.github/workflows/build.yml`](.github/workflows/build.yml)）仅验证构建与 RC 安装程序，不上传可下载 artifact。

### GitHub Release 工作流

[`.github/workflows/release.yml`](.github/workflows/release.yml) 仅支持从 Actions 页面手动触发（`workflow_dispatch`），且永不覆盖已存在的完整版本标签（Stable 正式版应从 `main` 发布）：

- **`beta`**：必须填写 `iteration`（`1–9999`）且 `confirm_public=false`；创建仅仓库 push 权限用户可见的内部 Draft Pre-release。如测试人员不应拥有公开仓库 push 权限，请改用独立私有仓库或私有存储分发。
- **`rc`**：必须填写 `iteration`（`1–9999`）并勾选 `confirm_public=true`；创建公开的 GitHub Pre-release。
- **`stable`**：`iteration` 必须留空并勾选 `confirm_public=true`；创建正式公开的 GitHub Release，并构建校验 Microsoft Store `.msixupload` Actions artifact。

### 签名集成测试与可选 Authenticode 构建

发布前请在本地运行 `.\build\test-installer-signing.ps1`（或在 GitHub Actions 手动运行 [`.github/workflows/installer-signing-gates.yml`](.github/workflows/installer-signing-gates.yml)，该工作流不上传 artifact、不修改任何 Release，并在结束后删除临时 `-test-signed` 产物）。

可选证书签名构建要求将带私钥、Code Signing EKU 且由公共信任 CA 签发的 Authenticode 证书导入 `CurrentUser\My`，其根证书须位于 Windows `LocalMachine\AuthRoot`：

```powershell
$env:PREDATORLITE_SIGNING_THUMBPRINT = "<certificate SHA-1 thumbprint>"
.\build\build-installer.ps1
```

证书签名构建不会修改 `publish\win-x64`：脚本在独立 `artifacts` 工作目录内签署 8 个 PredatorLite 自有 EXE/DLL，使用 SignTool 固定目标证书校验 SHA-256 签名与 RFC 3161 时间戳，由 Inno Setup 签署 Setup 与内嵌卸载程序，并在全部校验与 `.sha256` 生成通过后，通过同父目录原子移动提升至 `publish\installer`。提升前失败会保留已有安装包；提升开始后失败会清理候选与不完整目标。自签名、仅受私有根信任、已吊销、已过期、缺私钥或 EKU 错误的证书均会直接中止构建；第三方 DLL 始终保留原始发布者签名。

</details>

## 项目结构

```text
src/PredatorLite.App                 WinUI 3 界面、Fluent 2 主题、托盘、OSD 与应用编排
src/PredatorLite.Core                平台无关模型、接口、设置与风扇曲线安全逻辑
src/PredatorLite.Platform.Windows    AcerService/AASSvc、Care Center、WMI 与 Windows 只读遥测
src/PredatorLite.FanGuard            普通用户风扇故障恢复看门狗
src/PredatorLite.ElevatedHelper      固定白名单冲突服务管理辅助程序
src/PredatorLite.Package             Microsoft Store WAP/MSIX 打包项目
tests/PredatorLite.Tests             协议、曲线、设置、伴生进程与能力边界单元测试
benchmarks/PredatorLite.Benchmarks   包编解码、风扇曲线与遥测微基准测试
build/                               发布、安装程序、签名门禁、Store 打包、UI 自动化与启动测量脚本
docs/                                架构、安全边界、协议来源、服务依赖与手动 QA 文档
```

## 来源边界

PredatorLite 是独立实现的互操作项目，不分发 Acer 源码、反编译代码、驱动、固件、ROM 或厂商素材。可观测协议事实、开源互操作引用、验证方法与贡献要求见[协议来源说明](docs/protocol-provenance.md)。本地忽略的研究目录不属于项目或 Git 历史，绝不可作为贡献代码或素材的来源。

PredatorLite 不是 Acer 官方产品，也不隶属于或代表 Acer 授权。Acer、Predator 与 PredatorSense 为其各自所有者的商标，此处仅用于说明兼容性。

## 贡献与安全

- 提交 Pull Request 前请先阅读[贡献指南](CONTRIBUTING.md)与[手动测试清单](docs/manual-testing.md)。
- 安全漏洞请按[安全策略](SECURITY.md)私下报告，切勿在公开 Issue 中披露漏洞细节、本机 AES 密钥或未经脱敏的诊断信息。
- 本地数据处理与隐私承诺详见[隐私声明](PRIVACY.md)。

## 许可证

PredatorLite 源代码与原创项目素材采用 [MIT License](LICENSE) 许可。素材范围见 [ASSET-LICENSE.md](ASSET-LICENSE.md)，第三方依赖及其许可证列表见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
