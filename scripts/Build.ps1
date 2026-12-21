[CmdletBinding()]
param(
    [string]$GamePath = $env:MUCK_PATH,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidatePattern('^[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*$')]
    [string]$Prerelease,
    [switch]$Package
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent

if (!$GamePath) {
    throw 'Set MUCK_PATH or pass -GamePath to your Muck installation with BepInEx 5 installed.'
}
if ($Prerelease -and ($Prerelease.Split('.') -match '^0[0-9]+$')) {
    throw 'Numeric prerelease identifiers cannot start with a zero.'
}
if ($Package -and $Configuration -ne 'Release') {
    throw 'The distributable ZIP requires a Release build. Use Debug without -Package for development.'
}

$GamePath = (Resolve-Path -LiteralPath $GamePath).Path
$buildProperties = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
$version = [string]$buildProperties.Project.PropertyGroup.VersionPrefix
$buildVersion = if ($Prerelease) { "$version-$Prerelease" } else { $version }
$buildArgs = @('build', (Join-Path $repo 'MuckVR.sln'), '-c', $Configuration, "-p:GamePath=$GamePath", '-warnaserror')
if ($Prerelease) {
    $buildArgs += "-p:VersionSuffix=$Prerelease"
}

Push-Location -LiteralPath $repo
try {
    & dotnet @buildArgs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)." }
}
finally {
    Pop-Location
}

if (!$Package) { return }

$output = Join-Path $repo "src/MuckVR/bin/$Configuration/net472"
$helper = Join-Path $output 'MuckVR.IndexInput'
$artifacts = Join-Path $repo 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$zipPath = Join-Path $artifacts "MuckVR-$buildVersion-win-x64.zip"

$native = Get-Content -LiteralPath (Join-Path $repo 'vendor/OpenVR/sdk.json') -Raw | ConvertFrom-Json
$tempRoot = [IO.Path]::GetTempPath()
$stage = Join-Path $tempRoot ('muckvr-package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
$stage = (Resolve-Path -LiteralPath $stage).Path
try {
    $plugins = Join-Path $stage 'BepInEx/plugins'
    $helperStage = Join-Path $plugins 'MuckVR.IndexInput'
    New-Item -ItemType Directory -Path $helperStage -Force | Out-Null

    $nativeDll = Join-Path $stage 'BepInEx/openvr_api.dll'
    Invoke-WebRequest -Uri $native.url -OutFile $nativeDll
    if ((Get-FileHash -LiteralPath $nativeDll -Algorithm SHA256).Hash -cne $native.sha256) {
        throw 'The downloaded OpenVR library does not match the pinned SHA-256.'
    }

    $mainDll = Join-Path $output 'MuckVR.dll'
    $helperExe = Join-Path $helper 'MuckVR.IndexInput.exe'
    foreach ($binary in @($mainDll, $helperExe)) {
        $versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($binary)
        if (($versionInfo.ProductVersion -split '\+', 2)[0] -cne $buildVersion) {
            throw "Unexpected product version in $binary."
        }
    }

    Copy-Item -LiteralPath $mainDll -Destination $plugins
    foreach ($name in @('MuckVR.IndexInput.exe', 'actions.json', 'bindings_knuckles.json', 'index_input.vrmanifest')) {
        Copy-Item -LiteralPath (Join-Path $helper $name) -Destination $helperStage
    }
    foreach ($name in @('README.md', 'LICENSE', 'CHANGELOG.md')) {
        Copy-Item -LiteralPath (Join-Path $repo $name) -Destination $stage
    }
    Copy-Item -LiteralPath (Join-Path $repo 'vendor/OpenVR/LICENSE') -Destination (Join-Path $stage 'OpenVR-LICENSE.txt')

    $candidate = Join-Path $stage 'candidate.zip'
    $payload = (Get-ChildItem -LiteralPath $stage).FullName
    Compress-Archive -LiteralPath $payload -DestinationPath $candidate
    & (Join-Path $PSScriptRoot 'Test-Package.ps1') -Path $candidate
    Copy-Item -LiteralPath $candidate -Destination $zipPath -Force
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$zipPath.sha256" -Value "$hash  $(Split-Path $zipPath -Leaf)" -Encoding ascii
    Get-Item -LiteralPath $zipPath
}
finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path $resolved -Parent) -eq $tempRoot.TrimEnd('\', '/') -and
        (Split-Path $resolved -Leaf) -match '^muckvr-package-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

