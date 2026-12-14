param([switch]$Test)

$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot 'dependencies.ps1')
Add-Type -AssemblyName System.Drawing
$destination = Join-Path $PSScriptRoot "bin"
New-Item -Path $destination -ItemType Directory -Force | Out-Null
$icon = Join-Path $destination 'Pulse.ico'
$exe = Join-Path $destination 'Pulse.exe'
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($icon))
try {
    $sizes = @(16,24,32,48,64,128,256)
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Length)
    $offset = 6 + 16 * $sizes.Length
    $payload = [IO.MemoryStream]::new()
    foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size, $size)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.ScaleTransform($size/64.0, $size/64.0)
        $background = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(17,24,33))
        $g.FillEllipse($background, 0, 0, 64, 64)
        $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(92,233,193), 5.8)
        $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
        $pen.StartCap = $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
        [Drawing.Point[]]$points = @([Drawing.Point]::new(8,34), [Drawing.Point]::new(19,34),
            [Drawing.Point]::new(26,14), [Drawing.Point]::new(36,50), [Drawing.Point]::new(43,28),
            [Drawing.Point]::new(47,34), [Drawing.Point]::new(56,34))
        $g.DrawLines($pen, $points)
        $g.Dispose()
        $pen.Dispose()
        $background.Dispose()
        $png = [IO.MemoryStream]::new()
        $bitmap.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$png.Length)
        $writer.Write([int]($offset + $payload.Length))
        $png.WriteTo($payload)
        $png.Dispose()
    }
    $payload.WriteTo($writer.BaseStream)
    $payload.Dispose()
} finally {
    $writer.Dispose()
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs').FullName
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$deps = Join-Path $destination 'deps'
$options = @('/nologo', '/codepage:65001', '/platform:x64', '/optimize+', '/warnaserror+',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Xml.Linq.dll', '/r:System.Management.dll')
$options += foreach ($library in (Get-ChildItem -LiteralPath $deps -File -Filter '*.dll')) {
    "/r:$($library.FullName)"
    "/resource:$($library.FullName),$($library.Name)"
}
if ($Test) {
    $checks = Join-Path $destination 'SensorTests.exe'
    & $compiler $options /target:exe /main:SensorTests "/out:$checks" $sources (Join-Path $PSScriptRoot 'tests\SensorTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Sensor test build failed' }
    & $checks
    if ($LASTEXITCODE -ne 0) { throw 'Sensor tests failed' }
}
& $compiler $options /target:winexe "/out:$exe" "/win32icon:$icon" "/win32manifest:$manifest" $sources
if ($LASTEXITCODE -ne 0) { throw 'Pulse build failed' }
$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
$zip = Join-Path $destination "Pulse-$version-win-x64.zip"
Compress-Archive -LiteralPath $exe,(Join-Path $deps 'THIRD-PARTY-NOTICES.txt') -DestinationPath $zip -Force
Get-Item -LiteralPath $exe,$zip | Select-Object FullName,Length
