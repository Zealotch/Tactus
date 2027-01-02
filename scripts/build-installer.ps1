[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$DaemonAotDir = "",
    [string]$VersionOverride = ""
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot "Directory.Build.props"
[xml]$propsXml = Get-Content $propsPath

$rawVersion = if (-not [string]::IsNullOrWhiteSpace($VersionOverride)) {
    $VersionOverride.Trim()
} else {
    $propsXml.Project.PropertyGroup.Version.Trim()
}
$appVersion = $rawVersion.TrimStart('v', 'V')

$numericVersion = if ([string]::IsNullOrWhiteSpace($VersionOverride) -and $propsXml.Project.PropertyGroup.FileVersion) {
    $propsXml.Project.PropertyGroup.FileVersion.Trim()
} else {
    $base = ($appVersion -split '-')[0]
    $parts = @($base.Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    ($parts[0..3] -join '.')
}

$stageDir = Join-Path $repoRoot "artifacts\installer-stage"
$outputDir = Join-Path $repoRoot "artifacts\installer"

if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

dotnet publish (Join-Path $repoRoot "src\Tactus.UI\Tactus.UI.csproj") -c $Configuration -r win-x64 --no-self-contained `
    "-p:Version=$appVersion" "-p:AssemblyVersion=$numericVersion" "-p:FileVersion=$numericVersion" -o $stageDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not [string]::IsNullOrWhiteSpace($DaemonAotDir) -and (Test-Path (Join-Path $DaemonAotDir "Tactus.Daemon.exe"))) {
    Get-ChildItem $stageDir -Filter "Tactus.Daemon.*" -ErrorAction SilentlyContinue | Remove-Item -Force
    Copy-Item (Join-Path $DaemonAotDir "Tactus.Daemon.exe") $stageDir -Force
    $aotSqlite = Get-ChildItem $DaemonAotDir -Recurse -Filter "e_sqlite3.dll" -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $aotSqlite) {
        Copy-Item $aotSqlite.FullName (Join-Path $stageDir "e_sqlite3.dll") -Force
    }
} else {
    dotnet publish (Join-Path $repoRoot "src\Tactus.Daemon\Tactus.Daemon.csproj") -c $Configuration -r win-x64 --no-self-contained `
        "-p:Version=$appVersion" "-p:AssemblyVersion=$numericVersion" "-p:FileVersion=$numericVersion" -o $stageDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not (Test-Path (Join-Path $stageDir "e_sqlite3.dll"))) {
    $nestedSqlite = Get-ChildItem $stageDir -Recurse -Filter "e_sqlite3.dll" -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $nestedSqlite) {
        Copy-Item $nestedSqlite.FullName (Join-Path $stageDir "e_sqlite3.dll") -Force
    }
}

Get-ChildItem $stageDir -Recurse -Include "*.pdb","*.dbg" -File | Remove-Item -Force
$portableFlag = Join-Path $stageDir "portable.flag"
if (Test-Path $portableFlag) { Remove-Item $portableFlag -Force }

$isccCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

$isccPath = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $isccPath) {
    throw "ISCC.exe (Inno Setup 6) not found in PATH or standard installation folders."
}

$issPath = Join-Path $repoRoot "installer\Tactus.iss"
Write-Host "Using ISCC: $isccPath"
Write-Host "Building installer v$appVersion (numeric $numericVersion)..."

& $isccPath `
    "/DMyAppVersion=$appVersion" `
    "/DMyNumericVersion=$numericVersion" `
    "/DSourceDir=$stageDir" `
    "/DOutputDir=$outputDir" `
    $issPath
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$setupExe = Get-Item (Join-Path $outputDir "Tactus-v$appVersion-win-x64-setup.exe")
$sizeMb = [math]::Round($setupExe.Length / 1MB, 2)
Write-Host "Installer built: $($setupExe.FullName) ($sizeMb MB / $($setupExe.Length) bytes)"
