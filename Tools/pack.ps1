<#
.SYNOPSIS
  Builds SignalFlares Release binaries and writes GitHub + Thunderstore archives into dist\.
#>
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repo = Split-Path -Parent $PSScriptRoot
$dist = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repo 'dist' }

$pluginSource = Get-Content (Join-Path $repo 'SignalFlaresPlugin.cs') -Raw
if ($pluginSource -notmatch 'public const string ModVersion = "(\d+\.\d+\.\d+)";') {
    throw 'Could not find SignalFlaresPlugin.ModVersion in SignalFlaresPlugin.cs'
}
$version = $Matches[1]

$manifestPath = Join-Path $repo 'manifest.json'
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
if ($manifest.version_number -ne $version) {
    throw "manifest.json version_number ($($manifest.version_number)) does not match SignalFlaresPlugin.ModVersion ($version)"
}

$iconPath = Join-Path $repo 'icon.png'
if (-not (Test-Path -LiteralPath $iconPath)) {
    throw "icon.png is missing at $iconPath"
}
$pngBytes = [System.IO.File]::ReadAllBytes($iconPath)
if ($pngBytes.Length -lt 24 -or $pngBytes[0] -ne 0x89 -or $pngBytes[1] -ne 0x50 -or $pngBytes[2] -ne 0x4E -or $pngBytes[3] -ne 0x47) {
    throw 'icon.png is not a valid PNG image'
}
$w = ([int]$pngBytes[16] -shl 24) -bor ([int]$pngBytes[17] -shl 16) -bor ([int]$pngBytes[18] -shl 8) -bor [int]$pngBytes[19]
$h = ([int]$pngBytes[20] -shl 24) -bor ([int]$pngBytes[21] -shl 16) -bor ([int]$pngBytes[22] -shl 8) -bor [int]$pngBytes[23]
if ($w -ne 256 -or $h -ne 256) {
    throw "icon.png must be 256x256 for Thunderstore (actual: ${w}x${h})"
}

& dotnet build (Join-Path $repo 'SailwindSignalFlares.csproj') -c Release -p:DeployToGame=false --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$dllPath = Join-Path $repo 'bin\Release\SailwindSignalFlares.dll'
if (-not (Test-Path -LiteralPath $dllPath)) {
    throw "Built assembly not found: $dllPath"
}

New-Item -ItemType Directory -Force $dist | Out-Null

# 1. Thunderstore package
$tsStage = Join-Path $dist 'stage\thunderstore'
if (Test-Path -LiteralPath $tsStage) { Remove-Item -LiteralPath $tsStage -Recurse -Force }
$tsPlugins = Join-Path $tsStage 'plugins\SailwindSignalFlares'
New-Item -ItemType Directory -Force $tsPlugins | Out-Null
Copy-Item -LiteralPath $dllPath -Destination $tsPlugins
Copy-Item -LiteralPath $iconPath -Destination $tsStage
Copy-Item -LiteralPath $manifestPath -Destination $tsStage
Copy-Item -LiteralPath (Join-Path $repo 'README.md') -Destination $tsStage
Copy-Item -LiteralPath (Join-Path $repo 'CHANGELOG.md') -Destination $tsStage

$tsZip = Join-Path $dist "SignalFlares-$version-thunderstore.zip"
if (Test-Path -LiteralPath $tsZip) { Remove-Item -LiteralPath $tsZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($tsStage, $tsZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 2. Manual BepInEx install bundle
$ghStage = Join-Path $dist 'stage\manual'
if (Test-Path -LiteralPath $ghStage) { Remove-Item -LiteralPath $ghStage -Recurse -Force }
$ghPlugins = Join-Path $ghStage 'BepInEx\plugins\SailwindSignalFlares'
New-Item -ItemType Directory -Force $ghPlugins | Out-Null
Copy-Item -LiteralPath $dllPath -Destination $ghPlugins
Copy-Item -LiteralPath (Join-Path $repo 'README.md') -Destination $ghStage
Copy-Item -LiteralPath (Join-Path $repo 'CHANGELOG.md') -Destination $ghStage
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $ghStage

$ghZip = Join-Path $dist "SignalFlares-$version.zip"
if (Test-Path -LiteralPath $ghZip) { Remove-Item -LiteralPath $ghZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($ghStage, $ghZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "Packaged archives:"
Write-Host "  Thunderstore: $tsZip"
Write-Host "  Manual/GitHub: $ghZip"
