<#
  Builds the FLVER Editor from a fresh checkout (Windows, Visual Studio 2019+ or Build Tools).
  Run from anywhere:   powershell -NoProfile -ExecutionPolicy Bypass -File tools\flver-editor\build.ps1

  Needs: Visual Studio (or Build Tools) with the ".NET desktop development" workload (.NET Framework 4.8 targeting pack).
  It restores the NuGet packages (packages.config) with nuget.exe, downloading nuget.exe once into .nuget\ if it is missing.
  Output: tools\flver-editor\MySFformat\bin\Release\MySFformat.exe
#>
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$sln  = Join-Path $root 'MySFformat.sln'

# 1. MSBuild (Visual Studio's, found with vswhere)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio / Build Tools not found (vswhere.exe missing). Install Visual Studio with the ".NET desktop development" workload.' }
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild not found. Install Visual Studio / Build Tools with the ".NET desktop development" workload.' }
Write-Host "MSBuild: $msbuild"

# 2. nuget.exe (packages.config projects need it; `msbuild -restore` does not restore them)
$nuget = Join-Path $root '.nuget\nuget.exe'
if (-not (Test-Path $nuget)) {
    New-Item -ItemType Directory -Force (Split-Path $nuget) | Out-Null
    Write-Host 'Downloading nuget.exe ...'
    Invoke-WebRequest 'https://dist.nuget.org/win-x86-commandline/latest/nuget.exe' -OutFile $nuget
}
& $nuget restore $sln -PackagesDirectory (Join-Path $root 'packages') -NonInteractive
if ($LASTEXITCODE -ne 0) { throw "nuget restore failed ($LASTEXITCODE)" }

# 3. Build
& $msbuild (Join-Path $root 'MySFformat\MySFformat.csproj') "-p:Configuration=$Configuration" '-p:Platform=AnyCPU' -v:minimal -nologo
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
Write-Host "`nBuilt: $(Join-Path $root "MySFformat\bin\$Configuration\MySFformat.exe")"
