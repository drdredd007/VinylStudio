#Requires -Version 7.0
# Only VinylCheck runs here. It recognises its own synthetic folder and
# treats the game filename in its arguments as a path marker.
$ErrorActionPreference = 'Stop'
$work = Join-Path (Split-Path -Parent $PSScriptRoot) 'work'
$release = Join-Path $work 'cargo\release'
$tests = Join-Path $work 'tests'
$scratch = Join-Path $tests ('native-' + [Guid]::NewGuid().ToString('N'))
foreach ($dir in @($work, $tests)) {
    if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a local test directory: $dir"
    }
}
New-Item -ItemType Directory -Path $scratch | Out-Null
$originalGame = $env:LARP_GAME_DIR
$originalOff = $env:LARP_NO_MODS
$originalRpf = $env:LARP_MODS_RPF
try {
    $env:LARP_GAME_DIR = $null
    $env:LARP_NO_MODS = $null
    $exe = Join-Path $scratch 'vodka.exe'
    $marker = Join-Path $scratch 'fixture\game_scarlett_master.exe'
    New-Item -ItemType Directory -Path "$scratch\mods" | Out-Null
    Copy-Item -LiteralPath "$release\VinylCheck.exe" -Destination $exe
    Copy-Item -LiteralPath "$release\VinylStudio.asi" -Destination "$scratch\mods\VinylStudio.asi"
    Push-Location -LiteralPath $scratch
    try {
        & $exe fixtures
        if ($LASTEXITCODE) { throw 'Could not create synthetic fixtures' }
        $receiptPath = Join-Path $scratch 'mods\VinylStudio\sets\abcdef12345678901234567890123456\ready'
        $receipt = [IO.File]::ReadAllLines($receiptPath)
        foreach ($name in 'larp.exe','Custom Runner.exe') {
            Copy-Item -LiteralPath $exe -Destination (Join-Path $scratch $name)
        }
        # A separate DLL with real synchronous file calls, loaded by VinylCheck.
        # Exercise both paths reported by Tequila during ASI loading.
        $native = New-Item -ItemType Directory -Path "$scratch\native"
        $title = Join-Path $native.FullName 'tequila.exe'
        $visible = Join-Path $scratch 'tequila.exe'
        Copy-Item -LiteralPath $exe -Destination $title
        Copy-Item -LiteralPath $exe -Destination $visible
        Copy-Item -LiteralPath "$release\examples\storage_probe.dll" -Destination "$scratch\native\tequila_native.dll"
        $game = Join-Path $scratch 'fixture'
        $collision = Join-Path $scratch 'mods\rpf\packs.rpf'
        New-Item -ItemType Directory -Path (Split-Path -Parent $collision) | Out-Null
        foreach ($mode in 'native', 'root-alias', 'missing-storage', 'missing-root', 'unrelated-root', 'mods-off','replacement','replacement-off') {
            $env:LARP_GAME_DIR = $game
            $env:LARP_NO_MODS = $null
            $env:LARP_MODS_RPF = $null
            $test = $title
            $options = @('--storage-test', $game)
            switch ($mode) {
                'root-alias' { $test = $visible }
                'missing-storage' { $options += '--no-storage' }
                'missing-root' { $env:LARP_GAME_DIR = $null }
                'unrelated-root' { $env:LARP_GAME_DIR = $scratch }
                'mods-off' { $env:LARP_NO_MODS = '1' }
                'replacement' { [IO.File]::WriteAllText($collision, 'fixture only') }
                'replacement-off' { $env:LARP_MODS_RPF = '0' }
            }
            if ($mode -notin 'native','root-alias','replacement-off') { $options += '--expect-stock' }
            Write-Host "Testing split host ($mode)"
            $result = & $test @options
            $result
            if ($LASTEXITCODE -or $result -notcontains 'PASS') { throw "Split host test failed ($mode)" }
        }
        Remove-Item -LiteralPath $collision
        $env:LARP_GAME_DIR = $null
        $env:LARP_MODS_RPF = $null
        $env:LARP_NO_MODS = $null
        foreach ($mode in @('enabled', 'wrong-title', 'damaged-paint', 'disabled')) {
            $options = @('run', $marker, '--execute')
            if ($mode -eq 'wrong-title') {
                $options[1] = Join-Path $scratch 'fixture\another.exe'
                $options += '--expect-stock'
            }
            if ($mode -eq 'damaged-paint') {
                $broken = $receipt.Clone()
                $broken[3] = ('0' * 64)
                [IO.File]::WriteAllLines($receiptPath, $broken)
                $options += '--expect-stock'
            }
            if ($mode -eq 'disabled') {
                [IO.File]::WriteAllLines($receiptPath, $receipt)
                Set-Content -LiteralPath "$scratch\mods\VinylStudio\native.txt" -Value 'off' -NoNewline -Encoding ascii
                $options += '--expect-stock'
            }
            foreach ($name in 'vodka.exe','larp.exe','Custom Runner.exe') {
                Write-Host "Testing native plugin ($name, $mode)"
                $result = & (Join-Path $scratch $name) @options
                $result
                if ($LASTEXITCODE -or $result -notcontains 'PASS') {
                    throw "Native plugin smoke test failed ($name, $mode)"
                }
            }
            if ($mode -in 'damaged-paint','disabled') {
                $env:LARP_GAME_DIR = $game
                $result = & $title --storage-test $game --expect-stock
                $env:LARP_GAME_DIR = $null
                if ($LASTEXITCODE -or $result -notcontains 'PASS') { throw "Split host test failed ($mode)" }
                Write-Host "Split host ($mode) stayed on stock files"
            }
        }
    } finally {
        Pop-Location
    }
} finally {
    $env:LARP_GAME_DIR = $originalGame
    $env:LARP_NO_MODS = $originalOff
    $env:LARP_MODS_RPF = $originalRpf
    $resolved = (Resolve-Path -LiteralPath $scratch).ProviderPath
    if ($resolved -ne $scratch -or !($resolved.StartsWith("$tests\native-")) -or
        ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $resolved -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
        throw "Unexpected native test path: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
