# 构建说明 · ASFR

本库构建 MindExpansion.ASFR 与测试模组 ASFR.Smoke、MindExpansion.ASFR.QA；`Tools\Build-All.ps1` 是双库五工程的一键构建入口（先 Core 后 ASFR，双库并排克隆时）。

## 前置条件

- Windows + PowerShell 5.1 或更高。
- .NET SDK **8.0.428**（目标框架 `net472`、C# 9）。其他 8.0.x SDK 通常也能编译，但 DLL 指纹可能漂移；要复现下表 B3-1 指纹请用 8.0.428。注意 `C:\Program Files\dotnet\dotnet.exe` 可能只有运行时、没有 SDK，脚本会实际检查 `--list-sdks`。
- RimWorld **1.6.4871** 本体（提供 `Assembly-CSharp.dll` 与 UnityEngine 程序集，仓库不收录游戏文件）。
- Harmony 1.6 的 `0Harmony.dll`（packageId `brrainz.harmony`）与 RimJobWorld 1.6 的 `RJW.dll`（packageId `rim.job.world`），通常随游戏 `Mods` 目录或 Steam 创意工坊安装。
- 双库并排克隆，目录名分别为 `mind-expansion-core`、`mind-expansion-petrification`（ASFR 默认从同级 Core 目录取锁定的 Core DLL）。

## 一键构建（推荐）

在 ASFR 库根目录运行，依次构建 Core、MindExpansion.QA、ASFR、ASFR.Smoke、MindExpansion.ASFR.QA 五个工程，并打印五份 DLL 的 SHA-256：

```powershell
.\Tools\Build-All.ps1
```

只构建单个库：

```powershell
# Core 库：Core（加 -IncludeTests 时含 MindExpansion.QA）
.\Tools\Build.ps1 -IncludeTests
# ASFR 库：ASFR（加 -IncludeTests 时含 ASFR.Smoke 与 MindExpansion.ASFR.QA）
.\Tools\Build.ps1 -IncludeTests
```

若 PowerShell 执行策略拦截脚本，可单次绕过：`powershell -ExecutionPolicy Bypass -File .\Tools\Build-All.ps1`。

## 依赖定位：参数、环境变量与自动探测

优先级：命令行参数 > 环境变量 > 自动探测。显式给出的路径若不存在，脚本直接报错，不会悄悄换一条。

| 依赖 | 参数 | 环境变量 | 自动探测 |
| --- | --- | --- | --- |
| dotnet | `-DotNetPath` | `DOTNET_ROOT` | PATH、`C:\Program Files\dotnet`、仓库附近的 `kit\sdk\dotnet.exe` / `work\kit\sdk\dotnet.exe`（逐级向上找）；只接受带 .NET 8 SDK 的 dotnet |
| RimWorld 根目录 | `-RimWorldDir` | `RimWorldDir` | 仓库位于 `<RimWorld>\Mods\<repo>`、同级 `Game` 副本、Steam 注册表路径与 `libraryfolders.vdf` 中的各库、`C:`–`F:` 常见 `SteamLibrary` 路径；以 `RimWorldWin64_Data\Managed\Assembly-CSharp.dll` 存在为准 |
| Harmony | `-HarmonyPath` | `HarmonyPath` | `<RimWorld>\Mods` 下 packageId 为 `brrainz.harmony` 的模组 `1.6\Assemblies\0Harmony.dll`、Steam 创意工坊 `workshop\content\294100\2009463077`、同级 `Harmony` 目录 |
| RimJobWorld | `-RjwPath` | `RjwPath` | `<RimWorld>\Mods` 下 packageId 为 `rim.job.world` 的模组 `1.6\Assemblies\RJW.dll`、`Mods\rjw` / `Mods\RimJobWorld`、同级 `rjw` 目录 |

Core 编译需要 RJW 引用（桥接层直接使用 `rjw.*` 类型）；ASFR 本身不引用 RJW，但 Build-All 会把同一组路径传给 Core。探测全部失败时脚本会打印缺少哪一项及如何传参，例如：

