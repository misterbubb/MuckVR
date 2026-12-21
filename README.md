# MuckVR

MuckVR brings SteamVR motion controls to [Muck](https://store.steampowered.com/app/1625450/Muck/). It adds physical melee, bow draw, grabbing, throwing, eating, and building alongside the game's original inventory and crafting screens.

## Compatibility

- Windows x64, Muck on Steam, and [BepInEx 5 for Windows x64](https://github.com/BepInEx/BepInEx/releases).
- A SteamVR-compatible headset and controllers for VR. Start SteamVR and connect the headset before opening Muck. MuckVR checks for a headset on startup and otherwise uses the game's desktop controls.
- Steam lobbies support a mix of VR and desktop players. Players with MuckVR can see shared avatar and equipment motion, including when playing on desktop. Unmodded players can join through Muck's normal lobby and see its stock presentation. Use matching MuckVR builds when testing mod-specific multiplayer features.

## Installation

1. In Steam, open Muck's **Manage → Browse local files**. Install the Windows x64 build of BepInEx 5 in that folder.
2. Download the [MuckVR release ZIP](https://github.com/misterbubb/MuckVR/releases) and extract it over the Muck folder. The archive contains the plugin, the Index input helper, and the OpenVR library. Keep the helper folder alongside `MuckVR.dll`.
3. Start SteamVR and launch Muck normally. BepInEx creates `BepInEx/config/com.mrbub.muckvr.cfg` on the first launch.

To force desktop mode, set `VREnabled = false` under `[General]` while Muck is closed. To uninstall MuckVR, close Muck and remove `BepInEx/plugins/MuckVR.dll` and `BepInEx/plugins/MuckVR.IndexInput/`. Older installations may also contain `BepInEx/patchers/MuckVR.Preload.dll`.

## Playing in VR

Open **Settings → VR** from the title or pause screen. Use **Stand Upright and Measure Height** to calibrate your floor height and automatic world scale. The same measurement is available with **F4** in a world. The tab also includes turn settings, sprint mode, avatar visibility, wrist HUD, and graphics settings.

| Input | Action |
| --- | --- |
| Left stick | Move with headset heading. Click to sprint in Hold or Toggle mode. In Arm Swing mode, pump both arms while moving. |
| Left primary button (X) | Open or close inventory. Hold for the backpack shortcut in Backpack mode. |
| Left secondary button (Y) | Pause or resume. |
| Right stick | Turn. Click and hold for the radial hotbar in Radial Menu mode. |
| Right primary button (A) | Jump. |
| Right secondary button (B) | Drop an item. |
| Grips | Interact with an object, grab an item, or support a tool with the other hand. |
| Triggers | Confirm placement, operate the bow, or assist a melee strike. The left trigger can split stacks in the inventory. |

**Quick Select** switches between the backpack and radial menu. Grip over either shoulder to pull out the backpack. Take an item with your free hand. Bring it back to the highlighted clip or stow it at your shoulder to return it to its previous hotbar slot. Releasing an item away from a stow target drops it.

- **Melee** — Make contact with the tool head or blade and pull clear between strikes. Fast follow-ups still hit immediately and use the damage recovered since the previous impact.
- **Bow** — Hold the bow in your left hand. Hold the right trigger at your shoulder to take an arrow, nock it, draw, and release.
- **Food and building** — Bring food to your mouth while holding it. Aim a buildable at a surface and confirm the preview with the trigger.
- **Valve Index** — Individual empty-hand fingers follow SteamVR curls. Held items use fitted grips. Other supported controllers use their available trigger, grip, and touch inputs.

**Recording** is available under **Settings → VR → Desktop**. Adjust the desktop field of view and smoothing to suit your recordings.

## Troubleshooting

If something goes wrong, [open an issue](https://github.com/misterbubb/MuckVR/issues) and attach `BepInEx/LogOutput.log`. See [troubleshooting](docs/DIAGNOSTICS.md) for more help.

## 💜 Support My Work

If you enjoy my mods and would like to support future development, consider supporting me on Ko-fi!

Donations are completely optional but greatly appreciated. Your support helps me continue creating, maintaining, and improving free mods for the community.

☕ [**Support me on Ko-fi**](https://ko-fi.com/mrbub)

## For contributors

Build instructions are in [Development](docs/DEVELOPMENT.md). See [CONTRIBUTING.md](CONTRIBUTING.md) to get started and the [changelog](CHANGELOG.md) for release notes.

## Credits and license

- MuckVR contributors, including [misterbubb](https://github.com/misterbubb) and [Ghostx10742](https://github.com/Ghostx10742)
- Valve Corporation for [OpenVR](https://github.com/ValveSoftware/openvr)
- The BepInEx team for [BepInEx](https://github.com/BepInEx/BepInEx) and [HarmonyX](https://github.com/BepInEx/HarmonyX)
- Dani for Muck

MuckVR is distributed under the [MIT License](LICENSE). Valve's OpenVR bindings and native library have their [own license](vendor/OpenVR/LICENSE). This is a community mod for Muck.
