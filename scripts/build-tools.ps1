# Rebuilds every tool in tools-source/ into tools/ (single-file, framework-dependent exes).
# Usage: powershell -File scripts/build-tools.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$single = @{
    'emevd_decompile' = 'tools-source\event_tools\emevd_decompile'
    'menu_esd_dump'   = 'tools-source\menu_esd_dump'
    'lagbar_chain'    = 'tools-source\lagbar_chain'
}
foreach ($name in $single.Keys) {
    $tmp = Join-Path $env:TEMP "tool-publish-$name"
    dotnet publish (Join-Path $root $single[$name]) -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -o $tmp --nologo -v:q
    if ($LASTEXITCODE -ne 0) { throw "publish $name failed" }
    Copy-Item (Join-Path $tmp "$name.exe") (Join-Path $root "tools\$name.exe") -Force
    Remove-Item $tmp -Recurse -Force
}
Write-Host "Tools built into $($root)\tools"