```powershell
.\Tools\Build-All.ps1 -RimWorldDir 'D:\SteamLibrary\steamapps\common\RimWorld' -DotNetPath 'C:\path\to\sdk\dotnet.exe'
```

自定义 Core DLL 位置（不并排克隆时）可设环境变量 `CoreAssemblyPath` 指向已验证的 `MindExpansion.Core.dll` 绝对路径；锁值检查仍然生效。

## NuGet：在线与离线

- 默认按仓库根目录 `nuget.config` 从 nuget.org 还原（仅 `Microsoft.NETFramework.ReferenceAssemblies` 与 `.net472` 两个 1.0.3 包）。
- 离线时准备含上述两个 1.0.3 `.nupkg` 的本地目录，传 `-NuGetFeed <目录>`（或设环境变量 `NuGetFeed`）；脚本以 `dotnet restore --source <目录>` 还原，覆盖 `nuget.config`，其余参数不变：

```powershell
.\Tools\Build-All.ps1 -NuGetFeed 'C:\path\to\feed'
```

还原包与 CLI 状态都放在各仓库内的 `.packages`、`.dotnet`（已被 `.gitignore` 忽略），脚本还会把子进程的 `TEMP`/`TMP` 与 NuGet HTTP 缓存指向 `.dotnet` 内，以隔离 NuGet 锁文件与缓存，不污染全局环境。

## 输出与指纹（M3.3 B3-1 归档候选）

Release 构建为确定性构建（`Deterministic=true`、无 PDB、单进程编译、禁用共享编译），脚本不改变任何编译参数。M3.3 B3-1 五工程指纹（SDK 8.0.428、RimWorld 1.6.4871、Harmony/RJW 1.6 参考程序集）：

| 工程 | 输出 | SHA-256 |
| --- | --- | --- |
| MindExpansion.Core | `MindExpansion_Core/1.6/Assemblies/MindExpansion.Core.dll` | `5381D5111C9C2B09EE4B2DB71DECF465CD74E36AFAE9B058F10955FD7D5DEA47` |
| MindExpansion.QA | `Tests/MindExpansion.QA/1.6/Assemblies/MindExpansion.QA.dll` | `398C1F776C08C1DBA89191A4E66D46CB9D42ED2A0EF6F10CF66B338B673A3DC0` |
| MindExpansion.ASFR | `MindExpansion_ASFR/1.6/Assemblies/MindExpansion.ASFR.dll` | `CF1053CCB9CA40EEB2EFA9FF5013C4A2A3F9953DEFC09F147AD2BE7C508E4F29` |
| ASFR.Smoke | `Tests/ASFR.Smoke/1.6/Assemblies/ASFR.Smoke.dll` | `F998ED458963A188512F10A497D46C6100BF56A23827CF2CDA5C8B839407E5A3` |
| MindExpansion.ASFR.QA | `Tests/MindExpansion.ASFR.QA/1.6/Assemblies/MindExpansion.ASFR.QA.dll` | `9ACA7B31537FA258F795DB0FA172E77327D5765F8FD408A3334E26CE9A0BE785` |

历史配对（保留备查，不再作为起点）：v0.3.0 标签五工程指纹为 Core `4D4990D44A5CCF1A657BA363C9EB665CFBAC1AD0DF7983A3E803645B14EC219F`、MindExpansion.QA `352208B83933795F7D113B198528363C42548041BCEDC2A78649B80E7BBB4C52`、ASFR `DA9A3E40A78944BEB6C8F394DA767E6A191FA8A1D8834E93A4F7D099E6962E78`、ASFR.Smoke `84B018A4AD4A3006A910631A1A918246D7CF54D48B56BDB7492793F6EE089EFE`、MindExpansion.ASFR.QA `9ACA7B31537FA258F795DB0FA172E77327D5765F8FD408A3334E26CE9A0BE785`。B1-1 中间候选 Core `7FB06716`、B2 中间候选 ASFR `79B39327` 已被上表 B3-1 配对取代。

