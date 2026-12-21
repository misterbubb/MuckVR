using HarmonyLib;
using UnityEngine;
using Valve.VR;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// VR input controller for Quest 3.
    /// Left stick: Move/Strafe | Left stick click: Sprint | X: Inventory | Y: Pause | Left trigger: Build
    /// Right stick: Turn, rotate building and open hotbar | A: Jump | B: Drop | Right trigger: Use/Attack | Right grip: Interact
    /// </summary>
    public static class VRMovementController
    {
        private static VRTurnInput turnInput;
        private static PlayerInput turnOwner;
        private static int turnDevice = -1;
        private static VRTurnMode lastTurnMode;

        private static bool lastInventoryButton = false;
        private static bool lastDropButton = false;
        private static bool lastPauseButton = false;
        private static bool lastJumpButton;
        private static bool lastInteractButton;
        private static bool lastBuildButton;
        private static bool lastRightTrigger;
        private static bool useNeedsRelease;
        private static PlayerInput sprintOwner;
        private static int sprintDevice = -1;
        private static int sprintRightDevice = -1;
        private static VRSprintMode lastSprintMode;
        private static bool sprintReady;
        private static bool sprintToggled;
        private static bool armSprintExhausted;
        private static VRArmSwingSprint armSprint;
        private static float nextArmSprintTrace;
        private static readonly System.Action<UseInventory> stopItemUse =
            AccessTools.MethodDelegate<System.Action<UseInventory>>(AccessTools.Method(typeof(UseInventory), "StopUse"));

        private static System.Reflection.PropertyInfo xProperty;
        private static System.Reflection.PropertyInfo yProperty;
        private static System.Reflection.PropertyInfo jumpingProperty;
        private static System.Reflection.PropertyInfo sprintingProperty;
        private static System.Reflection.PropertyInfo crouchingProperty;
        private static bool reflectionCached = false;

        public static void HandleVRInput(PlayerInput playerInput)
        {
            VRInputManager input = VRInputManager.Instance;
            PlayerMovement player = PlayerMovement.Instance;
            OtherInput menus = OtherInput.Instance;
            if (input == null || player == null || menus == null)
            {
                StopInput(playerInput);
                return;
            }

            bool panelChanged = false;
            bool pauseButton = input.GetButtonDown(EVRButtonId.k_EButton_ApplicationMenu, true);
            bool pausePressed = pauseButton && !lastPauseButton;
            lastPauseButton = pauseButton;
            bool pauseOpen = menus.pauseUi != null && menus.pauseUi.activeInHierarchy;
            if (pausePressed && (VRKeyboard.Cancel() || VRWorldMap.CloseMap() ||
                VRSettingsIntegration.TryReturnFromPauseSettings(menus) || Patches.VRTraderPatches.TryClose()))
            {
                panelChanged = true;
            }
            else if (pausePressed && (pauseOpen || CanUseWorld(playerInput, player, allowBackpack: true)))
            {
                HandlePauseMenu();
                panelChanged = true;
            }

            bool inventoryButton = input.GetButtonDown(EVRButtonId.k_EButton_A, true);
            bool inventoryAvailable = !panelChanged && !menus.paused && !VRKeyboard.BlocksInput &&
                InventoryUI.Instance != null && Map.Instance?.active != true && CanDrivePlayer(playerInput, player);
            bool nativeInventoryPress = inventoryButton && !lastInventoryButton && inventoryAvailable;
            lastInventoryButton = inventoryButton;
            if (VRBackpack.InventoryPressed(input, inventoryAvailable, nativeInventoryPress,
                inventoryAvailable && CanUseWorld(playerInput, player, allowBackpack: true)))
            {
                if (!Patches.VRTraderPatches.TryClose())
                    menus.ToggleInventory(OtherInput.CraftingState.Inventory);
                panelChanged = true;
            }

            VRBackpack.ReadShoulderGrip(input, !panelChanged && CanUseWorld(playerInput, player, allowBackpack: true));
            bool worldActions = !panelChanged && CanUseWorld(playerInput, player);
            bool jump = input.GetButtonDown(EVRButtonId.k_EButton_A, false);
            bool interact = input.RightGripPressed;
            bool build = input.LeftTriggerPressed;
            bool rightTrigger = input.RightTriggerPressed;
            bool drop = input.GetButtonDown(EVRButtonId.k_EButton_ApplicationMenu, false);
            bool jumpPressed = jump && !lastJumpButton;
            bool interactPressed = interact && !lastInteractButton;
            bool buildPressed = build && !lastBuildButton;
            bool rightTriggerPressed = rightTrigger && !lastRightTrigger;
            bool dropPressed = drop && !lastDropButton;
            lastJumpButton = jump;
            lastInteractButton = interact;
            lastBuildButton = build;
            lastRightTrigger = rightTrigger;
            lastDropButton = drop;

            bool wasCarryingLeft = VRPhysicalPickup.IsHoldingLeft;
            VRBodyController body = VRBodyController.Instance;
            body?.ReadSupportGrip(worldActions);
            bool pickupUsedGrip = VRPhysicalPickup.ReadInput(worldActions);
            useNeedsRelease = input.RightTriggerPressed && (useNeedsRelease || !worldActions);
            bool keepBackpackGrip = !panelChanged && CanKeepBackpackGrip(playerInput, player);
            if (CanLocomote(playerInput, player))
            {
                if (worldActions)
                    HandleRightStick(input, playerInput);
                else
                    ResetWorldControls(keepBackpackGrip);

                Vector2 move = ApplyStickDeadzone(input.LeftTouchpad);
                bool sprinting = ReadSprint(input, playerInput, move, worldActions, Time.unscaledDeltaTime);
                bool jumping = worldActions && jump && (jumpPressed || player.jumping);
                SetPlayerInputProperties(playerInput, move.x, move.y, jumping, sprinting, false);
                player.SetInput(move, false, jumping, sprinting);
            }
            else
                StopInput(playerInput, keepBackpackGrip);

            if (!worldActions)
            {
                CancelItemUse();
                return;
            }

            if (jumpPressed)
                player.Jump();
            Interactable target = interactPressed && !pickupUsedGrip
                ? DetectInteractables.Instance?.currentInteractable : null;
            bool gripFree = !pickupUsedGrip && body?.IsSupportingItem(false) != true && !VRHotbarGrip.OwnsGrip(false);
            bool interactUsedGrip = gripFree && Patches.VRInteractionPatches.CanInteractDirectly(target);
            if (interactUsedGrip)
                target.Interact();
            bool grabbedBow = VRBowController.HasGrabbedBow;
            if (grabbedBow)
                VRHotbarGrip.Reset();
            else
                VRHotbarGrip.Read(input, gripFree && !interactUsedGrip && !VRBowController.RightHandHasArrow && !VRHotbarGrip.IsHolding);

            if (!useNeedsRelease && !VRPhysicalPickup.GrabbedFoodBiting && !VRPhysicalPickup.IsHoldingRight)
                HandleFallbackBowInput();

            if (!input.RightTriggerPressed && !VREquippedFood.IsBiting && !IsAnimationPlaying("Eat"))
                UseInventory.Instance?.UseButtonUp();

            if (buildPressed || rightTriggerPressed)
                VRBuildPlacement.QueuePlacement(buildPressed, rightTriggerPressed, wasCarryingLeft || VRPhysicalPickup.IsHoldingLeft);
            if (dropPressed && !grabbedBow)
                VRHotbarGrip.DropActive();
        }

        internal static bool CanDrivePlayer(PlayerInput input, PlayerMovement movement)
        {
            return input != null && input.active && movement != null && !movement.dead &&
                GameManager.state == GameManager.GameState.Playing && !VRLoadFreeze.Active &&
                VRManager.Instance != null && VRManager.Instance.HeadTracked && Time.timeScale > 0f;
        }

        internal static bool CanLocomote(PlayerInput input, PlayerMovement movement) =>
            CanDrivePlayer(input, movement) && OtherInput.Instance?.paused == false &&
            !VRKeyboard.BlocksInput && !VRInGameUIManager.HasModalPanel();

        internal static bool CanUseWorld(PlayerInput input, PlayerMovement movement, bool allowBackpack = false) =>
            CanLocomote(input, movement) && !VRInGameUIManager.HasOpenPanel() && VRRadialMenu.Instance?.BlocksWorldInput != true &&
            (allowBackpack || !VRBackpack.BlocksWorldInput);

        internal static bool CanKeepBackpackGrip(PlayerInput input, PlayerMovement player) =>
            VRBackpack.BlocksWorldInput && CanUseWorld(input, player, allowBackpack: true);

        private static bool ReadSprint(VRInputManager input, PlayerInput playerInput, Vector2 move,
            bool worldActions, float deltaTime)
        {
            const EVRButtonId button = EVRButtonId.k_EButton_SteamVR_Touchpad;
            VRSprintMode mode = MuckVRPlugin.SprintMode?.Value ?? VRSprintMode.Hold;
            if (mode == VRSprintMode.Hold)
            {
                ResetSprint();
                return input.GetButtonDown(button, true);
            }

            VRManager rig = VRManager.Instance;
            int device = rig.LeftDeviceIndex;
            int rightDevice = mode == VRSprintMode.ArmSwing ? rig.RightDeviceIndex : -1;
            if (sprintOwner != playerInput || sprintDevice != device || sprintRightDevice != rightDevice || lastSprintMode != mode)
            {
                ResetSprint();
                sprintOwner = playerInput;
                sprintDevice = device;
                sprintRightDevice = rightDevice;
                lastSprintMode = mode;
            }

            if (mode == VRSprintMode.ArmSwing)
                return ReadArmSprint(rig, worldActions, move != Vector2.zero, deltaTime);

            if (!rig.LeftControllerTracked || !input.TryGetButtonState(button, true, device, out bool pressed))
            {
                ResetSprint();
                return false;
            }

            // Arm on a real release so a held click cannot relatch sprint after a menu or tracking gap.
            if (PlayerStatus.Instance?.CanRun() != true)
                sprintToggled = false;
            else if (pressed && sprintReady)
                sprintToggled = !sprintToggled;
            sprintReady = !pressed;
            return sprintToggled;
        }

        private static bool ReadArmSprint(VRManager rig, bool worldActions, bool moving, float deltaTime)
        {
            VRBodyController body = VRBodyController.Instance;
            if (!worldActions)
                return SuspendArmSprint("Gameplay panel open");
            if (!rig.HeadTracked || !rig.LeftControllerTracked || !rig.RightControllerTracked ||
                rig.LeftController == null || rig.RightController == null)
                return SuspendArmSprint("Headset or controller tracking unavailable");
            if (VRBowController.RightHandHasArrow)
                return SuspendArmSprint("Bow arrow in use");
            if (VREquippedFood.IsBiting || VRPhysicalPickup.GrabbedFoodBiting)
                return SuspendArmSprint("Eating");
            if ((VRPhysicalPickup.IsHoldingLeft && VRPhysicalPickup.IsHoldingRight) ||
                body?.IsSupportingItem(true) == true || body?.IsSupportingItem(false) == true)
                return SuspendArmSprint("Both hands in use");

            Vector3 forward = VRCameraController.HeadPlanarForward(rig.HMD.localRotation).normalized;
            bool pumping = armSprint.Read(forward, rig.HMD.localPosition,
                rig.LeftController.localPosition, rig.RightController.localPosition, deltaTime);
            if (!pumping || !moving)
                armSprintExhausted = false;
            else if (PlayerStatus.Instance?.CanRun() != true)
                armSprintExhausted = true;
            TraceArmSprint(!pumping ? "Waiting for arm motion" :
                !moving ? "Arm motion ready, stick centered" :
                armSprintExhausted ? "Waiting for stamina or fresh input" : "Sprint requested");
            return moving && pumping && !armSprintExhausted;
        }

        private static bool SuspendArmSprint(string reason)
        {
            TraceArmSprint(reason);
            armSprint = default;
            armSprintExhausted = false;
            return false;
        }

        private static void TraceArmSprint(string reason)
        {
            if (MuckVRPlugin.DebugMode?.Value != true || Time.unscaledTime < nextArmSprintTrace)
                return;
            nextArmSprintTrace = Time.unscaledTime + 3f;
            VRDiag.Info(DiagCat.Input, $"[VR Arm Swing] {reason}. " +
                $"Hand speed ratios L={armSprint.LeftRatio:0.00}, R={armSprint.RightRatio:0.00}, mean={armSprint.Ratio:0.00}.");
        }

        internal static void ResetSprint()
        {
            sprintOwner = null;
            sprintDevice = -1;
            sprintRightDevice = -1;
            sprintReady = false;
            sprintToggled = false;
            armSprint = default;
            armSprintExhausted = false;
        }

        internal static void ResetControls(bool keepHotbarGrip = false)
        {
            ResetSprint();
            ResetWorldControls(keepHotbarGrip);
        }

        private static void ResetWorldControls(bool keepHotbarGrip)
        {
            if (!keepHotbarGrip)
                VRHotbarGrip.Reset();
            turnInput = default;
            turnOwner = null;
            turnDevice = -1;
        }

        private static Vector2 ApplyStickDeadzone(Vector2 stick)
        {
            float magnitude = stick.magnitude;
            float deadzone = (MuckVRPlugin.MoveStickDeadzone?.Value ?? 20) * .01f;
            if (magnitude <= deadzone)
                return Vector2.zero;
            return stick / magnitude * Mathf.InverseLerp(deadzone, 1f, magnitude);
        }

        /// <summary>
        /// Sends the fallback bow input to the stock item-use path.
        /// </summary>
        private static void HandleFallbackBowInput()
        {
            if (UseInventory.Instance == null || Hotbar.Instance?.currentItem == null)
                return;

            if (VRPointerInputModule.PointerOverUI)
                return;

            InventoryItem item = Hotbar.Instance.currentItem;
            bool triggerPressed = VRInputManager.Instance.RightTriggerPressed;
            if (triggerPressed && item.type == InventoryItem.ItemType.Bow && !VRBowController.OwnsBowInput(item))
                UseInventory.Instance.Use();
        }

        private static void HandlePauseMenu()
        {
            if (OtherInput.Instance != null)
            {
                bool isPauseUIActive = OtherInput.Instance.pauseUi != null && OtherInput.Instance.pauseUi.activeSelf;

                if (isPauseUIActive)
                    OtherInput.Instance.Unpause();
                else
                    OtherInput.Instance.Pause();

                VRDiag.Info(DiagCat.Input, $"[VR Input] Pause menu: {!isPauseUIActive}");
            }
        }

        private static void CacheReflection()
        {
            if (reflectionCached) return;

            var playerInputType = typeof(PlayerInput);
            xProperty = playerInputType.GetProperty("x");
            yProperty = playerInputType.GetProperty("y");
            jumpingProperty = playerInputType.GetProperty("jumping");
            sprintingProperty = playerInputType.GetProperty("sprinting");
            crouchingProperty = playerInputType.GetProperty("crouching");

            reflectionCached = true;
        }

        private static void SetPlayerInputProperties(PlayerInput playerInput, float x, float y, bool jumping, bool sprinting, bool crouching)
        {
            CacheReflection();

            xProperty?.SetValue(playerInput, x);
            yProperty?.SetValue(playerInput, y);
            jumpingProperty?.SetValue(playerInput, jumping);
            sprintingProperty?.SetValue(playerInput, sprinting);
            crouchingProperty?.SetValue(playerInput, crouching);
        }

        private static void HandleRightStick(VRInputManager input, PlayerInput playerInput)
        {
            VRManager rig = VRManager.Instance;
            int device = rig.RightDeviceIndex;
            if (!rig.RightControllerTracked || !input.TryGetStick(false, device, out Vector2 stick))
            {
                turnInput = default;
                turnDevice = -1;
                return;
            }

            VRTurnMode mode = MuckVRPlugin.TurnMode.Value;
            if (turnOwner != playerInput || turnDevice != device || lastTurnMode != mode)
            {
                turnInput = default;
                turnOwner = playerInput;
                turnDevice = device;
                lastTurnMode = mode;
            }

            float deadzone = mode == VRTurnMode.Smooth ? MuckVRPlugin.TurnStickDeadzone.Value * .01f : .2f;
            float degrees = turnInput.Read(stick, mode, deadzone, MuckVRPlugin.SnapTurnAngle.Value,
                MuckVRPlugin.SmoothTurnSpeed.Value, MuckVRPlugin.InvertTurning.Value, Time.unscaledDeltaTime,
                out int buildRotation);
            if (buildRotation != 0 && VRBuildPlacement.HasBuildable)
                BuildManager.Instance?.RotateBuild(buildRotation);
            if (degrees == 0f)
                return;
            if (mode == VRTurnMode.Smooth)
                VRCameraController.SmoothTurn(degrees);
            else
                VRCameraController.SnapTurn(degrees);
        }

        internal static void StopInput(PlayerInput input, bool keepHotbarGrip = false)
        {
            ResetControls(keepHotbarGrip);
            if (input != null)
                SetPlayerInputProperties(input, 0f, 0f, false, false, false);
            PlayerMovement.Instance?.SetInput(Vector2.zero, false, false, false);
        }

        private static void CancelItemUse()
        {
            bool equippedBite = VREquippedFood.IsBiting;
            VREquippedFood.Cancel();
            UseInventory inventory = UseInventory.Instance;
            if (equippedBite || inventory == null)
                return;
            if (IsAnimationPlaying("Charge"))
            {
                inventory.chargeSfx?.Stop();
                ClientSend.AnimationUpdate(OnlinePlayer.SharedAnimation.Charge, false);
                StopNativeUse(inventory);
            }
            else if (IsAnimationPlaying("Eat"))
                inventory.UseButtonUp();
        }

        internal static void StopNativeUse(UseInventory inventory) => stopItemUse(inventory);

        private static bool IsAnimationPlaying(string animationName)
        {
            if (UseInventory.Instance == null || UseInventory.Instance.animator == null)
                return false;

            var clipInfo = UseInventory.Instance.animator.GetCurrentAnimatorClipInfo(0);
            if (clipInfo.Length == 0 || clipInfo[0].clip == null)
                return false;

            string name = clipInfo[0].clip.name;
            return name.Contains(animationName) || animationName == name;
        }
    }
}
