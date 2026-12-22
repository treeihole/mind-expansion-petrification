[CmdletBinding()]
param(
    [string]$DotNetPath = "",
    [string]$NuGetFeed = "",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$RimWorldDir = "",
    [string]$HarmonyPath = "",
    [string]$RjwPath = "",
    [string]$CoreRepoPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Builds all five projects of the paired repositories, which are expected to
# sit side by side as mind-expansion and mind-expansion-petrification:
#   Core, MindExpansion.QA, ASFR, ASFR.Smoke, MindExpansion.ASFR.QA.
# ASFR references the pinned Core DLL, so Core is always built first.
$asfrRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($CoreRepoPath)) {
    $CoreRepoPath = Join-Path (Split-Path -Parent $asfrRoot) "mind-expansion-core"
}
if (-not (Test-Path -LiteralPath (Join-Path $CoreRepoPath "Tools\Build.ps1") -PathType Leaf)) {
    [Console]::Error.WriteLine("Core repository not found at '$CoreRepoPath'. Clone mind-expansion next to mind-expansion-petrification, or pass -CoreRepoPath <path>. See BUILDING.md.")
    exit 1
}
$coreRoot = (Resolve-Path -LiteralPath $CoreRepoPath).Path

function Invoke-RepoBuild {
    param([string]$RepoRoot, [string]$Label)
    Write-Host "== Building $Label ($RepoRoot) =="
    $buildArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $RepoRoot "Tools\Build.ps1"),
              "-Configuration", $Configuration, "-IncludeTests")
    foreach ($pair in @(@("-DotNetPath", $DotNetPath), @("-NuGetFeed", $NuGetFeed),
                        @("-RimWorldDir", $RimWorldDir), @("-HarmonyPath", $HarmonyPath),
                        @("-RjwPath", $RjwPath))) {
        if (-not [string]::IsNullOrWhiteSpace($pair[1])) { $buildArgs += $pair }
    }
    & powershell.exe @buildArgs
    if ($LASTEXITCODE -ne 0) {
        [Console]::Error.WriteLine("$Label build failed with exit code $LASTEXITCODE.")
        exit $LASTEXITCODE
    }
}

Invoke-RepoBuild $coreRoot "Core + MindExpansion.QA"
Invoke-RepoBuild $asfrRoot "ASFR + ASFR.Smoke + MindExpansion.ASFR.QA"

Write-Host "== Five assemblies (SHA-256) =="
$outputs = @(
    (Join-Path $coreRoot "MindExpansion_Core\1.6\Assemblies\MindExpansion.Core.dll"),
    (Join-Path $coreRoot "Tests\MindExpansion.QA\1.6\Assemblies\MindExpansion.QA.dll"),
    (Join-Path $asfrRoot "MindExpansion_ASFR\1.6\Assemblies\MindExpansion.ASFR.dll"),
    (Join-Path $asfrRoot "Tests\ASFR.Smoke\1.6\Assemblies\ASFR.Smoke.dll"),
    (Join-Path $asfrRoot "Tests\MindExpansion.ASFR.QA\1.6\Assemblies\MindExpansion.ASFR.QA.dll")
)
foreach ($dll in $outputs) {
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
        [Console]::Error.WriteLine("Expected build output is missing: $dll")
        exit 1
    }
    $hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    Write-Host "  $hash  $dll"
}

exit 0
