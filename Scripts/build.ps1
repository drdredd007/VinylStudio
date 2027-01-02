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

    & $Python -I -B -X utf8 -m unittest discover -s Scripts/Diagnostics
    if ($LASTEXITCODE) { throw 'Catalogue diagnostics tests failed' }

    $flags = @('--locked','--release')
    if ($Offline) { $flags += '--offline' }
    cargo test @flags --manifest-path Plugin/Cargo.toml
    if ($LASTEXITCODE) { throw 'Plugin tests failed' }
    cargo build @flags --manifest-path Plugin/Cargo.toml
    if ($LASTEXITCODE) { throw 'Plugin build failed' }
    $plugin = "$env:CARGO_TARGET_DIR\release\VinylStudio.asi"
    Copy-Item -LiteralPath "$env:CARGO_TARGET_DIR\release\vinyl_studio.dll" -Destination $plugin -Force
    cargo build @flags --manifest-path Plugin/Cargo.toml --features qa --bin VinylCheck --example storage_probe
    if ($LASTEXITCODE) { throw 'Plugin QA host build failed' }
    & "$PSScriptRoot\test-native.ps1"

    cargo test @flags
    if ($LASTEXITCODE) { throw 'VinylBridge tests failed' }
    cargo build @flags --bin VinylBridge
    if ($LASTEXITCODE) { throw 'VinylBridge build failed' }
    $native = "$env:CARGO_TARGET_DIR\release\VinylBridge.exe"
    $cars = & $native list | ConvertFrom-Json
    if ($LASTEXITCODE -or $cars.Count -ne 147) { throw 'Unexpected catalogue' }
    $csproj = 'Editor/VinylStudio.csproj'
    $dotnetArgs = @('-c','Release','-p:UseSharedCompilation=false',"-p:VinylNative=$plugin")
    if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cmatch '^v([0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9]+(?:[.-][a-zA-Z0-9]+)*)?)$') {
        $dotnetArgs += "-p:Version=$($Matches[1])"
    }
    if ($Offline) {
        # Use the installed SDK packs and local NuGet cache without network fallback.
        $feed = New-Item -ItemType Directory -Path "$work\offline-feed" -Force
        $dotnetArgs += "-p:RestoreSources=$($feed.FullName)"
    }
    $mode = if ($SelfContained) { 'true' } else { 'false' }
    $dotnetArgs += @('-r','win-x64','--self-contained',$mode,'-p:SatelliteResourceLanguages=en%3Bru')
    dotnet publish $csproj @dotnetArgs --artifacts-path "$work\qa-build" -p:DefineConstants=QA -o "$work\qa-editor"
    if ($LASTEXITCODE) { throw 'Editor test build failed' }
    $out = Join-Path "$work\tests" ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $out | Out-Null
    dotnet "$work\qa-editor\VinylStudio.dll" --smoke $out
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$out\PASS") -or !(Test-Path -LiteralPath "$out\NATIVE-PASS")) {
        if (Test-Path -LiteralPath "$out\error.log") { Get-Content -LiteralPath "$out\error.log" }
        throw 'Editor tests failed'
    }
    Get-Content -LiteralPath "$out\PASS","$out\NATIVE-PASS"
    & "$PSScriptRoot\test-update.ps1" -QaEditor "$work\qa-editor" -TestRoot $out -Bridge $native -DotnetArgs $dotnetArgs
    $package = Join-Path $work 'package\VinylStudio'
    dotnet publish $csproj @dotnetArgs --artifacts-path "$work\editor-build" -o $package
    if ($LASTEXITCODE) { throw 'Editor build failed' }
    foreach ($file in @($native, 'README.md', 'README.ru.md', 'BUILD.md', 'Docs/OpenRage-LICENSE.txt')) {
        Copy-Item -LiteralPath $file -Destination $package -Force
    }
    $docs=New-Item -ItemType Directory -Path "$package\Docs" -Force
    foreach ($name in 'OpenRage-LICENSE.txt','BodyParts.md','setup.png','setup-ru.png','harbour.png','harbour-ru.png') {
        Copy-Item -LiteralPath "Docs\$name" -Destination $docs.FullName -Force
    }
    if (!(Test-Path -LiteralPath "$package\VinylStudio.exe") -or !(Test-Path -LiteralPath "$package\VinylStudio.dll")) {
        throw 'Missing editor'
    }
    $notices = [IO.File]::ReadAllText("$package\ThirdParty.txt").ReplaceLineEndings()
    $license = [IO.File]::ReadAllText("$root\LICENSE").ReplaceLineEndings().Trim()
    if (!$notices.Contains($license)) { throw 'Missing Vinyl Studio license in the package' }
    # Never include local projects, personal paths, derived archives or test output.
    & "$PSScriptRoot\write-manifest.ps1" -Package $package
    Write-Host "Built $package"
} finally {
    Pop-Location
}
