namespace MuckVR
{
    /// <summary>
    /// Central mapping of VR controls to user-friendly prompt strings.
    /// Used by InteractionPromptPatches to show correct button prompts in-game.
    /// </summary>
    public static class VRControlPrompts
    {
        // Input action to VR control mappings
        public static string Interact => "Right Grip";
        public static string LeftGrip => "Left Grip";
        public static string Use => "Right Trigger";           // Use, attack, and UI selection
        public static string Place => "Left Trigger";          // Confirm the building preview
        public static string Rotate => $"{RightAxis} Up/Down";
        public static string Hotbar => $"{RightAxis} Click";
        public static string Jump => "A Button";
        public static string Sprint => MuckVRPlugin.SprintMode?.Value == VRSprintMode.ArmSwing
            ? "Swing Both Arms" : $"Left {Stick(true)} Click";
        public static string Inventory => "X Button";           // Tab -> X Button (left controller)
        public static string Crouch => "Lower your headset";    // Visual crouch
        public static string Menu => "Y Button";                // Esc -> Y Button (left controller)
        public static string DropItem => "B Button";            // Q -> B Button (right controller)
        public static string Map => "Map in the pause menu";
        internal static string LeftAxis => $"Left {Stick(true)}";
        internal static string RightAxis => $"Right {Stick(false)}";

        private static string Stick(bool left) => VRInputManager.Instance?.UsesTrackpad(left) == true ? "Trackpad" : "Stick";

        internal static string Grip(bool left) => left ? LeftGrip : Interact;

        internal static string PickupHint(string name, bool left, bool distance) =>
            $"{name}\n<size=50%>{Grip(left)} to {(distance ? "pull" : "grab")}</size>";

        internal static string CarryHint(bool left, bool shoulderReady) => shoulderReady
            ? $"Release {Grip(left)} to stow"
            : $"{(left ? "Left" : "Right")} shoulder to stow\nRelease {Grip(left)} to drop";

        internal static string TutorialText(string authored, bool manualPickup)
        {
            switch (authored)
            {
                case "Find and pick up a rock":
                    return manualPickup ? "Grip a rock, then release at that shoulder" : $"Pick up a rock with [{Interact}]";
                case "Put rock on hotbar":
                    return $"Use [{Use}] to put rock on hotbar";
                case "Slap a tree":
                    return MuckVRPlugin.HandheldBackpack?.Value == true
                        ? $"Hold [X] and grip the rock, then hit a tree"
                        : $"Hold [{Hotbar}] to select rock, then hit a tree";
                case "Open inventory and craft a workbench":
                    return $"Open inventory [X] and craft with [{Use}]";
                case "Place the workbench with [m2]":
                    return $"Aim the workbench with your right hand, then press [{Place}]";
                default:
                    return authored?.Replace("[inv]", "[X]").Replace("[m2]", $"[{Place}]");
            }
        }

        /// <summary>
        /// Get the VR control prompt for a specific action type.
        /// </summary>
        public static string GetPrompt(string action)
        {
            switch (action?.ToLowerInvariant())
            {
                case "interact":
                case "pickup":
                case "use":         // Context: "use" for interacting with things
                case "open":
                case "close":
                case "take":
                    return Interact;

                case "attack":
                case "craft":
                case "eat":
                    return Use;

                case "place":
                case "build":
                    return Place;

                case "jump":
                    return Jump;

                case "sprint":
                case "run":
                    return Sprint;

                case "inventory":
                    return Inventory;

                case "crouch":
                    return Crouch;

                case "menu":
                case "pause":
                    return Menu;

                case "drop":
                    return DropItem;

                case "map":
                    return Map;

                default:
                    return Interact; // Default to interact for unknown actions
            }
        }

        /// <summary>
        /// Formats a prompt string ready for display.
        /// Example: FormatPrompt("pickup") -> "Press Right Grip to pickup"
        /// </summary>
        public static string FormatPrompt(string action)
        {
            string control = GetPrompt(action);
            if (MuckVRPlugin.SprintMode?.Value == VRSprintMode.ArmSwing &&
                (action?.ToLowerInvariant() == "sprint" || action?.ToLowerInvariant() == "run"))
                return $"{control} to {action}";
            return $"Press {control} to {action}";
        }
    }
}
