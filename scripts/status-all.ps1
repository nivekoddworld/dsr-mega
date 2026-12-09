# Shows branch, uncommitted changes and unpushed/unpulled commits for dsr-mega and every repo in repos.json.
#   powershell -File scripts/status-all.ps1
$root = Split-Path $PSScriptRoot -Parent
$manifest = Get-Content (Join-Path $root 'repos.json') -Raw | ConvertFrom-Json

function Show-Repo([string]$label, [string]$path) {
    if (-not (Test-Path (Join-Path $path '.git'))) { Write-Host ("{0,-14} not a git checkout" -f $label); return }
    $branch = git -C $path branch --show-current
    $dirty = @(git -C $path status --porcelain).Count
    $ahead = 0; $behind = 0
    $counts = git -C $path rev-list --left-right --count '@{upstream}...HEAD' 2>$null
    if ($counts) { $p = $counts -split '\s+'; $behind = $p[0]; $ahead = $p[1] }
    Write-Host ("{0,-14} {1,-18} changed: {2,-3} unpushed: {3,-3} to pull: {4}" -f $label, $branch, $dirty, $ahead, $behind)
}

Show-Repo 'dsr-mega' $root
foreach ($r in $manifest.repos) { Show-Repo $r.dir (Join-Path $root $r.dir) }
