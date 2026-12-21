# Contributing

Open an issue before starting a major gameplay, multiplayer, or architecture change. For smaller fixes, describe the problem and the intended behavior in the pull request.

Use a branch and keep related changes together. Match the surrounding C# style and follow [the editor settings](.editorconfig). Keep Muck-specific Harmony patches near the feature they adapt. Leave vendored OpenVR code untouched unless the change requires an SDK or interop update.

Build both configurations against your local Muck installation when your changes touch runtime code. Use the manual checks in [development and releases](docs/DEVELOPMENT.md) for gameplay, render, and multiplayer changes. Report what you verified and which parts still need a headset or a lobby.

Keep Muck assets, decompiled game code, dependency binaries, generated builds, logs, private config, and credentials out of Git. Update the Unreleased section of the [changelog](CHANGELOG.md) for meaningful player-facing changes.

The maintainer decides version bumps, pull request merges, and release publishing.
