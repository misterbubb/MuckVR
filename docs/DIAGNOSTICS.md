# Logging and troubleshooting

Start with `BepInEx/LogOutput.log` in the Muck installation. Release builds keep startup messages, warnings, and errors there. Debug builds enable detailed session diagnostics and the developer tools by default. Existing settings are retained when you switch builds.

For a single detailed reproduction in a Release build, close Muck and set these values in `BepInEx/config/com.mrbub.muckvr.cfg`.

```ini
[Debug]
DebugMode = true

[Diagnostics]
LogToFile = true
```

Restart Muck, reproduce the problem, and exit. Attach the relevant `MuckVR_Session_*.log` from `BepInEx/MuckVR_Logs/`. Set `DebugMode = false` again when you finish. Leave `TraceLogging` off unless a maintainer needs frame-by-frame input events.

When diagnostics are enabled, **F6** dumps the rig, UI, and scene. **F7**, **F8**, and **F9** focus on UI, scene, and rig respectively. To run diagnostics from the desktop while wearing the headset, set `CommandFileEnabled = true` and enter `help` in `BepInEx/MuckVR_Logs/command.txt`.

- If Muck starts on desktop, check that SteamVR was already running and that the headset was connected. Check `LogOutput.log` for OpenVR startup errors.
- If Index finger input is unavailable, verify that `MuckVR.IndexInput` is installed next to `MuckVR.dll` with its three manifest files.
- If desktop recording falls back to Stabilized, include the `RecordingCamera_*.log` from the log folder. A file named `RecordingCamera.active.log` can contain the last checkpoint after an interruption.
- Before sharing logs, review them for names, machine paths, Steam identifiers, or other information you want to keep private.
