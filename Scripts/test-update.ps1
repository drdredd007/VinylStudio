#Requires -Version 7.0
# Compile a second QA app and run an update from a local fixture. No HTTP, launchers or game data.
param(
    [Parameter(Mandatory)][string]$QaEditor,
    [Parameter(Mandatory)][string]$TestRoot,
    [Parameter(Mandatory)][string]$Bridge,
    [Parameter(Mandatory)][string[]]$DotnetArgs
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $TestRoot ('Update тест '+[Guid]::NewGuid().ToString('N').Substring(0,8))
$source=Join-Path $test 'release\VinylStudio'
$old=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $QaEditor 'VinylStudio.exe')).ProductVersion.Split('+')[0]
$number=[version]$old.Split('-')[0]
$new=if ($old.Contains('-')) { $number.ToString() } else { '{0}.{1}.{2}' -f $number.Major,$number.Minor,($number.Build+1) }
$flags=@($DotnetArgs | Where-Object {$_ -notlike '-p:Version=*'})
& dotnet publish "$root\Editor\VinylStudio.csproj" @flags "-p:Version=$new" --artifacts-path "$test\build" -p:DefineConstants=QA -o $source
if ($LASTEXITCODE) {throw 'Update fixture build failed'}

function Complete-EditorFixture([string]$dir) {
    Copy-Item -LiteralPath $Bridge -Destination "$dir\VinylBridge.exe"
    foreach ($name in 'README.md','README.ru.md','BUILD.md','ThirdParty.txt','Docs\OpenRage-LICENSE.txt') {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $dir
    }
    $null=New-Item -ItemType Directory -Path "$dir\Docs"
    foreach ($name in 'setup.png','setup-ru.png','harbour.png','harbour-ru.png','OpenRage-LICENSE.txt','BodyParts.md') {
        Copy-Item -LiteralPath "$root\Docs\$name" -Destination "$dir\Docs"
    }
    & "$PSScriptRoot\write-manifest.ps1" -Package $dir
}
Set-Content -LiteralPath "$source\NewComponent.dll" -Value 'fixture file'
Complete-EditorFixture $source
$archive=Join-Path $test "VinylStudio-v$new-windows-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($source,$archive,[IO.Compression.CompressionLevel]::Fastest,$true)
foreach ($mode in 'success','rollback') {
    $dir=Join-Path $test "$mode\VinylStudio"
    $null=New-Item -ItemType Directory -Path $dir
    foreach ($file in Get-ChildItem -LiteralPath $QaEditor -File) {
        Copy-Item -LiteralPath $file.FullName -Destination $dir
    }
    # Exercise both obsolete and newly added files in addition to binary replacements.
    Set-Content -LiteralPath "$dir\Retired.dll" -Value 'fixture file'
    Complete-EditorFixture $dir
    $oldManifest=(Get-FileHash -LiteralPath "$dir\VinylStudio.files.txt").Hash
    $null=New-Item -ItemType Directory -Path "$dir\Projects","$dir\mods","$dir\Cache"
    $keep=@('settings.local.json','Projects\QA project.vinyl','mods\VinylStudio.asi','Cache\test.bin','personal.txt')
    foreach ($name in $keep) { Set-Content -LiteralPath (Join-Path $dir $name) -Value 'keep me' -NoNewline }
    Set-Content -LiteralPath "$dir\fixture.mode" -Value $mode
    $info=[Diagnostics.ProcessStartInfo]::new("$dir\VinylStudio.exe")
    $info.WorkingDirectory=$dir
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    foreach ($arg in '--qa-upgrade',$archive,$new) {$info.ArgumentList.Add($arg)}
    $child=[Diagnostics.Process]::Start($info)
    if (!$child.WaitForExit(150000) -or $child.ExitCode -ne 0) {
        if (Test-Path -LiteralPath "$dir\failure.txt") { Get-Content -LiteralPath "$dir\failure.txt" }
        throw "Update handoff failed ($mode)"
    }
    $time=[Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150
        $folders=@(Get-ChildItem -LiteralPath $dir -Directory -Filter 'VinylStudio-backup-*')
        $finished=(Test-Path -LiteralPath "$dir\restarted.txt") -and $folders.Count -eq 1 -and !(Test-Path -LiteralPath (Join-Path $folders[0].FullName 'next'))
    } until ($finished -or $time.Elapsed.TotalSeconds -gt 120)
    if (!$finished) { throw "Editor did not complete restart ($mode)" }
    $backup=$folders[0].FullName
    $expected=if ($mode -eq 'success') {$new} else {$old}
    if ((Get-Content -LiteralPath "$dir\restarted.txt" -Raw) -ne $expected) { throw "Wrong active build ($mode)" }
    if ((Get-FileHash -LiteralPath "$backup\previous\VinylStudio.files.txt").Hash -ne $oldManifest) { throw 'Backup mismatch' }
    $ref=if ($mode -eq 'success') { $source } else { "$backup\previous" }
    if ((Get-FileHash -LiteralPath "$dir\VinylStudio.files.txt").Hash -ne (Get-FileHash -LiteralPath "$ref\VinylStudio.files.txt").Hash) {throw "Wrong manifest ($mode)"}
    foreach ($name in $keep) {
        if ((Get-Content -LiteralPath (Join-Path $dir $name) -Raw) -cne 'keep me') { throw "Unexpected change to $name" }
    }
    if ((Test-Path -LiteralPath "$dir\Retired.dll") -ne ($mode -eq 'rollback')) { throw 'Obsolete file handling' }
    if ((Test-Path -LiteralPath "$dir\NewComponent.dll") -ne ($mode -eq 'success')) { throw 'New file handling' }
    if ((Test-Path -LiteralPath "$backup\rollback.txt") -ne ($mode -eq 'rollback')) { throw 'Rollback status' }
    Write-Host "Editor update $mode passed. Launched $expected and preserved all five user files."
}
