#Requires -Version 5.1
<#
.SYNOPSIS
Checks registered native VinylStudio cards in one running Vodka process.
.EXAMPLE
.\Check-VinylCatalog.ps1 -Vodka .\Vodka\vodka.exe -Json
.EXAMPLE
.\Check-VinylCatalog.ps1 -ProcessId 12345 -Log .\logs\launcher.log
#>
[CmdletBinding(DefaultParameterSetName = 'ByPath')]
param(
    [Parameter(Mandatory = $true, ParameterSetName = 'ByPath')]
    [ValidateNotNullOrEmpty()]
    [string]$Vodka,
    [Parameter(Mandatory = $true, ParameterSetName = 'ByPid')]
    [ValidateRange(1, 2147483647)]
    [int]$ProcessId,
    [ValidateSet(1, 2, 4)]
    [int]$FeatureCount,
    [string]$Log,
    [string]$Library,
    [switch]$Json,
    [string]$Python
)

$ErrorActionPreference = 'Stop'
# Let the caller inspect the checker's exit code even if the host treats
# non-zero native exits as PowerShell exceptions.
$PSNativeCommandUseErrorActionPreference = $false
if (-not $Python) {
    $launcher = Get-Command -Name py.exe, python.exe -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $launcher) { throw 'Install 64-bit Python 3.10+ or specify -Python with its executable path.' }
    $Python = $launcher.Source
}
$arguments = @('-I', '-B', '-X', 'utf8', (Join-Path $PSScriptRoot 'check_catalog.py'))
if ($PSCmdlet.ParameterSetName -eq 'ByPath') { $arguments += @('--vodka', $Vodka) }
else { $arguments += @('--pid', $ProcessId) }
if ($FeatureCount) { $arguments += @('--feature-count', $FeatureCount) }
if ($Log) { $arguments += @('--log', $Log) }
if ($Library) { $arguments += @('--library', $Library) }
if ($Json) { $arguments += '--json' }

& $Python @arguments
exit $LASTEXITCODE
