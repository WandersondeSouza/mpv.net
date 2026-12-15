# Get-Command can find a Windows Store alias before an installed interpreter.
# Probe only the interpreter. A failing catalog script must never be retried.
$ErrorActionPreference = 'Stop'

foreach ($name in 'python', 'py', 'python3') {
    $options = @()
    if ($name -eq 'py') { $options = @('-3') }

    foreach ($command in Get-Command $name -CommandType Application -All -ErrorAction SilentlyContinue) {
        try {
            $exe = & $command.Source @options -c 'import sys; print(sys.executable) if sys.version_info[0] == 3 else sys.exit(1)' 2>$null
            if ($LASTEXITCODE -eq 0 -and $exe -and (Test-Path -LiteralPath $exe -PathType Leaf)) {
                return $exe
            }
        }
        catch {
            # A stale alias or launcher can fail before starting Python.
            continue
        }
    }
}

throw 'Python 3 is required for gettext catalogs. Install Python 3 and make python, py -3 or python3 available to the build process.'
