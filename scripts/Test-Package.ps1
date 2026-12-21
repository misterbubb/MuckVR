[CmdletBinding()]
param([Parameter(Mandatory)][string]$Path)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$native = Get-Content -LiteralPath (Join-Path $repo 'vendor/OpenVR/sdk.json') -Raw | ConvertFrom-Json
Add-Type -AssemblyName System.IO.Compression.FileSystem

$files = @(
    'BepInEx/openvr_api.dll'
    'BepInEx/plugins/MuckVR.dll'
    'BepInEx/plugins/MuckVR.IndexInput/MuckVR.IndexInput.exe'
    'BepInEx/plugins/MuckVR.IndexInput/actions.json'
    'BepInEx/plugins/MuckVR.IndexInput/bindings_knuckles.json'
    'BepInEx/plugins/MuckVR.IndexInput/index_input.vrmanifest'
    'README.md'
    'LICENSE'
    'OpenVR-LICENSE.txt'
    'CHANGELOG.md'
)

$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
try {
    foreach ($entry in $zip.Entries) {
        $entryPath = $entry.FullName.Replace('\', '/')
        if ($entryPath.StartsWith('/') -or $entryPath -match '(^|/)\.\.?(/|$)|:') {
            throw "Unsafe ZIP path: $entryPath"
        }
    }
    $payload = @($zip.Entries | Where-Object { $_.Name })
    $paths = @($payload | ForEach-Object { $_.FullName.Replace('\', '/') })
    if ($paths.Count -ne $files.Count -or (Compare-Object $files $paths -CaseSensitive)) {
        throw "Unexpected release ZIP contents: $($paths -join ', ')"
    }
    if ($payload | Where-Object { $_.Length -le 0 }) {
        throw 'The release ZIP contains an empty file.'
    }
    $nativeEntry = $payload | Where-Object { $_.FullName.Replace('\', '/') -ceq 'BepInEx/openvr_api.dll' }
    $stream = $nativeEntry.Open()
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $native.sha256) {
            throw 'The packaged OpenVR library does not match the pinned SHA-256.'
        }
    }
    finally { $stream.Dispose() }
}
finally { $zip.Dispose() }
Write-Host "Verified release ZIP contents and native library: $Path"

