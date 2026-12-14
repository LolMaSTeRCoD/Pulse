param([string]$CompilerPath)

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'bin'
foreach ($file in 'Pulse.exe', 'Pulse.ico', 'deps\THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $output $file) -PathType Leaf)) {
        throw "Missing $file. Run build.ps1 first."
    }
}

if (-not $CompilerPath) {
    $paths = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        (Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    )
    $CompilerPath = $paths | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
}
if (-not $CompilerPath) {
    throw 'Install Inno Setup 6.3 or later with the Russian language file, or pass -CompilerPath with the full path to ISCC.exe.'
}

& $CompilerPath /Q (Join-Path $PSScriptRoot 'Pulse.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
Get-Item -LiteralPath (Join-Path $output 'Pulse-Setup.exe') | Select-Object FullName, Length
