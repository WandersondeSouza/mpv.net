param(
    [string] $PoDirectory = "$PSScriptRoot/po",
    [string] $PotPath = "$PSScriptRoot/source.pot",
    [switch] $ValidateOnly
)

$ErrorActionPreference = 'Stop'

$python = & "$PSScriptRoot/resolve-python.ps1"

$script = Join-Path $PSScriptRoot 'normalize-po-files.py'
if (-not (Test-Path $script)) {
    throw "Normalization script not found: $script"
}

$args = @(
    $script,
    '--po-directory', $PoDirectory,
    '--pot-path', $PotPath,
    '--fill-empty'
)

if ($ValidateOnly) {
    $args += '--validate-only'
}

& $python @args
if ($LastExitCode) {
    throw "PO normalization/validation failed with exit code $LastExitCode"
}
