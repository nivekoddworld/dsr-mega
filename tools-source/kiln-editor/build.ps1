<#
  Publishes Kiln Editor as one self-contained-as-a-single-file executable at tools\KilnEditor.exe.
  The .NET 10 Desktop Runtime must be installed (SelfContained is explicitly false so the
  runtime is not bundled).

  Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools-source\kiln-editor\build.ps1
#>
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$repo = Split-Path (Split-Path $root -Parent) -Parent
$project = Join-Path $root 'src\KilnEditor\KilnEditor.csproj'
$publishDir = Join-Path $root 'obj\publish'
$output = Join-Path $repo 'tools\KilnEditor.exe'

if (-not (Test-Path $project)) {
    throw "Project not found: $project"
}

Write-Host "Publishing $project ($Configuration, win-x64, single file)..."
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}

dotnet publish $project `
    -c $Configuration `
    -r win-x64 `
    -p:SelfContained=false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed ($LASTEXITCODE)"
}

$exe = Join-Path $publishDir 'KilnEditor.exe'
if (-not (Test-Path $exe)) {
    # Some SDK combinations name the single file after the assembly; find it defensively.
    $exe = Get-ChildItem $publishDir -Filter '*.exe' | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $exe -or -not (Test-Path $exe)) {
    throw "Published executable not found in $publishDir"
}

New-Item -ItemType Directory -Force (Split-Path $output) | Out-Null
Copy-Item $exe $output -Force

$size = [math]::Round((Get-Item $output).Length / 1MB, 1)
Write-Host ""
Write-Host "Published: $output ($size MB)"
