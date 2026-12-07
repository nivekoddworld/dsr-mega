param(
    [string]$Exe = "",
    [switch]$Keep
)

$ErrorActionPreference = "Stop"

# Repeatable headless round-trip. Uses only temp directories and a dummy save; it never reads
# or writes the real DSR save. Run after: dotnet build mod-loader/DarkSoulsModLoader.csproj
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $Exe = Join-Path $repo "mod-loader\bin\Debug\net10.0\DarkSoulsModLoader.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) {
    throw "DarkSoulsModLoader.exe not found at '$Exe'. Build it first: dotnet build mod-loader/DarkSoulsModLoader.csproj"
}
$Exe = (Resolve-Path -LiteralPath $Exe).Path

$oldDataDir = $env:DARKSOULSMODLOADER_DATA_DIR
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ("dsml-save-roundtrip-" + [Guid]::NewGuid().ToString("N"))
$data = Join-Path $sandbox "data"
$profiles = Join-Path $sandbox "profiles"
$backups = Join-Path $sandbox "backups"
$liveDir = Join-Path $sandbox "live"
$live = Join-Path $liveDir "DRAKS0005.sl2"
$common = @(
    "--save-profile-root", $profiles,
    "--save-backup-root", $backups,
    "--save-live", $liveDir,
    "--json"
)

function Invoke-Save {
    param([string[]]$SaveArgs, [int]$Expect)
    $stdout = & $Exe @SaveArgs @common 2>$null
    $code = $LASTEXITCODE
    $text = ($stdout -join "`n").Trim()
    if ($code -ne $Expect) {
        throw "exit $code (expected $Expect) for: $($SaveArgs -join ' ')`n$text"
    }
    if ([string]::IsNullOrWhiteSpace($text)) {
        throw "no JSON on stdout for: $($SaveArgs -join ' ')"
    }
    try {
        return ($text | ConvertFrom-Json)
    }
    catch {
        throw "invalid JSON for: $($SaveArgs -join ' ')`n$text"
    }
}

function Assert-True {
    param($Condition, [string]$Message)
    if (-not $Condition) { throw "ASSERT FAILED: $Message" }
}

function Assert-Equal {
    param($Expected, $Actual, [string]$Message)
    if ($Expected -ne $Actual) {
        throw "ASSERT FAILED: $Message`n  expected: $Expected`n  actual:   $Actual"
    }
}