文档、`About.xml` 与构建脚本改动不应改变 DLL 指纹；若指纹变化，先定位是源码、SDK 补丁版还是参考程序集版本变了，不要直接改锁值掩盖。

## Core 锁值更新流程

1. 在 Core 库完成改动，Release 构建并记录新 Core DLL 的 SHA-256。
2. Core 独立复验（编译 + 隔离进程实测）通过后，才允许更新 ASFR 锁值。
3. 更新 ASFR `Directory.Build.props` 的 `PinnedCoreSha256`，并在注释中保留上一版锁值与对应 Core 提交；同步两库 README/BUILDING 中的配对指纹。
4. 用 Build-All 重建五工程，核对新指纹表，跑隔离回归。
5. 两库以相同版本号打 tag；玩家组合包中的 Core/ASFR 必须同版本。

## 测试模组说明

- `Tests/MindExpansion.QA`、`Tests/ASFR.Smoke`、`Tests/MindExpansion.ASFR.QA` 是游戏内测试模组，只在隔离的游戏副本与专用存档中启用，普通游玩与玩家组合包都不包含它们。
- 编译通过只是第一档证据；结论分级（编译 / 隔离实测 / 普通游玩）见 AGENTS.md。
- Core 库的 `Tests/TextWarmup` 是早期文本预热探针，不在五工程内，需要时单独构建。
- `Tests/B3LogicCheck` 是宿主逻辑检查（net8.0 控制台，不进游戏），不在五工程内。先用 Build-All 构建五工程，再在 ASFR 库根目录运行（22 项，覆盖 B3-1 权重 1.00/1.25/0.80、态度映射、过期与第三人隔离等）：

```powershell
dotnet run --project Tests\B3LogicCheck\B3LogicCheck.csproj -c Release -p:RimWorldDir='<RimWorld 1.6 根目录>'
```

它引用同级 Core 与本库 ASFR 的已构建 DLL 及游戏 `Managed` 程序集；游戏路径只经参数传入，仓库内不写本机路径。若本机 `%TEMP%\NuGetScratch` 有残留锁导致还原失败，先把 `TEMP`/`TMP` 指向本库 `.dotnet\tmp`（与 Build.ps1 的隔离方式一致）再运行。

## 故障排查

- **No dotnet with a .NET 8 SDK was found**：PATH 上的 dotnet 只有运行时。安装 SDK 8.0.428，或 `-DotNetPath` 指向已有 SDK 的 `dotnet.exe`。
- **RimWorld 1.6 was not found automatically**：游戏不在常见 Steam 库中。传 `-RimWorldDir <游戏根目录>`（含 `RimWorldWin64_Data` 的那层）。
- **Harmony / RimJobWorld was not found**：确认模组已安装在游戏 `Mods` 或创意工坊且含 `1.6\Assemblies`，或传 `-HarmonyPath` / `-RjwPath` 直达 DLL。
- **Core SHA256 mismatch**：同级 Core 不是锁定的配对版本。先按锁值流程核对 Core 提交与构建工具链，不要改 `PinnedCoreSha256` 绕过。
- **warning NU1900（包漏洞数据）**：本机全局 NuGet 缓存（`%LocalAppData%\NuGet\v3-cache`）权限损坏时在线还原会出现，不影响编译产物；修复/删除该缓存目录，或改用 `-NuGetFeed` 离线还原。
- **还原失败（离线）**：确认 `-NuGetFeed` 目录含两个 1.0.3 包；在线还原失败时检查网络与 `nuget.config` 是否被本机全局配置覆盖。
- **怀疑旧产物干扰**：删除本库的 `.packages`、`.dotnet` 与各工程 `obj` 后重建即可；不要对源树执行 `git clean` / `git reset --hard`。

