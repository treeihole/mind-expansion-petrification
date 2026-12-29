[CmdletBinding()]
param(
    [string]$DotNetPath = "",
    [string]$NuGetFeed = "",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$RimWorldDir = "",
    [string]$HarmonyPath = "",
    [string]$RjwPath = "",
    [switch]$IncludeTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Repository-specific settings. Everything below is shared by both repositories.
$script:NeedsRjw = $false
$script:TestProjects = @('Tests\ASFR.Smoke\Source\ASFR.Smoke\ASFR.Smoke.csproj', 'Tests\MindExpansion.ASFR.QA\Source\MindExpansion.ASFR.QA\MindExpansion.ASFR.QA.csproj')
$script:MainOutput = "MindExpansion_ASFR\1.6\Assemblies\MindExpansion.ASFR.dll"
$script:TestOutputs = @('Tests\ASFR.Smoke\1.6\Assemblies\ASFR.Smoke.dll', 'Tests\MindExpansion.ASFR.QA\1.6\Assemblies\MindExpansion.ASFR.QA.dll')

$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot "MindExpansion.sln"

function Stop-WithError {
    param([string]$Message)
    [Console]::Error.WriteLine($Message)
    exit 1
}

if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) {
    Stop-WithError "Solution not found: $solution"
}

$packages = Join-Path $repoRoot ".packages"
$env:NUGET_PACKAGES = $packages
$env:NUGET_HTTP_CACHE_PATH = Join-Path $repoRoot ".dotnet\nuget-http-cache"
$env:DOTNET_CLI_HOME = Join-Path $repoRoot ".dotnet"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
# Isolate NuGet scratch locks from any stale %TEMP%\NuGetScratch state.
$env:TEMP = Join-Path $repoRoot ".dotnet\tmp"
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null

function Test-DotNetSdk {
    param([string]$Exe)
    if ([string]::IsNullOrWhiteSpace($Exe)) { return $false }
    $resolved = $null
    if (Test-Path -LiteralPath $Exe -PathType Leaf) {
        $resolved = (Resolve-Path -LiteralPath $Exe).Path
    }
    elseif (Get-Command $Exe -ErrorAction SilentlyContinue) {
        $resolved = (Get-Command $Exe).Source
    }
    else { return $false }
    try {
        $sdks = @(& $resolved --list-sdks 2>$null)
    }
    catch { return $false }
    foreach ($line in $sdks) {
        if ($line -match '^8\.') { $script:ResolvedDotNet = $resolved; $script:ResolvedSdks = $sdks; return $true }
    }
    return $false
}

function Resolve-DotNet {
    if (-not [string]::IsNullOrWhiteSpace($DotNetPath)) {
        if (Test-DotNetSdk $DotNetPath) { return $script:ResolvedDotNet }
        Stop-WithError "dotnet at '$DotNetPath' has no .NET 8 SDK. Install SDK 8.0.428 (the pinned version for fingerprint reproduction) or pass -DotNetPath <path to dotnet.exe>."
    }
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
        $candidates += (Join-Path $env:DOTNET_ROOT "dotnet.exe")
    }
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    $candidates += "C:\Program Files\dotnet\dotnet.exe"
    $dir = $repoRoot
    for ($i = 0; $i -lt 6 -and $dir; $i++) {
        $candidates += (Join-Path $dir "kit\sdk\dotnet.exe")
        $candidates += (Join-Path $dir "work\kit\sdk\dotnet.exe")
        $dir = Split-Path -Parent $dir
    }
    foreach ($candidate in $candidates) {
        if (Test-DotNetSdk $candidate) { return $script:ResolvedDotNet }
    }
    Stop-WithError "No dotnet with a .NET 8 SDK was found (PATH, DOTNET_ROOT, C:\Program Files\dotnet and nearby kit\sdk were checked). Install SDK 8.0.428 or pass -DotNetPath <path to dotnet.exe>. See BUILDING.md."
}

function Test-RimWorldDir {
    param([string]$Dir)
    if ([string]::IsNullOrWhiteSpace($Dir)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Dir "RimWorldWin64_Data\Managed\Assembly-CSharp.dll") -PathType Leaf)
}