function Get-Sha {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

$success = $false
$step = ""
try {
    New-Item -ItemType Directory -Path $data, $profiles, $backups, $liveDir -Force | Out-Null
    $env:DARKSOULSMODLOADER_DATA_DIR = $data

    $bytes = New-Object byte[] 16384
    [Random]::new(42).NextBytes($bytes)
    [IO.File]::WriteAllBytes($live, $bytes)

    $step = "status"
    $r = Invoke-Save @("--save-status") 0
    Assert-True $r.success "status success"
    Assert-True $r.liveSaveExists "status sees the live save"
    Assert-Equal $live $r.liveSavePath "status live save path"
    Assert-True ($null -ne $r.liveSaveLastWriteUtc) "status last write"
    Assert-Equal "standalone" $r.servedBy "no owner means standalone"
    Write-Host "PASS status (live path, last write, standalone)"

    $step = "empty list"
    $r = Invoke-Save @("--save-list", "--save-profile", "default", "--save-folder=") 0
    Assert-Equal 0 $r.stateCount "empty profile has no states"
    Write-Host "PASS list (empty profile)"

    $step = "import alpha"
    $r = Invoke-Save @("--save-import", "--save-profile", "default", "--save-folder=", "--save-name", "alpha") 0
    Assert-True $r.success "import success"
    Assert-Equal "alpha" $r.state.name "import state name"
    $alpha = Join-Path $profiles "default\alpha.sl2"
    Assert-True (Test-Path -LiteralPath $alpha) "alpha file exists"
    Assert-Equal (Get-Sha $live) (Get-Sha $alpha) "import copies bytes"
    Write-Host "PASS import (root state, bytes preserved)"

    $step = "import nested"
    $r = Invoke-Save @("--save-import", "--save-profile", "main", "--save-folder", "slot1/boss", "--save-name", "beta") 0
    Assert-Equal "main" $r.selectedProfile "profile selection follows command"
    Assert-Equal "slot1/boss" $r.selectedFolder "folder selection follows command"
    $beta = Join-Path $profiles "main\slot1\boss\beta.sl2"
    Assert-True (Test-Path -LiteralPath $beta) "nested beta file exists"
    Write-Host "PASS import (named profile + nested folder)"

    $step = "list nested"
    $r = Invoke-Save @("--save-list", "--save-profile", "main", "--save-folder", "slot1/boss") 0
    Assert-Equal 1 $r.stateCount "nested list count"
    Assert-Equal "beta" $r.states[0].name "nested list state"
    Assert-Equal "slot1/boss" $r.states[0].folder "nested list folder"
    Write-Host "PASS list (nested folder)"

    $step = "load backups live"
    $modifiedBytes = New-Object byte[] 16384
    [Random]::new(99).NextBytes($modifiedBytes)
    [IO.File]::WriteAllBytes($live, $modifiedBytes)
    $modifiedHash = Get-Sha $live
    Assert-True ($modifiedHash -ne (Get-Sha $alpha)) "live save actually changed"

    $r = Invoke-Save @("--save-load", "--save-profile", "default", "--save-folder=", "--save-name", "alpha") 0
    Assert-True $r.backupCreated "load writes a backup first"
    Assert-Equal (Get-Sha $alpha) (Get-Sha $live) "load restores alpha bytes"
    Write-Host "PASS load (savestate over live, backup created)"

    $step = "backup list"
    $r = Invoke-Save @("--save-backup-list") 0
    Assert-True ($r.backupCount -ge 1) "at least one backup"
    $backupId = $r.backups[0].id
    $backupFile = $r.backups[0].file
    Assert-Equal $modifiedHash (Get-Sha $backupFile) "backup holds pre-load bytes"
    Write-Host "PASS backup list (backup holds the pre-load live save)"

    $step = "load backup"
    $r = Invoke-Save @("--save-load", "--save-backup", $backupId) 0
    Assert-True $r.backupCreated "backup load writes a new backup"
    Assert-Equal $modifiedHash (Get-Sha $live) "backup load restores pre-load bytes"
    Write-Host "PASS load backup (reversible load)"

    $step = "rename"
    $r = Invoke-Save @("--save-rename", "--save-profile", "default", "--save-folder=", "--save-name", "alpha", "--save-new-name", "alpha2") 0
    Assert-Equal "alpha2" $r.state.name "rename result"
    Assert-True (Test-Path -LiteralPath (Join-Path $profiles "default\alpha2.sl2")) "renamed file exists"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $profiles "default\alpha.sl2"))) "old file gone"
    Write-Host "PASS rename"

    $step = "delete"
    $r = Invoke-Save @("--save-delete", "--save-profile", "default", "--save-folder=", "--save-name", "alpha2") 0
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $profiles "default\alpha2.sl2"))) "deleted file gone"
    Write-Host "PASS delete"

    $step = "error paths"
    $r = Invoke-Save @("--save-load", "--save-profile", "default", "--save-folder=", "--save-name", "does-not-exist") 1
    Assert-True (-not $r.success) "missing savestate is failure"
    $r = Invoke-Save @("--save-load", "--save-profile", "default") 2
    Assert-True (-not $r.success) "missing --save-name is usage error"

    $missingLive = Join-Path $sandbox "no-such-live"
    $stdout = & $Exe --save-import --save-profile-root $profiles --save-backup-root $backups --save-live $missingLive --json 2>$null
    $code = $LASTEXITCODE
    $text = ($stdout -join "`n").Trim()
    Assert-Equal 1 $code "missing live save exit code"
    $r = $text | ConvertFrom-Json
    Assert-True (-not $r.success) "missing live save is failure"
    Write-Host "PASS error paths (exit 1 runtime, exit 2 usage)"

    $step = "retention"
    $r = Invoke-Save @("--save-import", "--save-profile", "default", "--save-folder=", "--save-name", "gamma") 0
    for ($i = 1; $i -le 3; $i++) {
        $r = Invoke-Save @("--save-load", "--save-profile", "default", "--save-folder=", "--save-name", "gamma", "--save-backup-keep", "2") 0
        Assert-True $r.backupCreated "retention load $i wrote a backup"
    }
    $r = Invoke-Save @("--save-backup-list") 0
    Assert-Equal 2 $r.backupCount "retention keeps exactly 2"
    Write-Host "PASS retention (bounded backup area)"

    $step = "profile switching"
    $r = Invoke-Save @("--save-profile", "p2", "--save-import", "--save-folder=", "--save-name", "p2state") 0
    Assert-Equal "p2" $r.selectedProfile "p2 import selection"
    $r = Invoke-Save @("--save-list", "--save-profile", "p2", "--save-folder=") 0
    Assert-Equal 1 $r.stateCount "p2 list count"
    Assert-Equal "p2state" $r.states[0].name "p2 list state"
    $r = Invoke-Save @("--save-status") 0
    Assert-Equal "p2" $r.selectedProfile "selection persists across commands"
    Write-Host "PASS profile switching (selection persists)"

    $step = "help"
    $help = (& $Exe --help) -join "`n"
    Assert-True ($help -match "SAVE MANAGER") "--help documents the save manager"
    Assert-True ($help -match "--save-import") "--help lists --save-import"
    Write-Host "PASS --help"

    $success = $true
    Write-Host ""
    Write-Host "ALL SAVE ROUND-TRIP CHECKS PASSED"
    Write-Host "Sandbox: $sandbox"
}
catch {
    Write-Host ""
    Write-Host "FAILED at step: $step" -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Red
    Write-Host "Sandbox kept for inspection: $sandbox" -ForegroundColor Yellow
    exit 1
}
finally {
    $env:DARKSOULSMODLOADER_DATA_DIR = $oldDataDir
    if ($success -and -not $Keep) {
        Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
    }
}
