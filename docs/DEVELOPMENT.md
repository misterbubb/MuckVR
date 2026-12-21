# Development and releases

## Source layout

- `src/MuckVR/` contains the BepInEx plugin. Runtime files are grouped by feature, including avatar, combat, geometry, input, interaction, movement, multiplayer, rendering, UI, and diagnostics. Harmony patches live beside the feature they adapt.
- `src/MuckVR.IndexInput/` contains the small SteamVR input executable and its action and binding manifests. `src/Shared/` contains the data format shared by the two projects.
- `vendor/OpenVR/` contains Valve's managed bindings, license, and the pinned native SDK manifest. `scripts/` handles validation, building, packaging, and release drafts.

## Build

Use Windows, PowerShell 7, the .NET 8 SDK, and a local Steam installation of Muck with BepInEx 5. Build verification used Muck Steam build 7077400 (Unity 2019.4.19f1) and BepInEx 5.4.11. The plugin targets .NET Framework 4.7.2 for Muck's Unity Mono runtime. If your machine lacks the reference assemblies, the .NET SDK can restore the Microsoft reference assemblies package through NuGet.

```powershell
$env:MUCK_PATH = 'D:/SteamLibrary/steamapps/common/Muck'
./scripts/Build.ps1 -Configuration Debug
./scripts/Build.ps1 -Configuration Release
```

You can also pass `-GamePath` to the script or run `dotnet build MuckVR.sln -c Release -p:GamePath=<path>`. Keep the `MuckVR.IndexInput` folder alongside the plugin when installing files from `src/MuckVR/bin/<configuration>/net472/`. The script reads the game and loader assemblies from the local installation. It does not install files into Muck.

Debug builds carry a `-dev` suffix by default. Release builds can carry a prerelease suffix such as `rc.1`. The package and reported build version preserve the suffix. The BepInEx plugin attribute uses the numeric version because BepInEx 5 parses it as `System.Version`. The numeric version lives in `Directory.Build.props`. Builds do not bump it.

## Verify

```powershell
./scripts/Test-Source.ps1
./scripts/Build.ps1 -Package -Prerelease rc.1
./scripts/Test-Package.ps1 -Path ./artifacts/MuckVR-0.1.0-rc.1-win-x64.zip
```

Packaging verifies the published OpenVR x64 library against its pinned SHA-256, writes a ZIP with an explicit file list, and creates a SHA-256 file for the ZIP. Use the version from your checkout in the last command. A stable package uses `-Package` without a suffix. Review the root README, license, and changelog in the archive.

On a copy of the game installation, check a fresh install from the ZIP, SteamVR startup and desktop fallback, a world and the return to the title menu, inventory and settings, melee and bow, and a mixed Steam lobby. Test Index input with Index controllers. If the recording path changed, test starting and stopping a recording, changing FOV and smoothing, and leaving and re-entering a world. Compilation and packaging checks cannot exercise these runtime paths.

## GitHub setup and source migration

GitHub-hosted validation checks source paths and history, checks the SteamVR manifests, and builds the Index helper in Debug and Release. The full plugin and distributable build run locally against your installed game. There is no need to upload game files or give public pull requests access to a machine with Muck installed.

Enable GitHub Actions, and optionally require the **Source and Index helper** check through a branch ruleset for `main`. Keep repository workflow permissions read-only. No GitHub Actions secrets or deployment environment are required. Enable Issues to use the bug and feature templates.

Some older local commits contain decompiled game files. Review the clean source export before populating the public repository. Initialize a **separate checkout** from that export so the original history stays intact locally. The export contains source files and permissions notices. It has no Git history, local research files, or build outputs.

```powershell
./scripts/Test-Source.ps1 -SourceArchive ./artifacts/MuckVR-source.zip
$cleanCheckout = 'C:/path/to/new/MuckVR'
Expand-Archive ./artifacts/MuckVR-source.zip -DestinationPath $cleanCheckout
git -C $cleanCheckout init -b main
git -C $cleanCheckout add .
git -C $cleanCheckout diff --cached --stat
```

Choose a new directory for `$cleanCheckout`. After review, create the initial commit with your own Git identity and run `./scripts/Test-Source.ps1 -CheckHistory` from the new checkout before pushing it.

## Create a release draft

1. Choose the SemVer version, update `Directory.Build.props` and the changelog as needed, and review the changes in a pull request.
2. After merging and testing, create and push your chosen `vMAJOR.MINOR.PATCH` tag. Use a suffix such as `-rc.1` for an opt-in prerelease. Build from a clean checkout of that tag.
3. Either upload the package and checksum to a draft in GitHub's Releases UI or authenticate the [GitHub CLI](https://cli.github.com/) with your account and use the script below. It verifies the local tag and asks GitHub to verify the remote tag. Your login needs permission to create releases in the repository.
4. Review the draft, notes, and attachments before publishing it yourself.

```powershell
./scripts/New-ReleaseDraft.ps1 -Tag v0.1.0-rc.1
```

The draft command performs the local game-dependent build and package checks before uploading. It does not create tags, change repository settings, merge pull requests, or publish the draft.
