# 技术构建说明 · MindExpansion.ASFR（0.4.1）

本文档面向开发者，说明如何从源码构建 `MindExpansion.ASFR.dll`。普通玩家请直接下载发行安装包并参阅 [README.md](README.md)。

## 前置条件

- Windows + PowerShell 5.1 或更高版本。
- .NET SDK **8.0.428**（目标框架 `net472`，C# 9）。
- RimWorld **1.6**（提供 `RimWorldWin64_Data\Managed` 程序集）与 Harmony 1.6（`0Harmony.dll`）。
- 已构建的配套 `MindExpansion.Core.dll`（Core `0.5.0`，SHA-256 锁定为 `31C13EE2E7F003BF6BF4FFC270052B09B1278C158D330685C325B2974BD5B8B7`）。默认从同级目录 `..\mind-expansion-core\MindExpansion_Core\1.6\Assemblies\MindExpansion.Core.dll` 读取，亦可通过环境变量 `CoreAssemblyPath` 指定绝对路径。

## 构建命令

与 `mind-expansion-core` 并排放置时，一键构建 Core 与 ASFR：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\Build-All.ps1
```

单独构建 ASFR（前提是已先构建锁定版本的 Core）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\Build.ps1
```

支持显式参数 `-DotNetPath`、`-RimWorldDir`、`-HarmonyPath`、`-NuGetFeed`（离线还原仅需 `Microsoft.NETFramework.ReferenceAssemblies` 与 `.net472` `1.0.3`）。

## 构建产物与锁定指纹

| 工程 | 输出路径 | 0.4.1 锁定 SHA-256 |
|---|---|---|
| `MindExpansion.Core`（依赖锁） | `../mind-expansion-core/MindExpansion_Core/1.6/Assemblies/MindExpansion.Core.dll` | `31C13EE2E7F003BF6BF4FFC270052B09B1278C158D330685C325B2974BD5B8B7` |
| `MindExpansion.ASFR` | `MindExpansion_ASFR/1.6/Assemblies/MindExpansion.ASFR.dll` | `1A410D53A646FAD7E1FD10698E85360C2C90D9D96C19F344F54A1D0343E66917` |

> `Directory.Build.props` 中的 `PinnedCoreSha256` 强制校验 Core DLL 指纹，请勿擅自修改锁值绕过校验。公开源码树不含内部测试探针。
