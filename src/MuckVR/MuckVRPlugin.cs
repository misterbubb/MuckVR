using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.IO;
using System.Reflection;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    internal enum VRAvatarView { FullBody, HandsOnly }
    internal enum VRSprintMode { Hold, Toggle, ArmSwing }
    internal enum VRDesktopView { EyeMirror, Stabilized, Recording }

    [BepInPlugin(PluginInfo.PLUGIN_GUID, PluginInfo.PLUGIN_NAME, PluginInfo.PLUGIN_VERSION)]
    public class MuckVRPlugin : BaseUnityPlugin
    {
#if DEBUG
        internal const bool DefaultDiagnostics = true;
        internal const string BuildConfiguration = "Debug";
#else
        internal const bool DefaultDiagnostics = false;
        internal const string BuildConfiguration = "Release";
#endif
        public static MuckVRPlugin Instance { get; private set; }
        // Core VR
        public static ConfigEntry<bool> VREnabled { get; private set; }
        public static ConfigEntry<float> WorldScale { get; private set; }
        public static ConfigEntry<bool> AutoWorldScale { get; private set; }
        public static ConfigEntry<float> StandingEyeHeight { get; private set; }
        public static ConfigEntry<float> EyeHeightOffset { get; private set; }
        public static ConfigEntry<bool> RoomScaleMovement { get; private set; }
        internal static ConfigEntry<VRSprintMode> SprintMode { get; private set; }
        internal static ConfigEntry<int> MoveStickDeadzone { get; private set; }
        internal static ConfigEntry<VRTurnMode> TurnMode { get; private set; }
        public static ConfigEntry<int> SnapTurnAngle { get; private set; }
        internal static ConfigEntry<int> SmoothTurnSpeed { get; private set; }
        internal static ConfigEntry<int> TurnStickDeadzone { get; private set; }
        internal static ConfigEntry<bool> InvertTurning { get; private set; }
        public static ConfigEntry<bool> LocalArmRig { get; private set; }
        internal static ConfigEntry<VRAvatarView> AvatarView { get; private set; }
        public static ConfigEntry<bool> MeleeTriggerAssist { get; private set; }
        public static ConfigEntry<int> MeleeImpactPulse { get; private set; }

        // Performance
        public static ConfigEntry<float> EyeRenderScale { get; private set; }
        public static ConfigEntry<int> EyeMSAA { get; private set; }
        internal static ConfigEntry<int> GrassDensity { get; private set; }
        internal static ConfigEntry<VRDesktopView> DesktopView { get; private set; }
        internal static ConfigEntry<int> DesktopFov { get; private set; }
        internal static ConfigEntry<int> DesktopRotationSmoothing { get; private set; }
        internal static ConfigEntry<int> DesktopPositionSmoothing { get; private set; }

        // UI
        public static ConfigEntry<bool> WristHUDEnabled { get; private set; }
        internal static ConfigEntry<int> WristHUDSize { get; private set; }
        internal static ConfigEntry<int> GameplayPanelDistance { get; private set; }
        internal static ConfigEntry<bool> HandheldBackpack { get; private set; }

        // Diagnostics
        public static ConfigEntry<bool> DebugMode { get; private set; }

        // Internal hardcoded values (removed from config to simplify)
        internal static float VRNearClip => 0.05f;
        internal static float LaserPitchDegrees => 35f;
        internal static float LaserWidth => 0.006f;
        internal static int RenderHolidayFrames => 15;
        internal static bool LoadFreezeEnabled => true;

        internal static string FullBodyBoneOverrides => "";
        internal static bool FullBodyAnchorHead => true;
        internal static float FullBodyHeadPushBack => 0.15f;
        internal static bool FullBodyTorsoPitch => false;
        internal static float FullBodyYawDeadzone => 0f;
        internal static string FullBodyPositionOffset => "0,0,0";

        public static BepInEx.Logging.ManualLogSource PluginLogger { get; private set; }

        private Harmony harmony;
        private GameObject vrRig;

        private void Awake()
        {
            Instance = this;
            PluginLogger = Logger;

            Logger.LogInfo($"MuckVR {PluginInfo.BuildVersion} ({BuildConfiguration})");

            VREnabled = Config.Bind("General", "VREnabled", true,
                "Use VR when SteamVR reports a connected headset at startup. Set false to always use desktop mode. Restart required.");

            WorldScale = Config.Bind("VR", "WorldScale", 1.0f,
                "Scale of the VR rig. Increase if world feels too big, decrease if too small. Applies live.");
            AutoWorldScale = Config.Bind("VR", "AutoWorldScale", true,
                "Match the game's standing eye height to your calibrated headset height. Stand upright and press F4 to recalibrate.");
            StandingEyeHeight = Config.Bind("VR", "StandingEyeHeight", 0f,
                "Calibrated standing headset height in metres. Zero measures the first valid gameplay pose.");
            EyeHeightOffset = Config.Bind("VR", "EyeHeightOffset", 0f,
                "Personal vertical adjustment in metres. Left D-pad up or down adjusts it in game.");
            RoomScaleMovement = Config.Bind("VR", "RoomScaleMovement", true,
                "Move the player capsule with physical horizontal headset movement.");
            SprintMode = Config.Bind("VR", "SprintMode", VRSprintMode.Hold,
                "Hold or toggle the left stick click, or swing both arms to sprint. Movement always comes from the left stick.");
            MoveStickDeadzone = Config.Bind("VR", "MoveStickDeadzone", 20,
                new ConfigDescription("Percentage of left-stick travel ignored around its center.",
                    new AcceptableValueRange<int>(5, 40)));
            TurnMode = Config.Bind("VR", "TurnMode", VRTurnMode.Snap,
                "Use snap turns, analog smooth turning, or turn physically with stick turning off.");
            SnapTurnAngle = Config.Bind("VR", "SnapTurnAngle", 45,
                new ConfigDescription("Degrees to turn for each right stick snap.",
                    new AcceptableValueRange<int>(15, 90)));
            SmoothTurnSpeed = Config.Bind("VR", "SmoothTurnSpeed", 90,
                new ConfigDescription("Degrees per second with the right stick fully tilted in smooth turn mode.",
                    new AcceptableValueRange<int>(30, 240)));
            TurnStickDeadzone = Config.Bind("VR", "TurnStickDeadzone", 20,
                new ConfigDescription("Percentage of right-stick travel ignored around its center in smooth turn mode.",
                    new AcceptableValueRange<int>(5, 40)));
            InvertTurning = Config.Bind("VR", "InvertTurning", false,
                "Reverse the direction of horizontal stick turning.");
            LocalArmRig = Config.Bind("VR", "LocalArmRig", true,
                "Drive the local avatar's original arms with the controller's SteamVR grip pose. Change before entering a world.");
            AvatarView = Config.Bind("VR", "AvatarView", VRAvatarView.FullBody,
                "Choose the local avatar view. Hands Only shows the tracked hands and held items. Applies immediately.");
            MeleeTriggerAssist = Config.Bind("Combat", "MeleeTriggerAssist", true,
                "Let slower physical strikes register while the right trigger is held. The weapon must enter the target.");
            MeleeImpactPulse = Config.Bind("Combat", "MeleeImpactPulse", 1500,
                new ConfigDescription("Maximum duration of the melee impact pulse in microseconds. Lighter hits use shorter pulses. Set to 0 to turn off melee vibration.",
                    new AcceptableValueRange<int>(0, 3000)));

            EyeRenderScale = Config.Bind("Performance", "EyeRenderScale", 1.0f,
                new ConfigDescription("Eye resolution multiplier relative to SteamVR's recommended target. Applies in VR.",
                    new AcceptableValueRange<float>(.5f, 2f)));
            EyeMSAA = Config.Bind("Performance", "EyeMSAA", 2,
                "Anti-aliasing samples (1, 2, 4, or 8)");
            GrassDensity = Config.Bind("Performance", "GrassDensity", 75,
                new ConfigDescription("Percent of the native grass sampling density per axis. Applies when entering a world.",
                    new AcceptableValueRange<int>(50, 100)));
            var legacySpectator = Config.Bind("Desktop Camera", "SpectatorView", false,
                "Legacy setting used to migrate the desktop view.");
            DesktopView = Config.Bind("Desktop Camera", "View",
                legacySpectator.Value ? VRDesktopView.Stabilized : VRDesktopView.EyeMirror,
                "Display an eye mirror, a stabilized eye crop, or an independent recording camera.");
            DesktopFov = Config.Bind("Desktop Camera", "VerticalFov", 50,
                new ConfigDescription("Vertical field of view in degrees. Stabilized mode is limited by the available eye image.",
                    new AcceptableValueRange<int>(VRDesktopFraming.MinFov, VRDesktopFraming.MaxFov)));
            DesktopRotationSmoothing = Config.Bind("Desktop Camera", "RotationSmoothingMs", 100,
                new ConfigDescription("Desktop rotation smoothing half-life in milliseconds. Zero follows immediately.",
                    new AcceptableValueRange<int>(0, VRDesktopFraming.MaxSmoothingMs)));
            DesktopPositionSmoothing = Config.Bind("Desktop Camera", "PositionSmoothingMs", 50,
                new ConfigDescription("Recording camera position smoothing half-life in milliseconds. Zero follows immediately.",
                    new AcceptableValueRange<int>(0, VRDesktopFraming.MaxSmoothingMs)));

            WristHUDEnabled = Config.Bind("UI", "WristHUDEnabled", true,
                "Turn your left wrist toward you and glance at it to show Muck's vitals, gold, and time.");
            WristHUDSize = Config.Bind("UI", "WristHUDSize", 100,
                new ConfigDescription("Wrist HUD size as a percentage of its standard size.",
                    new AcceptableValueRange<int>(VRWristHUD.MinSizePercent, VRWristHUD.MaxSizePercent)));
            GameplayPanelDistance = Config.Bind("UI", "GameplayPanelDistance", VRInGameUIManager.DefaultPanelDistanceCm,
                new ConfigDescription("Distance in centimeters to inventory, crafting, chest, trade, map, and respawn panels when they open.",
                    new AcceptableValueRange<int>(VRInGameUIManager.MinPanelDistanceCm, VRInGameUIManager.MaxPanelDistanceCm)));

            DebugMode = Config.Bind("Debug", "DebugMode", DefaultDiagnostics,
                "Enable session diagnostics and debug commands. Restart Muck after changing this.");

            MuckVR.Diagnostics.VRDiagConfig.Bind(Config);
            HandheldBackpack = Config.Bind("VR", "HandheldBackpack", true, "Use the handheld backpack instead of the radial menu for hotbar selection.");
            Config.SaveOnConfigSet = true;
            gameObject.AddComponent<VRWorldAvatars>();
            gameObject.AddComponent<VRPickupWorldSync>();
            gameObject.AddComponent<VRLobbyAvatars>();

            if (!VREnabled.Value)
            {
                Logger.LogInfo("Desktop mode selected by [General] VREnabled = false.");
                return;
            }

            EnsureOpenVRFiles();
            if (!TryOpenVR(out CVRSystem system))
                return;

            bool rigOwnsSession = false;
            try
            {
                MuckVR.Diagnostics.VRDiag.Initialize();
                harmony = new Harmony(PluginInfo.PLUGIN_GUID);
                harmony.PatchAll(typeof(MuckVRPlugin).Assembly);

                vrRig = new GameObject("VRManager");
                DontDestroyOnLoad(vrRig);
                vrRig.AddComponent<VRManager>().AttachOpenVR(system);
                rigOwnsSession = true;
                InitializeVR(vrRig);
                Logger.LogInfo($"Plugin {PluginInfo.PLUGIN_NAME} is loaded!");
            }
            catch (Exception exception)
            {
                Logger.LogError($"Starting the VR rig failed. Continuing in desktop mode. {exception}");
                StopVR();
                if (!rigOwnsSession)
                    OpenVR.Shutdown();
            }
        }

        private bool TryOpenVR(out CVRSystem system)
        {
            system = null;
            bool attached = false;
            try
            {
                if (!HasConnectedHeadset())
                    return false;

                var error = EVRInitError.None;
                system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);
                if (system == null || error != EVRInitError.None)
                {
                    Logger.LogWarning($"OpenVR initialization returned {error}. Continuing in desktop mode.");
                    return false;
                }

                if (!system.IsTrackedDeviceConnected(OpenVR.k_unTrackedDeviceIndex_Hmd))
                {
                    Logger.LogInfo("The headset disconnected during VR startup. Continuing in desktop mode.");
                    return false;
                }

                attached = OpenVR.Compositor != null;
                if (!attached)
                    Logger.LogWarning("OpenVR compositor is unavailable. Continuing in desktop mode.");
                return attached;
            }
            catch (Exception exception)
            {
                Logger.LogWarning($"OpenVR is unavailable. Continuing in desktop mode. {exception.Message}");
                return false;
            }
            finally
            {
                if (!attached && system != null)
                {
                    OpenVR.Shutdown();
                    system = null;
                }
            }
        }

        private bool HasConnectedHeadset()
        {
            // A background client can query the running runtime without starting SteamVR.
            // Driver presence alone can report a headset even when it is disconnected.
            var error = EVRInitError.None;
            CVRSystem probe = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
            if (probe == null)
            {
                Logger.LogInfo($"SteamVR background check returned {error}. Starting in desktop mode.");
                return false;
            }

            try
            {
                if (probe.IsTrackedDeviceConnected(OpenVR.k_unTrackedDeviceIndex_Hmd))
                    return true;

                Logger.LogInfo("SteamVR reports no connected headset. Starting in desktop mode.");
                return false;
            }
            finally
            {
                OpenVR.Shutdown();
            }
        }

        /// <summary>
        /// Ensures openvr_api.dll is installed in the correct location
        /// </summary>
        private void EnsureOpenVRFiles()
        {
            try
            {
                string gameRoot = Paths.GameRootPath;
                string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

                // Target location for native OpenVR DLL
                string nativePlugins = Path.Combine(gameRoot, "Muck_Data", "Plugins");
                string flatLocation = Path.Combine(nativePlugins, "openvr_api.dll");
                string targetDir = Path.Combine(nativePlugins, "x86_64");
                string targetDll = Path.Combine(targetDir, "openvr_api.dll");

                // Older MuckVR installs use the unqualified Unity Plugins folder.
                string installedLocation = File.Exists(targetDll) ? targetDll : flatLocation;
                if (File.Exists(installedLocation))
                {
                    Logger.LogInfo($"[MuckVR] openvr_api.dll already installed at {installedLocation}");
                    return;
                }

                // Source locations to check (in order of preference)
                string[] sourceLocations = new[]
                {
                    // From the patcher's directory
                    Path.Combine(gameRoot, "BepInEx", "patchers", "openvr_api.dll"),
                    Path.Combine(gameRoot, "BepInEx", "patchers", "MuckVR", "openvr_api.dll"),
                    // From BepInEx root
                    Path.Combine(gameRoot, "BepInEx", "openvr_api.dll"),
                    // From game root
                    Path.Combine(gameRoot, "openvr_api.dll"),
                    // From the plugin's directory
                    Path.Combine(pluginDir ?? Paths.PluginPath, "openvr_api.dll"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                        "Steam", "steamapps", "common", "SteamVR", "bin", "win64", "openvr_api.dll"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "Steam", "steamapps", "common", "SteamVR", "bin", "win64", "openvr_api.dll")
                };

                // Try to find and copy from source
                foreach (string source in sourceLocations)
                {
                    if (File.Exists(source))
                    {
                        try
                        {
                            // Ensure target directory exists
                            Directory.CreateDirectory(targetDir);

                            // Copy the file
                            File.Copy(source, targetDll, true);
                            Logger.LogInfo($"[MuckVR] Copied openvr_api.dll from {source} to {targetDll}");
                            return;
                        }
                        catch (Exception ex)
                        {
                            Logger.LogWarning($"[MuckVR] Failed to copy from {source}: {ex.Message}");
                        }
                    }
                }

                // If we get here, we couldn't find openvr_api.dll anywhere
                Logger.LogWarning("[MuckVR] openvr_api.dll not found in any source location.");
                Logger.LogWarning("[MuckVR] Please ensure openvr_api.dll is in one of these locations:");
                foreach (string source in sourceLocations)
                {
                    Logger.LogWarning($"  - {source}");
                }
                Logger.LogWarning("[MuckVR] You can get openvr_api.dll from SteamVR or the OpenVR SDK.");
            }
            catch (Exception ex)
            {
                Logger.LogError($"[MuckVR] Error ensuring OpenVR files: {ex.Message}");
            }
        }

        private void InitializeVR(GameObject vrManagerObj)
        {
            Logger.LogInfo("Initializing VR...");
            vrManagerObj.AddComponent<VRInputManager>();
            vrManagerObj.AddComponent<VRUIManager>();            // Menu/lobby canvas conversion + head-relative placement
            vrManagerObj.AddComponent<VRInputModuleBootstrap>(); // Attaches VRPointerInputModule to each scene's EventSystem
            vrManagerObj.AddComponent<VRKeyboard>();
            vrManagerObj.AddComponent<VRCalibration>();
            vrManagerObj.AddComponent<VRInGameUIManager>();      // Yaw-only head-follow for in-game HUD
            vrManagerObj.AddComponent<VRNativeHud>();            // Context hints through the authored HUD
            vrManagerObj.AddComponent<VRInventoryManager>();     // Inventory cursor follows the controller laser
            vrManagerObj.AddComponent<VRBackpack>();             // Handheld inventory shortcuts
            vrManagerObj.AddComponent<VRBuildPlacement>();
            vrManagerObj.AddComponent<VRRadialMenu>();           // Radial menu for hotbar item selection
            vrManagerObj.AddComponent<VRCursorFollower>();       // CursorSprite + ItemInfo follow laser
            vrManagerObj.AddComponent<VRWristHUD>();             // Glanceable vitals and survival stats
            vrManagerObj.AddComponent<VRHideLocalBody>();        // Safety net: hide any local player mesh (Muck's local prefab has none)
            vrManagerObj.AddComponent<VRBodyController>();       // Local avatar view and arm IK
            vrManagerObj.AddComponent<VRBowController>();        // Left-hand bow and physical string draw
            vrManagerObj.AddComponent<VRPhysicalPickup>();       // Hand and distance pickup with native inventory stowing
            vrManagerObj.AddComponent<VREquippedFood>();          // Native hotbar eating from a physical gesture
            vrManagerObj.AddComponent<VRMeleeCombatDriver>();     // Collects held-mesh contacts during Muck's melee animation window

            if (DebugMode.Value)
            {
                vrManagerObj.AddComponent<MuckVR.Diagnostics.VRDiagCommands>();
                vrManagerObj.AddComponent<MuckVR.Diagnostics.PerfMonitor>();
                vrManagerObj.AddComponent<MuckVR.Diagnostics.SceneDiag>();
                vrManagerObj.AddComponent<MuckVR.Diagnostics.InputDiag>();
                vrManagerObj.AddComponent<MuckVR.Diagnostics.PointerDiag>();
                vrManagerObj.AddComponent<MuckVR.Diagnostics.GameStateDiag>();
#if DEBUG
                vrManagerObj.AddComponent<MuckVR.Diagnostics.VRHandMotionDebug>();
#endif
            }

            Logger.LogInfo("VR Initialized");
        }

        private void StopVR()
        {
            if (vrRig != null)
            {
                vrRig.SetActive(false);
                Destroy(vrRig);
                vrRig = null;
            }
            MuckVR.Diagnostics.VRDiag.Shutdown();
            harmony?.UnpatchSelf();
            harmony = null;
        }

        private void OnDestroy()
        {
            if (vrRig != null || harmony != null)
                StopVR();
            if (Instance == this)
                Instance = null;
        }

        public static void Log(string message)
        {
            MuckVR.Diagnostics.VRDiag.Verbose(MuckVR.Diagnostics.DiagCat.Core, message);
        }
    }
}
