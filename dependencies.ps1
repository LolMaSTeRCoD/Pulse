# Restore the Windows x64 sensor dependencies without loading any of their code.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$destination = Join-Path $PSScriptRoot 'bin\deps'
$cache = Join-Path $destination 'cache'
New-Item -ItemType Directory -Force -Path $cache | Out-Null

# NuGet ID, version, SHA-256 of the complete package.
$packages = @(
    'BlackSharp.Hardware.CPU 1.0.4 8AD59FC1AEE07AD3EDBBFBA73994A38C9893D5E85C705DA413271F8667B8652B'
    'BlackSharp.Hardware.Abstractions 1.0.4 8382585EB0DBA1233389081F9E8324F025789DB1A39846F8987CD313C5909EA5'
    'BlackSharp.Hardware.Chipset 1.0.4 94B3101C92AC07BA993B413A966EECAB12E9A9FB8AF9ABF0C07B4DB38C423F5C'
    'BlackSharp.Hardware.Localization 1.0.4 0495238416851ADBD65C95513A93E5F8F591D5465268DB8789BF6CE929303DB2'
    'BlackSharp.Core 1.3.3 FA8BA6C2F7127B581C3E9CD792406E3CBED6AA7C850CD2763FCA1566CA9E651B'
    'BlackSharp.Driver 1.0.0 E495E19CF5F0F6B7DC757D113D0907C9B4FAB5A9C13D412F28CB61766683CC96'
    'System.Memory 4.6.3 26078AEB758C9AE985E8BF851F973026061DA6A5EB4837204D0C2D2204C72955'
    'System.Buffers 4.6.1 B00451E91D016FBEC091AD1E361F3A7015E1D91D4047F7E48A74455B2A673D79'
    'System.Numerics.Vectors 4.6.1 2BC500A86DCB02F2032D6D877F9E2D6E9E4A79080E57239B4198679D4031F2C7'
    'System.Runtime.CompilerServices.Unsafe 6.1.2 5F6A7F53AF3465F92BEB6DA873EBE0E496206C313313B98BADEE4355A6B25937'
)

function Get-PinnedFile([string]$Uri, [string]$Name, [string]$Hash) {
    $file = Join-Path $cache $Name
    if ((Test-Path -LiteralPath $file -PathType Leaf) -and
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $Hash) {
        return $file
    }

    $pending = Join-Path $cache ([IO.Path]::GetRandomFileName())
    try {
        Invoke-WebRequest -Uri $Uri -UseBasicParsing -OutFile $pending -TimeoutSec 60
        if ((Get-FileHash -LiteralPath $pending -Algorithm SHA256).Hash -ne $Hash) {
            throw "SHA-256 verification failed for $Name."
        }
        Move-Item -LiteralPath $pending -Destination $file -Force
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
    return $file
}

$notices = [Text.StringBuilder]::new()
[void]$notices.AppendLine(@'
Pulse - third-party components

The unmodified BlackSharp assemblies and their embedded HAWK driver are
distributed under the Mozilla Public License 2.0. You can obtain the source
code for each version at the exact upstream revisions listed below.
BlackSharp.Core, Copyright (c) 2025 Florian K.
BlackSharp.Hardware and BlackSharp.Driver, Copyright (c) 2026 Florian K.
The driver package also contains the upstream Linux module source archive
with its own licensing notices. Windows uses only the HAWK driver.

The Microsoft .NET libraries below are distributed under the MIT License.
Copyright (c) Microsoft Corporation. All rights reserved.
Copyright (c) .NET Foundation and Contributors.

'@)

foreach ($package in $packages) {
    $id, $version, $hash = $package.Split(' ')
    $lower = $id.ToLowerInvariant()
    $name = "$lower.$version.nupkg"
    $uri = "https://api.nuget.org/v3-flatcontainer/$lower/$version/$name"
    $file = Get-PinnedFile $uri $name $hash
    $framework = if ($id.StartsWith('System.')) { 'net462' } else { 'net472' }
    $archive = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $assembly = $archive.GetEntry("lib/$framework/$id.dll")
        $manifest = $archive.GetEntry("$id.nuspec")
        if (!$assembly -or !$manifest) { throw "Missing library or manifest in $name." }
        $reader = [IO.StreamReader]::new($manifest.Open())
        try {
            $metadata = ([xml]$reader.ReadToEnd()).package.metadata
        } finally {
            $reader.Dispose()
        }
        $source = $metadata.repository.url
        $revision = $metadata.repository.commit
        if ($metadata.id -ne $id -or $metadata.version -ne $version -or
            !$source -or $revision -notmatch '^[a-f0-9]{40}$') {
            throw "Unexpected package metadata for $name."
        }
        [void]$notices.AppendLine("$id $version ($($metadata.license.InnerText))")
        [void]$notices.AppendLine("https://www.nuget.org/packages/$id/$version")
        [void]$notices.AppendLine("$source/tree/$revision")
        [void]$notices.AppendLine()
        [IO.Compression.ZipFileExtensions]::ExtractToFile($assembly, (Join-Path $destination "$id.dll"), $true)
    } finally {
        $archive.Dispose()
    }
}

# Upstream license texts are not present in the NuGet archives.
$raw = 'https://raw.githubusercontent.com'
$mplUrl = "$raw/Blacktempel/BlackSharp.Hardware/d78edfa335c496a758f17533900e8d140265ddfd/LICENSE"
$mitUrl = "$raw/dotnet/maintenance-packages/f62ca0009b038cab4725a720f386623a969d73ad/LICENSE"
$mpl = Get-PinnedFile $mplUrl 'MPL-2.0.txt' '1BB96FCE37902E1F285EC22A96D56B5001BD71B5B868A0567928F0B455C52A59'
$mit = Get-PinnedFile $mitUrl 'MIT.txt' 'CFC21F5E8BD655AE997EEC916138B707B1D290B83272C02A95C9F821B8C87310'
foreach ($license in @($mpl, $mit)) {
    [void]$notices.AppendLine([IO.File]::ReadAllText($license))
    [void]$notices.AppendLine()
}
[IO.File]::WriteAllText((Join-Path $destination 'THIRD-PARTY-NOTICES.txt'), $notices.ToString())
