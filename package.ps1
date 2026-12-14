param([string]$CompilerPath)

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'bin'
foreach ($file in 'Pulse.exe', 'Pulse.ico', 'components\Pulse-CPU-Setup.exe', 'deps\THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $output $file) -PathType Leaf)) {
        throw "Missing $file. Run build.ps1 first."
    }
}

$CompilerPath = & (Join-Path $PSScriptRoot 'inno.ps1') $CompilerPath
& $CompilerPath /Q (Join-Path $PSScriptRoot 'Pulse.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
Get-Item -LiteralPath (Join-Path $output 'Pulse-Setup.exe') | Select-Object FullName, Length
