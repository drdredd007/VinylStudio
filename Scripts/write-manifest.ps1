#Requires -Version 7.0
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Package).FullName
if ((Split-Path -Leaf $root) -cne 'VinylStudio') { throw 'Expected a VinylStudio package folder' }
$extra = Get-ChildItem -LiteralPath (Split-Path -Parent $root) -Force | Where-Object Name -cne 'VinylStudio'
if ($extra) { throw 'Package output contains unrelated files. Use a clean build directory.' }
# The updater backs up and replaces only the files owned by this package.
$owned = @(
    'VinylStudio.exe','VinylStudio.runtimeconfig.json','VinylStudio.deps.json','VinylBridge.exe',
    'README.md','README.ru.md','BUILD.md','ThirdParty.txt','OpenRage-LICENSE.txt',
    'Docs/OpenRage-LICENSE.txt','Docs/BodyParts.md','Docs/setup.png','Docs/setup-ru.png',
    'Docs/harbour.png','Docs/harbour-ru.png'
)
foreach ($name in $owned + 'VinylStudio.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Missing $name" }
}
# Readers may open these guides from the extracted package without a source checkout.
foreach ($name in $owned | Where-Object { $_ -like '*.md' }) {
    $file = Join-Path $root $name
    foreach ($link in [regex]::Matches([IO.File]::ReadAllText($file), '\]\(([^)]+)\)')) {
        $relative = $link.Groups[1].Value.Split('#')[0]
        if (!$relative -or $relative -match '^https://') { continue }
        $path = [IO.Path]::GetFullPath($relative, (Split-Path -Parent $file))
        if ([IO.Path]::GetRelativePath($root, $path).Replace('\','/') -cnotin $owned) {
            throw "Missing package link in $name -> $relative"
        }
    }
}
$hashes = foreach ($file in (Get-ChildItem -LiteralPath $root -Force -Recurse | Sort-Object FullName)) {
    $name = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\','/')
    if ($file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Link in package: $name" }
    if ($file.PSIsContainer -and $name -ceq 'Docs') { continue }
    if ($name -ceq 'VinylStudio.files.txt') { continue }
    if ($file.PSIsContainer -or $name -match '^(dokan|VinylHost|VinylCheck|vinyl_studio\.)' -or
        ($name -cnotin $owned -and $name -cne 'createdump.exe' -and $name -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*\.dll$')) {
        throw "Unexpected file in package: $name"
    }
    '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash,$name
}
# The tag workflow verifies this manifest with sha256sum on Linux.
[IO.File]::WriteAllText("$root\VinylStudio.files.txt", ($hashes -join [char]10) + [char]10, [Text.UTF8Encoding]::new($false))
