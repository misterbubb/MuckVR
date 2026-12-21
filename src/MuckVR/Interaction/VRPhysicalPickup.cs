using MuckVR.Diagnostics;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    [DefaultExecutionOrder(1025)]
    internal sealed class VRPhysicalPickup : MonoBehaviour
    {
        private static VRPhysicalPickup instance;
        private static readonly int OutlineColor = Shader.PropertyToID("_OutlineColor");
        private static readonly int OutlineWidth = Shader.PropertyToID("_OutlineWidth");
        private VRPickupTargeting targeting;
        private Highlight highlight;
        private readonly Hand left = new Hand(true), right = new Hand(false);
        private PlayerMovement owner;
        private VRPickupAim focus;
        private VRWorldAimGuide aimGuide;
        private Hand focusHand, guideHand;
        private System.Predicate<VRPickupTarget> canTarget;

        internal static bool ManualPickupAvailable => instance != null && instance.isActiveAndEnabled &&
            MuckVRPlugin.VREnabled?.Value == true && VRManager.Instance != null &&
            VRBodyController.Instance?.HasPickupRig == true;

        internal static bool IsHoldingLeft => instance?.left.Carrying == true;
        internal static bool IsHoldingRight => instance?.right.Carrying == true;
        internal static bool IsHolding(bool leftHand) => leftHand ? IsHoldingLeft : IsHoldingRight;

        internal static bool CanOpenBackpack(bool holderLeft)
        {
            if (IsHolding(holderLeft))
                return false;
            if (!IsHolding(!holderLeft))
                return true;
            Hand carry = instance.PickHand(!holderLeft);
            return !carry.StowQueued && VRBackpackDrop.AvailableHome(carry.Carried) != null;
        }

        private Hand PickHand(bool leftHand) => leftHand ? left : right;

        internal static bool IsReturningToClip(bool leftHand, VRBackpackDrop.Home home)
        {
            Hand hand = instance?.PickHand(leftHand);
            return hand != null && VRPickupPatches.IsInWorld(hand.Submitted) &&
                VRBackpackDrop.TryGetHome(hand.Submitted, out var pending) && pending == home;
        }

        internal static int ReadBackpackCarry(bool leftHand, VRBackpackView view, ref bool ready,
            out VRBackpackDrop.Home submitted, out VRBackpackTransfer.Visual released)
        {
            submitted = null;
            released = default;
            Hand hand = instance.PickHand(leftHand);
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            hand.Read(rig, input, VRBodyController.Instance, empty: true);
            if (!hand.CanKeepCarrying || hand.Device != hand.CarryingDevice || !VRPickupPatches.CanGrab(hand.Carried))
            {
                ready = false;
                CancelCarry(hand);
                return -1;
            }

            hand.ShoulderArmed = false;
            hand.Food.ResetBite();
            if (hand.Available)
                UpdateVisual(hand, hand.Palm, hand.Travel.Blend(Time.unscaledTime));
            var home = VRBackpackDrop.AvailableHome(hand.Carried);
            bool inReach = hand.Available && hand.VisualBlend >= 1f && home != null &&
                view.CanReachReturnClip(home.Slot, hand.Palm, ready);
            if (inReach && !ready && !hand.Released)
                input.TriggerHapticPulse(leftHand, 420);
            ready = inReach;
            if (!hand.Released)
                return home?.Slot ?? -1;
            // A return has a specific vacant cell and does not compete for generic inventory space.
            if (inReach && VRBackpackDrop.TryRequestReturn(hand.Carried))
            {
                VRBackpackTransfer.Capture(hand.Visual, out released);
                submitted = home;
                SubmitCarry(hand, SubmissionTimeout);
                input.TriggerHapticPulse(leftHand, 1100);
                return home.Slot;
            }

            ready = false;
            DropCarry(rig, hand);
            return -1;
        }
        internal static bool GrabbedFoodBiting => instance != null && (instance.left.Food.IsBiting || instance.right.Food.IsBiting);

        internal static bool TryAwardForage(PickupInteract plant) => instance != null &&
            (instance.left.Food.TryAwardForage(plant) || instance.right.Food.TryAwardForage(plant));

        internal static bool TryAwardDrop(InventoryItem item) => instance != null &&
            (instance.left.Food.TryAwardDrop(item) || instance.right.Food.TryAwardDrop(item));

        internal static bool TryGetHeldTool(out InventoryItem item, out MeshFilter mesh, out bool leftHand)
        {
            leftHand = false;
            if (TryGetHeldItem(false, out item, out mesh) && IsTool(item))
                return true;
            if (TryGetHeldItem(true, out item, out mesh) && IsTool(item))
            {
                leftHand = true;
                return true;
            }
            item = null;
            mesh = null;
            return false;
        }

        internal static bool TryGetHeldItem(bool leftHand, out InventoryItem item, out MeshFilter mesh)
        {
            item = null;
            mesh = null;
            if (!ManualPickupAvailable)
                return false;

            Hand hand = leftHand ? instance.left : instance.right;
            if (!hand.Carrying || !hand.Available || hand.VisualBlend < 1f || hand.Visual == null ||
                !VRPickupPatches.CanGrab(hand.Carried))
                return false;
            item = hand.Carried.Item;
            mesh = hand.Visual;
            return item != null;
        }

        internal static bool IsTool(InventoryItem item) => item != null &&
            item.type is InventoryItem.ItemType.Axe or InventoryItem.ItemType.Pickaxe or
                InventoryItem.ItemType.Sword or InventoryItem.ItemType.Shovel;

        internal static InventoryItem HeldBuildable(bool leftHand)
        {
            if (!TryGetHeldItem(leftHand, out InventoryItem item, out _) || !item.buildable)
                return null;
            Hand hand = leftHand ? instance.left : instance.right;
            return !hand.ShoulderArmed && !hand.StowQueued && hand.Carried.Source is Item ? item : null;
        }

        internal static bool TryPlaceHeldBuildable(bool leftHand, InventoryItem item, BuildManager manager, Vector3 position)
        {
            if (item == null || HeldBuildable(leftHand) != item)
                return false;
            Hand hand = leftHand ? instance.left : instance.right;
            float timeout = SubmissionTimeout;
            if (!VRGrabbedBuild.TryRequest(hand.Carried, leftHand, manager, position, manager.yRotation, timeout))
                return false;
            SubmitCarry(hand, timeout);
            return true;
        }

        internal static bool TryGetFocus(bool leftHand, out VRPickupTarget target, out bool pull)
        {
            target = default;
            pull = false;
            if (!ManualPickupAvailable || instance.focusHand?.Left != leftHand)
                return false;
            target = instance.focus.Target;
            pull = instance.focus.Pull;
            return target.Visible && VRPickupPatches.CanGrab(target) && instance.CanTarget(target);
        }

        internal static string CarryPrompt()
        {
            if (instance == null)
                return null;
            bool both = IsHoldingLeft && IsHoldingRight;
            string leftHint = CarryHint(instance.left, both);
            string rightHint = CarryHint(instance.right, both);
            return leftHint == null ? rightHint : rightHint == null ? leftHint : leftHint + "\n" + rightHint;
        }

        private static string CarryHint(Hand hand, bool compact)
        {
            if (!hand.Carrying || !hand.Carried.Exists)
                return null;
            if (hand.StowQueued)
                return hand.Left ? "Stowing left item..." : "Stowing right item...";
            string hint = VRControlPrompts.CarryHint(hand.Left, hand.ShoulderArmed);
            if (VRBackpackDrop.TryGetHome(hand.Carried, out VRBackpackDrop.Home home) && home.Available)
                hint = hand.ShoulderArmed ? $"Release {VRControlPrompts.Grip(hand.Left)} to return to slot {home.Slot + 1}"
                    : $"Shoulder to return to slot {home.Slot + 1}\nRelease {VRControlPrompts.Grip(hand.Left)} to drop";
            if (compact)
                return hint.Replace("\n", "  |  ");
            if (!hand.ShoulderArmed && hand.Carried.Item.tag == InventoryItem.ItemTag.Food)
                hint += hand.Left ? "\nBring to mouth or hold Left Trigger to eat" : "\nBring to mouth or hold Right Trigger to eat";
            if (!hand.ShoulderArmed && VRBowController.OwnsBowInput(hand.Carried.Item))
            {
                string bowHint = hand.Left ? VRBowController.DrawPrompt() : "Grab with your left hand to draw the bow";
                if (bowHint != null)
                    hint += "\n" + bowHint;
            }
            return hint;
        }

        internal static VRWorldAimGuide AimGuide => ManualPickupAvailable ? instance.aimGuide : default;

        private Hand Holding(VRPickupKey key)
        {
            if (left.Carrying && left.Key.Equals(key))
                return left;
            return right.Carrying && right.Key.Equals(key) ? right : null;
        }

        internal static bool TryCaptureCarry(VRPickupKey key, out VRPickupCarryPose carry)
        {
            carry = default;
            Hand hand = instance?.Holding(key);
            if (hand == null || hand.Visual == null || !hand.Carried.Exists)
                return false;

            Transform prop = VRBowController.GrabbedDisplay(hand.Visual) ?? hand.Visual.transform;
            Transform wrist = VRBodyController.Instance?.PickupWrist(hand.Left);
            bool attached = wrist != null && hand.VisualBlend >= 1f;
            Pose offset = default;
            if (attached)
            {
                Quaternion inverse = Quaternion.Inverse(wrist.rotation);
                offset = new Pose(inverse * (prop.position - wrist.position), inverse * prop.rotation);
            }
            carry = new VRPickupCarryPose(new Pose(prop.position, prop.rotation), prop.lossyScale, hand.Left, attached, offset);
            return carry.IsValid;
        }

        internal static void RejectCarry(VRPickupKey key)
        {
            Hand hand = instance?.Holding(key);
            if (hand != null)
                CancelCarry(hand);
        }

        private void Awake()
        {
            targeting = new VRPickupTargeting();
            highlight = new Highlight();
            canTarget = CanTarget;
            instance = this;
        }

        private bool CanTarget(VRPickupTarget target)
        {
            VRPickupKey key = VRPickupKey.From(target);
            return Holding(key) == null && target.Source != left.Submitted.Source && target.Source != right.Submitted.Source &&
                !VRPickupWorldSync.IsReserved(key);
        }

        // Called before the right grip can be offered to the game's interact button.
        internal static bool ReadInput(bool worldActions) => instance != null && instance.Step(worldActions);

        private bool Step(bool worldActions)
        {
            PlayerMovement player = PlayerMovement.Instance;
            if (owner != player)
            {
                Clear();
                owner = player;
            }

            if (!worldActions || !ManualPickupAvailable)
            {
                if (ManualPickupAvailable && VRBackpack.AllowsPickupCarry(player))
                {
                    SetFocus(null, default);
                    aimGuide = default;
                    guideHand = null;
                }
                else
                    ReleaseHands();
                return false;
            }

            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            VRBodyController body = VRBodyController.Instance;
            InventoryItem equipped = Hotbar.Instance?.currentItem;
            bool bow = VRBowController.OwnsBowInput(equipped);
            bool equippedLeft = VRHotbarGrip.HeldInLeftHand;
            left.Read(rig, input, body, !bow && !equippedLeft && !body.IsSupportingItem(true));
            right.Read(rig, input, body, (equipped == null || bow || equippedLeft || VRBowController.HasGrabbedBow) &&
                !VRBowController.RightHandHasArrow &&
                !body.IsSupportingItem(false) && !VRHotbarGrip.OwnsGrip(false));

            bool usedRight = right.Carrying;
            bool usedLeft = left.Carrying;
            if (usedRight)
                StepCarry(right, left, player, input, body, rig);
            if (usedLeft)
                StepCarry(left, right, player, input, body, rig);

            VRWorldAimGuide leftGuide = default, rightGuide = default;
            VRPickupAim leftAim = usedLeft ? default :
                left.FindTarget(targeting, rig, input.LeftTriggerPressed, focusHand == left, out leftGuide, canTarget);
            VRPickupAim rightAim = usedRight ? default :
                right.FindTarget(targeting, rig, input.RightTriggerPressed, focusHand == right, out rightGuide, canTarget);
            bool leftGrab = left.Pressed && leftAim.Exists && !left.GripTargetChanged;
            bool rightGrab = right.Pressed && rightAim.Exists && !right.GripTargetChanged;
            bool sameTarget = leftAim.Exists && rightAim.Exists && leftAim.Target.Source == rightAim.Target.Source;
            Hand primary = null;
            if (sameTarget)
            {
                if (VRBowController.OwnsBowInput(leftAim.Target.Item))
                    primary = left;
                else if (leftGrab != rightGrab)
                    primary = leftGrab ? left : right;
                else
                    primary = ChooseHand(leftAim, rightAim);
            }
            usedRight |= rightGrab || right.GripTargetChanged;
            if (rightGrab)
            {
                if ((!sameTarget || primary == right) && TryGrab(right, rightAim.Target, rightAim.Pull, input))
                {
                    rightAim = default;
                    rightGuide = default;
                    if (sameTarget)
                    {
                        leftAim = default;
                        leftGuide = default;
                    }
                }
            }
            if (leftGrab && (!sameTarget || primary == left) &&
                TryGrab(left, leftAim.Target, leftAim.Pull, input))
            {
                leftAim = default;
                leftGuide = default;
                if (sameTarget)
                {
                    rightAim = default;
                    rightGuide = default;
                }
            }

            Hand focused = ChooseHand(leftAim, rightAim);
            UpdateAimGuide(focused, leftGuide, rightGuide);
            SetFocus(focused, focused == left ? leftAim : rightAim);
            if (!left.Carrying)
                LogMiss(left, leftAim.Target);
            if (!right.Carrying && !usedRight)
                LogMiss(right, rightAim.Target);
            return usedRight;
        }

        private void UpdateAimGuide(Hand hand, VRWorldAimGuide leftGuide, VRWorldAimGuide rightGuide)
        {
            if (hand == null && leftGuide.Exists && rightGuide.Exists)
                hand = guideHand ?? (leftGuide.Error < rightGuide.Error ? left : right);
            if (hand == null)
                hand = leftGuide.Exists ? left : right;
            aimGuide = hand == left ? leftGuide : rightGuide;
            guideHand = aimGuide.Exists ? hand : null;
        }

        private Hand ChooseHand(VRPickupAim leftAim, VRPickupAim rightAim)
        {
            if (!leftAim.Exists)
                return rightAim.Exists ? right : null;
            if (!rightAim.Exists)
                return left;
            if (left.Pressed != right.Pressed)
                return left.Pressed ? left : right;
            if (leftAim.Pull != rightAim.Pull)
                return leftAim.Pull ? right : left;

            // Keep the prompt owned by the same hand while it still has that target.
            // A new grip or a hand in physical contact can take precedence above.
            if (focusHand == left && leftAim.Target.Source == focus.Target.Source)
                return left;
            if (focusHand == right && rightAim.Target.Source == focus.Target.Source)
                return right;
            return leftAim.Beats(rightAim) ? left : right;
        }

        private static void LogMiss(Hand hand, VRPickupTarget candidate)
        {
            if (hand.GripStarted && !candidate.Exists)
                VRDiag.Info(DiagCat.Input, $"[VR Pickup] {(hand.Left ? "Left" : "Right")} grip: " +
                    (hand.Available ? "no pickup target in contact or clear aim." : "hand occupied or no tracked palm."));
        }

        private bool TryGrab(Hand hand, VRPickupTarget target, bool pull, VRInputManager input)
        {
            if (!target.Exists || !VRPickupWorldSync.BeginCarry(target, hand.Left))
                return false;

            hand.ForgetTarget();
            if (focus.Target.Source == target.Source)
                SetFocus(null, default);
            MeshFilter filter = target.Filter;
            MeshRenderer renderer = target.Renderer;
            if (hand.Visual == null)
            {
                var prop = new GameObject("MuckVR Carried Item") { layer = filter.gameObject.layer };
                hand.Visual = prop.AddComponent<MeshFilter>();
                hand.VisualRenderer = prop.AddComponent<MeshRenderer>();
            }
            hand.Visual.gameObject.layer = filter.gameObject.layer;

            hand.SourceRenderer = renderer;
            hand.SourceWasHidden = renderer.forceRenderingOff;
            Pose sourcePose = new Pose(filter.transform.position, filter.transform.rotation);
            Vector3 sourceScale = filter.transform.lossyScale;
            Mesh mesh = filter.sharedMesh;
            InventoryItem item = target.Item;
            hand.HeldGrip = VRWeaponGripGeometry.ForMesh(mesh, Application.dataPath);
            hand.HeldScale = HeldScale(hand.Palm, mesh, item, sourceScale, hand.HeldGrip != null);
            hand.Travel = new VRPickupTravel(sourcePose, sourceScale, hand.HeldGrip?.PickupCenter ?? mesh.bounds.center,
                hand.Palm.Surface, Time.unscaledTime, pull);
            hand.ObjectInPalm = hand.HeldGrip != null ? hand.HeldGrip.HandOrientation(hand.Palm.EquippedRotation, item.rotationOffset, hand.Left)
                : Quaternion.Inverse(hand.Palm.Rotation) * sourcePose.rotation;
            if (hand.HeldGrip == null)
            {
                Vector3[] vertices = VRWeaponGripGeometry.ReadLooseVertices(mesh, Application.dataPath);
                hand.LooseSupport = VRPickupPalm.SupportDepth(mesh.bounds, hand.HeldScale, hand.ObjectInPalm, vertices);
            }
            hand.Visual.sharedMesh = mesh;
            target.ApplyCarryMaterial(hand.VisualRenderer);

            hand.Carried = target;
            if (VRBackpackDrop.TryGetHome(target, out VRBackpackDrop.Home home))
                home.Returning = false;
            hand.Carrying = true;
            hand.Key = VRPickupKey.From(target);
            hand.CarryingDevice = hand.Device;
            if (IsTool(item) && (!hand.Left || !TryGetHeldItem(false, out InventoryItem other, out _) || !IsTool(other)))
                VRMeleeCombat.ResetContactHistory();
            UpdateVisual(hand, hand.Palm, pull ? 0f : 1f);
            hand.Visual.gameObject.SetActive(true);
            hand.SourceRenderer.forceRenderingOff = true;
            hand.ShoulderArmed = hand.StowQueued = false;
            input.TriggerHapticPulse(hand.Left, 650);
            VRDiag.Info(DiagCat.Input, $"[VR Pickup] {target.Source.name} ({target.Source.GetType().Name}) grabbed by {(hand.Left ? "left" : "right")} hand via {(pull ? "distance pull" : "touch")}.");
            return true;
        }

        private static Vector3 HeldScale(VRPickupPalm palm, Mesh mesh, InventoryItem item, Vector3 worldScale, bool hasHandle)
        {
            float authoredScale = palm.EquippedScale * (item.scale > 0f ? item.scale : 1f);
            if (hasHandle && authoredScale > 0f)
                return Vector3.one * authoredScale;

            float worldMaximum = MaxComponent(worldScale);
            // One-handed loose items also fit within the stock wrist-to-finger span.
            float ratio = authoredScale > 0f && worldMaximum > 0f ? Mathf.Min(1f, authoredScale / worldMaximum) : 1f;
            if (VRWeaponGripGeometry.IsLoose(item, mesh))
                ratio = Mathf.Min(ratio, palm.LooseItemScale(mesh.bounds, worldScale));
            return worldScale * ratio;
        }

        private static float MaxComponent(Vector3 value) =>
            Mathf.Max(Mathf.Abs(value.x), Mathf.Max(Mathf.Abs(value.y), Mathf.Abs(value.z)));

        private void StepCarry(Hand hand, Hand other, PlayerMovement player, VRInputManager input, VRBodyController body, VRManager rig)
        {
            if (!hand.CanKeepCarrying || hand.Device != hand.CarryingDevice || !VRPickupPatches.CanGrab(hand.Carried))
            {
                VRDiag.Info(DiagCat.Input, "[VR Pickup] Carry canceled after tracking, input or pickup was lost.");
                CancelCarry(hand);
                return;
            }

            if (hand.Pressed)
                hand.StowQueued = false;

            if (hand.Available && !hand.StowQueued)
            {
                bool inStow = body.CanStowPickup(hand.Left, hand.GripPosition, hand.Palm.Reach, hand.ShoulderArmed);
                if (inStow && !hand.ShoulderArmed && !hand.Released)
                {
                    VRDiag.Info(DiagCat.Input, "[VR Pickup] Shoulder stow ready.");
                    input.TriggerHapticPulse(hand.Left, 420);
                }
                hand.ShoulderArmed = inStow;
            }

            if (!hand.Released && !hand.StowQueued)
                return;

            // Native pickups share an inventory cooldown and capacity check. If both
            // hands stow, let the second check capacity after the first award arrives.
            bool stowing = hand.ShoulderArmed || hand.StowQueued;
            if (stowing && (!hand.StowQueued || Time.unscaledTime < hand.StowUntil) &&
                (other.Submitted.Exists || InventoryUI.Instance?.pickupCooldown == true))
            {
                if (!hand.StowQueued)
                    hand.StowUntil = Time.unscaledTime + 2f * SubmissionTimeout;
                hand.StowQueued = true;
                return;
            }

            string feedback = null;
            if (stowing && VRPickupPatches.TryStow(hand.Carried, player, out feedback))
            {
                VRDiag.Info(DiagCat.Input, "[VR Pickup] Requested native stow.");
                SubmitCarry(hand, SubmissionTimeout);
                input.TriggerHapticPulse(hand.Left, 1100);
                return;
            }

            if (stowing)
                input.TriggerHapticPulse(hand.Left, 300);
            if (feedback != null)
                VRNativeHud.ShowNotice(feedback);
            DropCarry(rig, hand);
        }

        private static void DropCarry(VRManager rig, Hand hand)
        {
            // Release from the visible grip point. Re-fitting the full-sized hull
            // against the palm here used to throw its center away before physics ran.
            Transform prop = VRBowController.GrabbedDisplay(hand.Visual) ?? hand.Visual.transform;
            Pose pose = new Pose(prop.TransformPoint(hand.Travel.Anchor) - prop.rotation * Vector3.Scale(hand.Travel.Anchor, hand.Travel.SourceScale),
                prop.rotation);
            Transform controller = hand.Left ? rig.LeftController : rig.RightController;
            rig.GetControllerMotion(hand.Left, out Vector3 velocity, out Vector3 spin);
            VRPickupMotion motion = default;
            bool dropped = VRPickupWorldSync.CanMirrorRelease && VRPickupRelease.Drop(hand.Carried, pose, controller != null ? controller.position : pose.position,
                velocity * hand.VisualBlend, spin * hand.VisualBlend, out motion);
            if (dropped)
                VRPickupWorldSync.Release(hand.Carried, motion);
            VRDiag.Info(DiagCat.Input,
                $"[VR Pickup] {(hand.ShoulderArmed ? "Shoulder stow unavailable" : "Released outside shoulder zone")}. " +
                (dropped ? "Dropped with physics." : "Restored the original pickup."));
            CancelCarry(hand);
        }

        private void LateUpdate()
        {
            if (owner != PlayerMovement.Instance)
                Clear();
            PollSubmission(left);
            PollSubmission(right);
            if (!ManualPickupAvailable || !VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance))
            {
                if (!ManualPickupAvailable || !VRBackpack.AllowsPickupCarry(PlayerMovement.Instance))
                    ReleaseHands();
                return;
            }

            UpdateCarry(right, left);
            UpdateCarry(left, right);
        }

        private static void PollSubmission(Hand hand)
        {
            hand.Food.PollRequest();
            if (!hand.Carrying && !ReferenceEquals(hand.Submitted.Source, null) &&
                (!VRPickupPatches.IsInWorld(hand.Submitted) || Time.unscaledTime >= hand.RestoreAt))
                FinishSubmission(hand);
        }

        private static void UpdateCarry(Hand hand, Hand other)
        {
            if (!hand.Carrying || hand.Visual == null)
                return;
            if (!VRPickupPatches.CanGrab(hand.Carried))
            {
                CancelCarry(hand);
                return;
            }

            VRBodyController body = VRBodyController.Instance;
            if (!hand.Available || !body.TryGetPickupPalm(hand.Left, out VRPickupPalm palm))
            {
                hand.Food.ResetBite();
                return;
            }

            float blend = hand.Travel.Blend(Time.unscaledTime);
            UpdateVisual(hand, palm, blend);
            // The same draw rig poses the bow and handles its world contact
            // once a left-hand grab finishes travelling.
            if (blend >= 1f && hand.Left && VRBowController.OwnsBowInput(hand.Carried.Item))
                return;
            if (blend >= 1f && !other.Carrying)
                body.ApplySupportGrip(hand.Visual, hand.Left);
            if (blend >= 1f)
                body.ApplyHeldWeight(hand.Visual, hand.Carried.Item, hand.Left);
            if (blend < 1f || hand.ShoulderArmed || hand.StowQueued || (!hand.Food.IsBiting && VRPointerInputModule.PointerOverUI))
            {
                hand.Food.ResetBite();
                return;
            }

            float timeout = SubmissionTimeout;
            if (hand.Food.Step(hand.Carried, hand.Visual, hand.Left, timeout, !other.Food.IsBiting))
                SubmitCarry(hand, timeout);
        }

        private static float SubmissionTimeout => Mathf.Max(.75f, NetStatus.GetPing() * .004f);

        private static void SubmitCarry(Hand hand, float timeout)
        {
            VRPickupWorldSync.CancelCarry(hand.Key);
            hand.Submitted = hand.Carried;
            hand.Carrying = false;
            hand.Carried = default;
            hand.RestoreAt = Time.unscaledTime + timeout;
            HideVisual(hand);
        }

        private static void UpdateVisual(Hand hand, VRPickupPalm palm, float blend)
        {
            Vector3 destination = palm.Surface + palm.Normal * hand.LooseSupport;
            Quaternion attachedRotation = palm.Rotation * hand.ObjectInPalm;
            if (hand.HeldGrip != null)
            {
                Pose target = hand.HeldGrip.FitPickup(palm, hand.HeldScale, hand.ObjectInPalm);
                destination = target.position + target.rotation * Vector3.Scale(hand.Travel.Anchor, hand.HeldScale);
            }
            hand.Travel.Place(hand.Visual.transform, destination, attachedRotation, hand.HeldScale, blend);
            hand.VisualBlend = blend;
        }

        private void SetFocus(Hand hand, VRPickupAim aim)
        {
            focusHand = hand;
            focus = aim;
            if (!ReferenceEquals(highlight.Source, aim.Target.Source))
            {
                highlight.Clear();
                if (aim.Exists)
                    highlight.Show(aim.Target);
            }
        }

        private static void HideVisual(Hand hand)
        {
            hand.Food.ResetBite();
            hand.HeldGrip = null;
            if (hand.Visual != null)
            {
                hand.Visual.gameObject.SetActive(false);
                hand.Visual.sharedMesh = null;
                hand.VisualRenderer.sharedMaterial = null;
            }
        }

        private static void CancelCarry(Hand hand)
        {
            if (!hand.Carrying)
                return;
            VRPickupWorldSync.CancelCarry(hand.Key);
            hand.Carrying = false;
            hand.Carried = default;
            HideVisual(hand);
            RestoreSource(hand);
        }

        private static void RestoreSource(Hand hand)
        {
            if (hand.SourceRenderer != null)
                hand.SourceRenderer.forceRenderingOff = hand.SourceWasHidden;
            hand.SourceRenderer = null;
        }

        private static void FinishSubmission(Hand hand)
        {
            VRBackpackDrop.EndSubmission(hand.Submitted);
            hand.Submitted = default;
            RestoreSource(hand);
        }

        private void Clear()
        {
            ReleaseHands();
            left.Food.ClearRequest();
            right.Food.ClearRequest();
            FinishSubmission(left);
            FinishSubmission(right);
        }

        private void ReleaseHands()
        {
            CancelCarry(left);
            CancelCarry(right);
            SetFocus(null, default);
            aimGuide = default;
            guideHand = null;
            left.Reset();
            right.Reset();
        }

        private void OnDisable()
        {
            Clear();
            highlight.Dispose();
            DisposeHand(left);
            DisposeHand(right);
        }

        private static void DisposeHand(Hand hand)
        {
            if (hand.Visual != null)
                Destroy(hand.Visual.gameObject);
        }

        private sealed class Hand
        {
            // Match the bow's brief controller-occlusion allowance.
            private const float PoseGrace = .15f;
            internal readonly bool Left;
            internal readonly VRGrabbedFood Food = new VRGrabbedFood();
            internal bool Carrying;
            internal VRPickupKey Key;
            internal VRPickupTarget Carried, Submitted;
            internal int CarryingDevice;
            internal MeshFilter Visual;
            internal MeshRenderer VisualRenderer, SourceRenderer;
            internal bool SourceWasHidden;
            internal VRPickupTravel Travel;
            internal VRWeaponGripGeometry HeldGrip;
            internal Quaternion ObjectInPalm;
            internal Vector3 HeldScale;
            internal float RestoreAt;
            internal float LooseSupport, VisualBlend;
            internal bool ShoulderArmed, StowQueued;
            internal float StowUntil;

            internal bool Available, Pressed, Released;
            internal bool GripStarted, GripTargetChanged;
            internal int Device = -1;
            internal VRPickupPalm Palm;
            internal Vector3 GripPosition;
            internal bool CanKeepCarrying => inputForFreeHand && Time.unscaledTime - lastTrackedAt <= PoseGrace;
            private bool inputForFreeHand;
            private float lastTrackedAt = float.NegativeInfinity;
            private bool wasHeld, observedOpen;
            private VRPickupAim remembered;
            private readonly VRControllerGrip aim = new VRControllerGrip(OpenVR.k_pch_Controller_Component_OpenXR_Aim);
            private readonly VRControllerGrip grip = new VRControllerGrip();

            internal Hand(bool leftHand) => Left = leftHand;

            internal void Read(VRManager rig, VRInputManager input, VRBodyController body, bool empty)
            {
                GripTargetChanged = false;
                int device = Left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
                bool tracked = Left ? rig.LeftControllerTracked : rig.RightControllerTracked;
                if (device < 0 || !input.TryGetGrip(Left, device, out bool held))
                {
                    Reset();
                    return;
                }

                if (Device != device)
                    Reset();
                Device = device;
                inputForFreeHand = empty;
                Available = empty && tracked && body.TryGetPickupPalm(Left, out Palm);
                if (Available)
                {
                    Transform controller = Left ? rig.LeftController : rig.RightController;
                    GripPosition = grip.TryGetWorldPose(device, controller, out Pose trackedGrip) ? trackedGrip.position : Palm.Surface;
                    lastTrackedAt = Time.unscaledTime;
                }
                GripStarted = held && observedOpen && !wasHeld;
                Pressed = Available && GripStarted;
                Released = !held && wasHeld;
                observedOpen |= !held;
                wasHeld = held;
            }

            internal VRPickupAim FindTarget(VRPickupTargeting targeting, VRManager rig, bool triggerHeld, bool highlighted,
                out VRWorldAimGuide guide, System.Predicate<VRPickupTarget> canTarget)
            {
                guide = default;
                if (Carrying || Submitted.Exists || !Available || triggerHeld || (wasHeld && !Pressed))
                {
                    ForgetTarget();
                    return default;
                }
                Transform controller = Left ? rig.LeftController : rig.RightController;
                Ray pointing = aim.TryGetWorldPose(Device, controller, out Pose pose)
                    ? new Ray(pose.position, pose.rotation * Vector3.forward)
                    : new Ray(controller.position, controller.forward);
                VRPickupAim next = targeting.Find(Palm, pointing, rig.HMD.position, out guide, canTarget, remembered);
                // A grip acts on the item the hand was showing. If it just
                // became invalid or the aim moved away, ignore that press.
                GripTargetChanged = Pressed && highlighted && !ReferenceEquals(remembered.Target.Source, null) &&
                    !ReferenceEquals(next.Target.Source, remembered.Target.Source);
                remembered = next;
                return next;
            }

            internal void ForgetTarget()
            {
                remembered = default;
                GripTargetChanged = false;
            }

            internal void Reset()
            {
                Available = Pressed = Released = GripStarted = wasHeld = observedOpen = inputForFreeHand = false;
                ForgetTarget();
                Device = -1;
                lastTrackedAt = float.NegativeInfinity;
            }
        }

        private sealed class Highlight
        {
            internal MonoBehaviour Source { get; private set; }
            private MeshRenderer renderer;
            private Material original, forageOutline;
            private readonly MaterialPropertyBlock previous = new MaterialPropertyBlock();
            private readonly MaterialPropertyBlock highlighted = new MaterialPropertyBlock();

            internal void Show(VRPickupTarget target)
            {
                Material material = target.Renderer.sharedMaterial;
                if (material == null)
                    return;
                renderer = target.Renderer;
                Source = target.Source;
                renderer.GetPropertyBlock(previous);
                renderer.GetPropertyBlock(highlighted);

                bool natural = target.Source is PickupInteract;
                if (natural && !HasOutline(material))
                {
                    GameObject prefab = ItemManager.Instance?.dropItem;
                    Material template = prefab != null ? prefab.GetComponent<MeshRenderer>()?.sharedMaterial : null;
                    if (!HasOutline(template))
                        return;

                    if (forageOutline == null)
                        forageOutline = new Material(template) { name = "MuckVR Forage Highlight" };
                    original = material;
                    forageOutline.mainTexture = original.mainTexture;
                    forageOutline.mainTextureScale = original.mainTextureScale;
                    forageOutline.mainTextureOffset = original.mainTextureOffset;
                    forageOutline.color = original.color;
                    renderer.sharedMaterial = material = forageOutline;
                }

                if (!HasOutline(material))
                    return;
                Color idle = material.GetColor(OutlineColor);
                highlighted.SetColor(OutlineColor, Color.Lerp(idle, Color.white, .7f));
                highlighted.SetFloat(OutlineWidth, material.GetFloat(OutlineWidth) * (natural ? 1f : 2f));
                renderer.SetPropertyBlock(highlighted);
            }

            private static bool HasOutline(Material material) => material != null &&
                material.HasProperty(OutlineWidth) && material.HasProperty(OutlineColor);

            internal void Clear()
            {
                if (renderer != null)
                {
                    if (original != null && renderer.sharedMaterial == forageOutline)
                        renderer.sharedMaterial = original;
                    renderer.SetPropertyBlock(previous);
                }
                renderer = null;
                Source = null;
                original = null;
            }

            internal void Dispose()
            {
                if (forageOutline != null)
                    Object.Destroy(forageOutline);
                forageOutline = null;
            }
        }
    }
}
