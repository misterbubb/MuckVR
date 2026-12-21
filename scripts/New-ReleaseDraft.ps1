[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$')]
    [string]$Tag,
    [string]$GamePath = $env:MUCK_PATH
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$buildProperties = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
$version, $suffix = $Tag.Substring(1) -split '-', 2
if ($version -cne [string]$buildProperties.Project.PropertyGroup.VersionPrefix) {
    throw 'The tag must match the maintained version in Directory.Build.props.'
}

& (Join-Path $PSScriptRoot 'Test-Source.ps1') -CheckHistory
$changes = & git -C $repo status --porcelain
if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Use a clean tagged checkout.' }
$tagCommit = & git -C $repo rev-list -n 1 "refs/tags/$Tag"
if ($LASTEXITCODE -ne 0 -or !$tagCommit -or $tagCommit -ne (& git -C $repo rev-parse HEAD)) {
    throw 'The selected tag must point to the current checkout.'
}

if (!$PSCmdlet.ShouldProcess($Tag, 'Build and upload a GitHub release draft')) { return }
Get-Command gh -ErrorAction Stop | Out-Null
$tagRef = "refs/tags/$Tag"
$remoteTag = & git -C $repo ls-remote --tags origin $tagRef "$tagRef^{}"
if ($LASTEXITCODE -ne 0 -or !$remoteTag) { throw 'Push the selected tag to origin before creating a draft.' }
$tagRow = ($remoteTag | Where-Object { $_.EndsWith('^{}') } | Select-Object -First 1) ?? @($remoteTag)[0]
$remoteCommit = ($tagRow -split '\s+', 2)[0]
if ($remoteCommit -ne $tagCommit) { throw 'The local and remote tags point to different commits.' }
$buildOptions = @{ GamePath = $GamePath; Configuration = 'Release'; Package = $true }
if ($suffix) { $buildOptions.Prerelease = $suffix }
$package = & (Join-Path $PSScriptRoot 'Build.ps1') @buildOptions
$argsForRelease = @('release', 'create', $Tag, $package.FullName, "$($package.FullName).sha256",
    '--draft', '--verify-tag', '--generate-notes', '--title', "MuckVR $Tag")
if ($suffix) { $argsForRelease += '--prerelease' }

Push-Location -LiteralPath $repo
try {
    & gh @argsForRelease
    if ($LASTEXITCODE -ne 0) { throw 'GitHub did not create the release draft.' }
}
finally { Pop-Location }

