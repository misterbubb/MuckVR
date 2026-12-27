# MuckVR

MuckVR is a VR mod for [Muck](https://store.steampowered.com/app/1625450/Muck/) that adds motion controls and physical interactions using SteamVR.

You can swing weapons, draw a bow, grab and throw items, eat food, build, and manage your inventory without having to mostly rely entirely on the original desktop controls.

## Requirements

- Muck (Steam version)
- Windows x64
- [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (Windows x64)
- A SteamVR-compatible headset and controllers

Start SteamVR before launching the game. If no headset is detected, MuckVR will use the normal desktop controls instead.

## Installation

1. Open Muck in your Steam library, select **Manage → Browse local files**.
2. Install BepInEx 5 into the game folder.
3. Download the latest [MuckVR release](https://github.com/misterbubb/MuckVR/releases).
4. Extract the ZIP into your Muck folder, keeping the included files and folders together.
5. Launch the game.

On the first launch, MuckVR will generate its config at `BepInEx/config/com.mrbub.muckvr.cfg`.

To disable VR, set `VREnabled = false` under `[General]` in the config.

To uninstall, remove:

- `BepInEx/plugins/MuckVR.dll`
- `BepInEx/plugins/MuckVR.IndexInput/`

Older versions may also have `BepInEx/patchers/MuckVR.Preload.dll`.

## Controls

Open **Settings → VR** from the main menu or pause menu to adjust your VR settings.

| Input | Action |
| --- | --- |
| Left stick | Move |
| Left stick click | Sprint |
| X | Open/close inventory |
| Y | Pause |
| Right stick | Turn |
| Right stick click | Open radial hotbar |
| A | Jump |
| B | Drop held item |
| Grips | Grab and interact with objects |
| Triggers | Use tools, draw bows, and confirm building |

Some controls can be changed through the VR settings.

### Gameplay

**Inventory:** Use Quick Select to switch between the backpack and radial hotbar. You can pull the backpack over your shoulder, grab items, and place them into your hotbar or back into storage.

**Melee:** Swing your weapon and physically hit enemies. You need to pull your weapon away between strikes.

**Bow:** Hold the bow in your left hand, reach over your shoulder for an arrow, then pull back the string with your right hand.

**Food:** Hold food up to your mouth to eat.

**Building:** Aim at a surface to position a building preview and use the trigger to place it.

**Valve Index:** Finger tracking is supported for empty hands, with fitted grips for held items.

### VR Settings

The VR settings include:

- Height and floor calibration
- Turning options
- Sprint modes, including arm swinging
- Avatar visibility
- Wrist HUD
- Graphics settings
- Desktop recording settings

You can also recalibrate your height at any time using **F4** while in a world.

## Multiplayer

MuckVR supports playing with both VR and desktop players through normal Steam lobbies.

Players running MuckVR can see shared avatar and equipment movements. Unmodded players can still join normally and see the standard game presentation.

For testing multiplayer features specific to MuckVR, make sure everyone is running the same version.

## Troubleshooting

If you run into problems, open an [issue on GitHub](https://github.com/misterbubb/MuckVR/issues) and include your `BepInEx/LogOutput.log`.

You can also check the [troubleshooting guide](docs/DIAGNOSTICS.md).

## Support

If you'd like to support my work and future mods, you can do so on Ko-fi. It's completely optional, but always appreciated!

[Ko-fi – mrbub](https://ko-fi.com/mrbub)

## Development

Interested in contributing? See:

- [Development guide](docs/DEVELOPMENT.md)
- [Contributing](CONTRIBUTING.md)
- [Changelog](CHANGELOG.md)

## Credits

- [misterbubb](https://github.com/misterbubb)
- [Ghostx10742](https://github.com/Ghostx10742)
- [Valve OpenVR](https://github.com/ValveSoftware/openvr)
- [BepInEx](https://github.com/BepInEx/BepInEx) and [HarmonyX](https://github.com/BepInEx/HarmonyX)
- Dani for creating Muck

MuckVR is licensed under the [MIT License](LICENSE). OpenVR bindings and native libraries are covered by their [own license](vendor/OpenVR/LICENSE).
