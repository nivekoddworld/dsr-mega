# Updates dsr-mega and every repo in repos.json (fast-forward only; repos with local changes are skipped).
#   powershell -File scripts/pull-all.ps1
$root = Split-Path $PSScriptRoot -Parent
$manifest = Get-Content (Join-Path $root 'repos.json') -Raw | ConvertFrom-Json

function Update-Repo([string]$label, [string]$path) {
    if (-not (Test-Path (Join-Path $path '.git'))) { Write-Warning "${label}: not a git checkout, skipped"; return }
    if (git -C $path status --porcelain) { Write-Warning "${label}: has local changes, skipped"; return }
    Write-Host "== $label"
    git -C $path pull --ff-only
}

# Missing folders (a repo added to repos.json since the last setup) are cloned first
foreach ($r in $manifest.repos) {
    if (-not (Test-Path (Join-Path $root $r.dir))) { & (Join-Path $PSScriptRoot 'setup.ps1'); break }
}

Update-Repo 'dsr-mega' $root
foreach ($r in $manifest.repos) { Update-Repo $r.dir (Join-Path $root $r.dir) }
