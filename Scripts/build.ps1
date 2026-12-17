#Requires -Version 7.0
param(
    [switch]$SelfContained,
    [switch]$Offline,
    [string]$OpenRage,
    [string]$Python = 'python'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'work'
$env:CARGO_TARGET_DIR = Join-Path $work 'cargo'
$env:PYTHONDONTWRITEBYTECODE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Push-Location -LiteralPath $root
try {
    $sourceArgs = @()
    if ($OpenRage) { $sourceArgs += @('--source', $OpenRage) }
    if ($Offline -and !$OpenRage) { $sourceArgs += @('--source', "$work\openrage") }
    & $Python -X utf8 -B Scripts/prepare.py @sourceArgs
    if ($LASTEXITCODE) { throw 'Cannot prepare OpenRage' }

    $flags = @('--locked','--release')
    if ($Offline) { $flags += '--offline' }
    $dokanArgs = @()
    if ($Offline) { $dokanArgs += '--offline' }
    & $Python -X utf8 -B Scripts/dokan_headers.py @dokanArgs
    if ($LASTEXITCODE) { throw 'Cannot prepare Dokan headers' }
    cargo test @flags --manifest-path Integration/Cargo.toml
    if ($LASTEXITCODE) { throw 'File view tests failed' }
    cargo build @flags --manifest-path Integration/Cargo.toml
    if ($LASTEXITCODE) { throw 'Runner integration build failed' }
    $integration = "$env:CARGO_TARGET_DIR\release\VinylHost.exe"
    cargo test @flags
    if ($LASTEXITCODE) { throw 'Native tests failed' }
    cargo build @flags --bin VinylBridge
    if ($LASTEXITCODE) { throw 'Native build failed' }
    $native = "$env:CARGO_TARGET_DIR\release\VinylBridge.exe"
    $cars = & $native list | ConvertFrom-Json
    if ($LASTEXITCODE -or $cars.Count -ne 147) { throw 'Unexpected catalogue' }
    $csproj = 'Editor/VinylStudio.csproj'
    $dotnetArgs = @('-c','Release','-p:UseSharedCompilation=false')
    dotnet publish $csproj @dotnetArgs --artifacts-path "$work\qa-build" -p:DefineConstants=QA --self-contained false -o "$work\qa-editor"
    if ($LASTEXITCODE) { throw 'Editor test build failed' }
    $out = Join-Path "$work\tests" ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $out | Out-Null
    dotnet "$work\qa-editor\VinylStudio.dll" --smoke $out
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$out\PASS")) {
        if (Test-Path -LiteralPath "$out\error.log") { Get-Content -LiteralPath "$out\error.log" }
        throw 'Editor tests failed'
    }
    Get-Content -LiteralPath "$out\PASS"
    $package = Join-Path $work 'package\VinylStudio'
    $mode = if ($SelfContained) { 'true' } else { 'false' }
    dotnet publish $csproj @dotnetArgs --artifacts-path "$work\editor-build" -r win-x64 --self-contained $mode -p:SatelliteResourceLanguages="en%3Bru" -o $package
    if ($LASTEXITCODE) { throw 'Editor build failed' }
    foreach ($file in @($native, $integration, 'README.md', 'README.ru.md', 'ThirdParty.txt', 'Docs/OpenRage-LICENSE.txt')) {
        Copy-Item -LiteralPath $file -Destination $package -Force
    }
    if (!(Test-Path -LiteralPath "$package\VinylStudio.exe")) { throw 'Missing editor' }
    # Never include local projects, personal paths, derived archives or test output.
    foreach ($file in Get-ChildItem -LiteralPath "$work\package" -File -Recurse -Force) {
        if ($file.Extension -notin @('.dll','.exe','.json','.txt','.md','.dat','.config') -or
            ($file.Extension -eq '.json' -and $file.Name -notin @('VinylStudio.deps.json','VinylStudio.runtimeconfig.json')) -or
            ($file.Extension -eq '.exe' -and $file.Name -notin @('VinylBridge.exe','VinylStudio.exe','VinylHost.exe','createdump.exe'))) {
            throw "Unexpected file in package: $($file.Name)"
        }
    }
    Write-Host "Built $package"
} finally {
    Pop-Location
}