function Resolve-RimWorldDir {
    $explicit = $RimWorldDir
    if ([string]::IsNullOrWhiteSpace($explicit)) { $explicit = $env:RimWorldDir }
    if (-not [string]::IsNullOrWhiteSpace($explicit)) {
        if (Test-RimWorldDir $explicit) { return (Resolve-Path -LiteralPath $explicit).Path }
        Stop-WithError "RimWorldDir '$explicit' does not contain RimWorldWin64_Data\Managed\Assembly-CSharp.dll. Pass -RimWorldDir <RimWorld 1.6 root> or fix the RimWorldDir environment variable."
    }
    $candidates = @()
    # Repository placed inside <RimWorld>\Mods\<repo>, or next to a Game copy.
    $candidates += (Split-Path -Parent (Split-Path -Parent $repoRoot))
    $candidates += (Join-Path (Split-Path -Parent $repoRoot) "Game")
    # Steam libraries: registry install path plus libraryfolders.vdf entries.
    $steamRoots = @()
    try {
        $steamPath = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -Name SteamPath -ErrorAction Stop).SteamPath
        if ($steamPath) { $steamRoots += ($steamPath -replace '/', '\') }
    }
    catch { }
    $steamRoots += "C:\Program Files (x86)\Steam"
    $steamRoots += "C:\Program Files\Steam"
    foreach ($steamRoot in $steamRoots) {
        $candidates += (Join-Path $steamRoot "steamapps\common\RimWorld")
        $vdf = Join-Path $steamRoot "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf -PathType Leaf) {
            foreach ($line in (Get-Content -LiteralPath $vdf -Encoding UTF8)) {
                if ($line -match '"path"\s+"([^"]+)"') {
                    $lib = $Matches[1] -replace '\\\\', '\'
                    $candidates += (Join-Path $lib "steamapps\common\RimWorld")
                }
            }
        }
    }
    foreach ($drive in @("C", "D", "E", "F")) {
        $candidates += "${drive}:\SteamLibrary\steamapps\common\RimWorld"
        $candidates += "${drive}:\Steam\steamapps\common\RimWorld"
    }
    foreach ($candidate in $candidates) {
        if (Test-RimWorldDir $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    }
    Stop-WithError "RimWorld 1.6 was not found automatically (Mods layout, sibling Game and Steam libraries were checked). Pass -RimWorldDir <RimWorld 1.6 root> or set the RimWorldDir environment variable. See BUILDING.md."
}

function Find-ModAssembly {
    param([string]$GameDir, [string]$PackageId, [string]$DllName)
    $modsDir = Join-Path $GameDir "Mods"
    if (-not (Test-Path -LiteralPath $modsDir -PathType Container)) { return $null }
    foreach ($mod in (Get-ChildItem -LiteralPath $modsDir -Directory -ErrorAction SilentlyContinue)) {
        $about = Join-Path $mod.FullName "About\About.xml"
        if (-not (Test-Path -LiteralPath $about -PathType Leaf)) { continue }
        $text = Get-Content -LiteralPath $about -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
        if ($text -and $text -match ("<packageId>\s*" + [regex]::Escape($PackageId) + "\s*</packageId>")) {
            foreach ($rel in @("1.6\Assemblies\$DllName", "Assemblies\$DllName")) {
                $dll = Join-Path $mod.FullName $rel
                if (Test-Path -LiteralPath $dll -PathType Leaf) { return $dll }
            }
        }
    }
    return $null
}

function Resolve-ModDll {
    param(
        [string]$Explicit, [string]$EnvName, [string]$GameDir,
        [string]$PackageId, [string]$DllName, [string[]]$ExtraCandidates,
        [bool]$Required, [string]$DisplayName
    )
    $value = $Explicit
    if ([string]::IsNullOrWhiteSpace($value)) { $value = [Environment]::GetEnvironmentVariable($EnvName) }
    if (-not [string]::IsNullOrWhiteSpace($value)) {
        if (Test-Path -LiteralPath $value -PathType Leaf) { return (Resolve-Path -LiteralPath $value).Path }
        Stop-WithError "$EnvName '$value' does not exist. Pass the matching parameter or fix the $EnvName environment variable."
    }
    $found = Find-ModAssembly $GameDir $PackageId $DllName
    if ($found) { return $found }
    foreach ($candidate in $ExtraCandidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    if ($Required) {
        Stop-WithError "$DisplayName ($DllName, packageId $PackageId) was not found under '$GameDir\Mods', the Steam Workshop folder or next to this repository. Install/enable it for RimWorld 1.6, or pass its path explicitly. See BUILDING.md."
    }
    return $null
}

$dotnet = Resolve-DotNet
Write-Host "dotnet: $dotnet"
foreach ($line in $script:ResolvedSdks) { Write-Host "  SDK $line" }

$gameDir = Resolve-RimWorldDir
Write-Host "RimWorldDir: $gameDir"
$env:RimWorldDir = $gameDir

$workshopHarmony = Join-Path $gameDir "..\..\workshop\content\294100\2009463077\1.6\Assemblies\0Harmony.dll"
$harmony = Resolve-ModDll $HarmonyPath "HarmonyPath" $gameDir "brrainz.harmony" "0Harmony.dll" @(
    $workshopHarmony,
    (Join-Path (Split-Path -Parent $repoRoot) "Harmony\1.6\Assemblies\0Harmony.dll")
) $true "Harmony"
Write-Host "HarmonyPath: $harmony"
$env:HarmonyPath = $harmony

$rjw = Resolve-ModDll $RjwPath "RjwPath" $gameDir "rim.job.world" "RJW.dll" @(
    (Join-Path $gameDir "Mods\rjw\1.6\Assemblies\RJW.dll"),
    (Join-Path $gameDir "Mods\RimJobWorld\1.6\Assemblies\RJW.dll"),
    (Join-Path (Split-Path -Parent $repoRoot) "rjw\1.6\Assemblies\RJW.dll")
) $script:NeedsRjw "RimJobWorld"
if ($rjw) {
    Write-Host "RjwPath: $rjw"
    $env:RjwPath = $rjw
}

$feed = $NuGetFeed
if ([string]::IsNullOrWhiteSpace($feed)) { $feed = $env:NuGetFeed }
$restoreSourceArgs = @()
if (-not [string]::IsNullOrWhiteSpace($feed)) {
    if (-not (Test-Path -LiteralPath $feed -PathType Container)) {
        Stop-WithError "NuGet feed directory does not exist: $feed. Omit -NuGetFeed to restore from nuget.org (see nuget.config), or pass an existing offline feed."
    }
    $feed = (Resolve-Path -LiteralPath $feed).Path
    $restoreSourceArgs = @("--source", $feed)
    Write-Host "NuGet source: offline feed $feed"
}
else {
    Write-Host "NuGet source: nuget.org (nuget.config)"
}

function Invoke-Build {
    param([string]$Project)
    & $dotnet restore $Project @restoreSourceArgs --packages $packages --nologo -m:1 --disable-parallel
    if ($LASTEXITCODE -ne 0) {
        Stop-WithError "dotnet restore failed for $Project with exit code $LASTEXITCODE."
    }
    & $dotnet build $Project --configuration $Configuration --no-restore --nologo -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) {
        Stop-WithError "dotnet build failed for $Project with exit code $LASTEXITCODE."
    }
}

Invoke-Build $solution
$built = @($script:MainOutput)
if ($IncludeTests) {
    $missingTests = @($script:TestProjects | Where-Object { -not (Test-Path -LiteralPath (Join-Path $repoRoot $_) -PathType Leaf) })
    if ($missingTests.Count -gt 0) {
        Stop-WithError "Public source tree excludes internal QA test probes ($($missingTests -join ', ')). Omit -IncludeTests to build the production assembly."
    }
    foreach ($testProject in $script:TestProjects) {
        Invoke-Build (Join-Path $repoRoot $testProject)
    }
    $built += $script:TestOutputs
}

Write-Host "Built assemblies (SHA-256):"
foreach ($rel in $built) {
    $dll = Join-Path $repoRoot $rel
    if (Test-Path -LiteralPath $dll -PathType Leaf) {
        $hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
        Write-Host "  $hash  $rel"
    }
    else {
        Stop-WithError "Expected build output is missing: $dll"
    }
}

exit 0
