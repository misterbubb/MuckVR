[CmdletBinding()]
param(
    [switch]$CheckHistory,
    [string]$SourceArchive
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$rootFiles = @(
    '.editorconfig', '.gitattributes', '.gitignore', 'CHANGELOG.md', 'CONTRIBUTING.md',
    'Directory.Build.props', 'global.json', 'LICENSE', 'MuckVR.sln', 'README.md'
)
$rules = @{
    '.github' = '\.(md|yml)$'
    'docs' = '\.md$'
    'scripts' = '\.ps1$'
    'src' = '\.(cs|csproj|json|vrmanifest)$'
    'vendor' = '^vendor/OpenVR/(LICENSE|README\.md|openvr_api\.cs|sdk\.json)$'
}

$paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $rootFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $repo $file) -PathType Leaf)) {
        throw "Missing repository file: $file"
    }
    [void]$paths.Add($file)
}
foreach ($folder in $rules.Keys) {
    foreach ($item in Get-ChildItem -LiteralPath (Join-Path $repo $folder) -File -Recurse -Force) {
        $relative = [IO.Path]::GetRelativePath($repo, $item.FullName).Replace('\', '/')
        if ($relative -match '/(bin|obj)/') { continue }
        if ($relative -cnotmatch $rules[$folder] -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected source file: $relative"
        }
        if (!$paths.Add($relative)) {
            throw "Duplicate source path: $relative"
        }
    }
}
foreach ($path in $paths) {
    $entry = Get-Item -LiteralPath (Join-Path $repo $path) -Force
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked source is not allowed: $path" }
}

$hasGit = Test-Path -LiteralPath (Join-Path $repo '.git')
if ($hasGit) {
    $tracked = & git -C $repo ls-files
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect tracked files.' }
    foreach ($file in $tracked) {
        if (!$paths.Contains($file) -and (Test-Path -LiteralPath (Join-Path $repo $file))) {
            throw "Tracked path is outside the source allowlist: $file"
        }
    }
}
if ($CheckHistory) {
    if (!$hasGit) { throw 'History validation requires a Git checkout.' }
    if ((& git -C $repo rev-parse --is-shallow-repository) -eq 'true') {
        throw 'Fetch complete history before validating a release.'
    }
    $history = & git -C $repo log HEAD --name-only --format= --
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect Git history.' }
    $excluded = @($history | Where-Object {
        $_ -match '(^|/)(Assembly-CSharp|Muck_Data|VRMODReferences|BepInEx|bin|obj)(/|$)|\.(dll|exe|pdb|zip|nupkg|assets|ress|cfg|log)$|(^|/)\.env(\.|$)'
    } | Sort-Object -Unique)
    if ($excluded.Count) {
        throw "History contains $($excluded.Count) excluded paths (for example, $($excluded[0])). Use an independently initialized repository from a reviewed source snapshot."
    }
}

$helper = Join-Path $repo 'src/MuckVR.IndexInput'
$actions = Get-Content -LiteralPath (Join-Path $helper 'actions.json') -Raw | ConvertFrom-Json
$manifest = Get-Content -LiteralPath (Join-Path $helper 'index_input.vrmanifest') -Raw | ConvertFrom-Json
if ($manifest.applications.Count -ne 1 -or $manifest.applications[0].binary_path_windows -cne 'MuckVR.IndexInput.exe') {
    throw 'The SteamVR application manifest must point to the packaged Index helper.'
}
foreach ($hand in @('left', 'right')) {
    $action = "/actions/fingers/in/$hand"
    $definition = @($actions.actions | Where-Object { $_.name -ceq $action -and $_.type -ceq 'skeleton' })
    if ($definition.Count -ne 1 -or $definition[0].skeleton -cne "/skeleton/hand/$hand") {
        throw "Missing skeleton action for $hand hand."
    }

    $default = @($actions.default_bindings | Where-Object controller_type -CEQ 'knuckles')
    if ($default.Count -ne 1 -or $default[0].binding_url -cne 'bindings_knuckles.json') {
        throw 'The Index default binding must reference the packaged controller binding.'
    }
    $binding = Get-Content -LiteralPath (Join-Path $helper $default[0].binding_url) -Raw | ConvertFrom-Json
    $mapped = @($binding.bindings.'/actions/fingers'.skeleton | Where-Object {
        $_.output -ceq $action -and $_.path -ceq "/user/hand/$hand/input/skeleton/$hand"
    })
    if ($binding.controller_type -cne 'knuckles' -or $mapped.Count -ne 1) {
        throw "The Index binding must map the $hand hand action exactly once."
    }
}

Write-Host "Verified $($paths.Count) source files and the Index input manifests."
if ($SourceArchive) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SourceArchive)
    if ([IO.Path]::GetExtension($destination) -cne '.zip') { throw 'The source archive must use .zip.' }
    $parent = Split-Path $destination -Parent
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $stream = [IO.File]::Open($destination, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($path in ($paths | Sort-Object)) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, (Join-Path $repo $path), $path, [IO.Compression.CompressionLevel]::Optimal)
            }
        }
        finally { $archive.Dispose() }
    }
    finally { $stream.Dispose() }
    Write-Host "Exported reviewed source paths to $destination"
}

