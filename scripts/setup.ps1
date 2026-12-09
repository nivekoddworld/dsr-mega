# Sets up the dsr-mega dev environment: puts every repo listed in repos.json into its folder next to vendor/.
#   powershell -File scripts/setup.ps1                      clone each repo that has a url
#   powershell -File scripts/setup.ps1 -Workspace "<dir>"   link existing local checkouts (folders named like the repo) instead
param([string]$Workspace = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manifest = Get-Content (Join-Path $root 'repos.json') -Raw | ConvertFrom-Json

Write-Host '== Toolchain'
$dotnet = (& dotnet --version) 2>$null
if (-not $dotnet) { Write-Warning '.NET SDK not found. Install the .NET 10 SDK.' }
elseif ([int]($dotnet.Split('.')[0]) -lt 10) { Write-Warning ".NET SDK $dotnet found; the .NET 10 SDK is required." }
else { Write-Host ".NET SDK $dotnet" }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Write-Warning 'git not found.' }

Write-Host '== Repos'
foreach ($r in $manifest.repos) {
    $dest = Join-Path $root $r.dir
    if (Test-Path $dest) { Write-Host "ok      $($r.dir) (already present)"; continue }
    $local = if ($Workspace) { Join-Path $Workspace $r.name } else { '' }
    if ($local -and (Test-Path $local)) {
        New-Item -ItemType Junction -Path $dest -Target $local | Out-Null
        Write-Host "linked  $($r.dir) -> $local"
    }
    elseif ($r.url) {
        git clone $r.url $dest
        Write-Host "cloned  $($r.dir)"
    }
    else { Write-Warning "$($r.dir): no url in repos.json and no local checkout found. Set the url or pass -Workspace." }
}

Write-Host '== Notes'
Write-Host 'vendor/ (SoulsFormats etc.) is part of this repo; the repos find it by walking up from their own folder.'
Write-Host 'Open DS1Dev.slnx, or build a repo on its own from inside its folder.'
