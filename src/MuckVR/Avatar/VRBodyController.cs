using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Drives a local copy of Muck's animated body. The VR arm rig runs after
    /// the game's animation, while the lower body keeps the game's animation.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class VRBodyController : MonoBehaviour
    {
        public static VRBodyController Instance { get; private set; }
        public static bool TakeoverActive { get; private set; }
        private readonly VRTwoHandGrip twoHandGrip = new VRTwoHandGrip();
        private readonly VRHeldItemResponse leftItemResponse = new VRHeldItemResponse();
        private readonly VRHeldItemResponse rightItemResponse = new VRHeldItemResponse();

        internal void ResetHeldWeight()
        {
            leftItemResponse.Reset();
            rightItemResponse.Reset();
        }

        internal void ApplyHeldWeight(MeshFilter item, InventoryItem stack, bool left)
        {
            VRHeldItemResponse response = left ? leftItemResponse : rightItemResponse;
            VRManager rig = VRManager.Instance;
            if (item == null || item.sharedMesh == null || rig == null || !VRPhysicalPickup.IsTool(stack) ||
                !TryGetPickupPalm(left, out VRPickupPalm grip))
            {
                response.Reset();
                return;
            }

            using (VRContactWork.Measure(VRContactWork.Stage.Weight))
            {
                bool supported = twoHandGrip.Supporting(!left);
                float spacing = supported && TryGetPickupPalm(!left, out VRPickupPalm support) ?
                    Vector3.Distance(grip.Surface, support.Surface) : 0f;
                Transform prop = item.transform;
                var tracked = new Pose(prop.position, prop.rotation);
                Pose driven = response.Drive(item, stack, tracked, grip.Surface, grip.Reach, rig.transform,
                    rig.transform.lossyScale.x, spacing, Time.unscaledDeltaTime);
                ApplyWeightedGrip(prop, left, supported, tracked, driven);
            }
        }

        private void ApplyWeightedGrip(Transform prop, bool left, bool supported, Pose tracked, Pose driven)
        {
            Transform wrist = PickupWrist(left);
            Quaternion fromWorld = Quaternion.Inverse(wrist.rotation);
            Vector3 mount = fromWorld * (tracked.position - wrist.position);
            Quaternion mountRotation = fromWorld * tracked.rotation;
            Quaternion turn = driven.rotation * Quaternion.Inverse(tracked.rotation);
            MoveHeldWrist(left, tracked.position, driven.position, turn);
            if (supported)
                MoveHeldWrist(!left, tracked.position, driven.position, turn);

            // Set the prop after moving the wrists. The stock equipped mesh
            // lives under the right wrist, so writing it first would apply
            // the right wrist's weight displacement to the prop twice.
            prop.SetPositionAndRotation(wrist.position + wrist.rotation * mount, wrist.rotation * mountRotation);
        }

        private void MoveHeldWrist(bool left, Vector3 pivot, Vector3 target, Quaternion turn)
        {
            VRLocalArmRig arm = left ? leftArm : rightArm;
            Transform wrist = PickupWrist(left);
            if (arm?.IsActive != true || wrist == null)
                return;
            arm.ApplyWristPose(new Pose(target + turn * (wrist.position - pivot), turn * wrist.rotation),
                avatar.transform, left ? rShoulder : lShoulder, head);
        }

        internal bool IsSupportingItem(bool left) => twoHandGrip.Supporting(left);

        internal bool TryGetSupportSteering(MeshFilter item, out Quaternion steering) =>
            twoHandGrip.TryGetSteering(item, out steering);

        internal void ReadSupportGrip(bool worldActions)
        {
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            InventoryItem equipped = Hotbar.Instance?.currentItem;
            if (!worldActions || !HasPickupRig || rig == null || input == null ||
                !rig.LeftControllerTracked || !rig.RightControllerTracked ||
                VRBowController.OwnsBowInput(equipped) || VRBowController.HasGrabbedBow)
            {
                twoHandGrip.Reset();
                return;
            }

            bool pickupLeft = VRPhysicalPickup.IsHoldingLeft;
            bool pickupRight = VRPhysicalPickup.IsHoldingRight;
            bool equippedLeft = VRHotbarGrip.HeldInLeftHand;
            bool primaryLeft = pickupLeft || (!pickupRight && equippedLeft);
            if ((pickupLeft && (pickupRight || equipped != null)) || (pickupRight && equippedLeft))
            {
                twoHandGrip.Reset();
                return;
            }

            MeshFilter item;
            if (pickupLeft || pickupRight)
                VRPhysicalPickup.TryGetHeldItem(pickupLeft, out _, out item);
            else
                item = GetVisibleWeaponMeshFilter(equipped);
            bool supportLeft = !primaryLeft;
            int device = supportLeft ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            if (item == null || item.sharedMesh == null ||
                !TryGetPickupPalm(primaryLeft, out VRPickupPalm primary) ||
                !TryGetPickupPalm(supportLeft, out VRPickupPalm support) ||
                !input.TryGetGrip(supportLeft, device, out bool pressed))
            {
                twoHandGrip.Reset();
                return;
            }

            if (twoHandGrip.Read(item, primaryLeft, device, pressed, primary, support, Application.dataPath))
                input.TriggerHapticPulse(supportLeft, 420);
        }

        internal void ApplySupportGrip(MeshFilter item, bool primaryLeft)
        {
            bool supportLeft = !primaryLeft;
            if (!twoHandGrip.Supporting(supportLeft))
                return;
            if (item == null || !TryGetPickupPalm(primaryLeft, out VRPickupPalm primary) ||
                !TryGetPickupPalm(supportLeft, out VRPickupPalm support))
            {
                twoHandGrip.Reset();
                return;
            }
            if (!twoHandGrip.TrySolve(item, primary, support, out Quaternion turn, out Vector3 surface,
                    out Quaternion supportRotation, out Vector3 gripCenter, out Vector3 gripAxis))
                return;

            Transform prop = item.transform;
            Transform mainWrist = PickupWrist(primaryLeft);
            Transform supportWrist = PickupWrist(supportLeft);
            Vector3 position = primary.Surface + turn * (prop.position - primary.Surface);
            Quaternion rotation = turn * prop.rotation;
            VRLocalArmRig mainArm = primaryLeft ? leftArm : rightArm;
            VRLocalArmRig supportArm = supportLeft ? leftArm : rightArm;
            mainArm.ApplyWristPose(new Pose(primary.Surface + turn * (mainWrist.position - primary.Surface),
                turn * mainWrist.rotation), avatar.transform, primaryLeft ? rShoulder : lShoulder, head);
            Vector3 solvedPalm = primaryLeft ? wristSkin.LeftPalmSurfacePosition : wristSkin.RightPalmSurfacePosition;
            Vector3 correction = solvedPalm - primary.Surface;
            prop.SetPositionAndRotation(position + correction, rotation);
            surface += correction;
            gripCenter += correction;

            Vector3 wristToSurface = Quaternion.Inverse(supportWrist.rotation) * (support.Surface - supportWrist.position);
            supportArm.ApplyWristPose(new Pose(surface - supportRotation * wristToSurface, supportRotation),
                avatar.transform, supportLeft ? rShoulder : lShoulder, head);
            VRHandFingers fingers = supportLeft ? wristSkin.LeftFingers : wristSkin.RightFingers;
            float radius = Vector3.Distance(surface, gripCenter) / supportWrist.lossyScale.x;
            fingers?.Update(new VRHandFingers.Grip(supportWrist.InverseTransformPoint(gripCenter),
                supportWrist.InverseTransformDirection(gripAxis), radius), FingerPoseBlend());
        }

        internal bool HasPickupRig => TakeoverActive && bowTorso != null && wristSkin != null &&
            (MuckVRPlugin.LocalArmRig.Value || MuckVRPlugin.AvatarView.Value == VRAvatarView.HandsOnly);

        internal bool TryGetPickupPalm(bool left, out VRPickupPalm palm)
        {
            palm = default;
            if (!HasPickupRig || (left ? leftArm : rightArm)?.IsActive != true)
                return false;
            Transform wrist = left ? wristSkin.LeftWrist : wristSkin.RightWrist;
            Vector3 surface = left ? wristSkin.LeftPalmSurfacePosition : wristSkin.RightPalmSurfacePosition;
            VRHandFingers fingers = left ? wristSkin.LeftFingers : wristSkin.RightFingers;
            Vector3 tips = fingers != null ? wrist.TransformPoint(fingers.MiddlePad) : surface;
            float reach = Vector3.Distance(surface, wrist.position);
            float span = fingers != null ? Vector3.Distance(tips, wrist.position) : reach * 2f;
            float equippedScale = AuthoredWeaponWorldScale();
            Transform socketParent = weaponFilter != null ? weaponFilter.transform.parent : null;
            Quaternion mount = socketParent != null ? Quaternion.Inverse(wristSkin.RightWrist.rotation) *
                socketParent.rotation * authoredWeaponRotation : Quaternion.identity;
            palm = new VRPickupPalm(surface, wrist.rotation, reach, tips, span, equippedScale, mount);
            return palm.Reach > 0f;
        }

        internal bool CanStowPickup(bool left, Vector3 grip, float palmReach, bool alreadyInside)
        {
            VRManager rig = VRManager.Instance;
            if (!HasPickupRig || rig == null || !rig.HeadTracked)
                return false;

            Vector3 shoulder = left ? bowLeftShoulder : bowRightShoulder;
            Vector3 otherShoulder = left ? bowRightShoulder : bowLeftShoulder;
            return VRPickupPalm.IsAtShoulder(grip, palmReach, bowTorso, shoulder, otherShoulder, bowHead,
                rig.HMD.position, avatar.transform.rotation, alreadyInside);
        }

        internal bool CanReachBackpack(bool left, Vector3 grip, float palmReach, float handSpan)
        {
            VRManager rig = VRManager.Instance;
            if (!HasPickupRig || rig == null || !rig.HeadTracked)
                return false;

            Vector3 eyes = rig.HMD.position;
            Vector3 correction = VRPickupPalm.ShoulderHeightCorrection(bowTorso, bowHead, eyes, avatar.transform.up);
            Vector3 shoulder = bowTorso.TransformPoint(left ? bowLeftShoulder : bowRightShoulder) + correction;
            Vector3 opposite = bowTorso.TransformPoint(left ? bowRightShoulder : bowLeftShoulder) + correction;
            return VRPickupPalm.IsWithinBackpackReach(grip, palmReach, handSpan, shoulder, opposite, eyes, avatar.transform.rotation);
        }

        internal bool TryGetBowPalm(out Vector3 surface, out Vector3 normal)
        {
            surface = normal = default;
            if (!TakeoverActive || leftArm?.IsActive != true || wristSkin == null)
                return false;
            surface = wristSkin.LeftPalmSurfacePosition;
            normal = wristSkin.LeftPalmNormal;
            return true;
        }

        internal static bool OwnsOnlineAvatar(OnlinePlayer candidate) =>
            candidate != null && Instance != null && Instance.online == candidate;

        internal bool TryGetWristDisplayPose(out Pose pose)
        {
            pose = default;
            if (!TakeoverActive || leftArm?.IsActive != true || wristSkin == null)
                return false;
            pose = wristSkin.LeftWristDisplayPose;
            return true;
        }

        internal void PoseLeftGripFingers(Vector3 handle, Vector3 axis, float worldRadius) =>
            PoseGripFingers(true, handle, axis, worldRadius);

        internal void PoseGripFingers(bool left, Vector3 handle, Vector3 axis, float worldRadius)
        {
            VRHandFingers fingers = left ? wristSkin?.LeftFingers : wristSkin?.RightFingers;
            if (fingers == null || (left ? leftArm : rightArm)?.IsActive != true)
                return;
            Transform wrist = left ? wristSkin.LeftWrist : wristSkin.RightWrist;
            var grip = new VRHandFingers.Grip(wrist.InverseTransformPoint(handle), wrist.InverseTransformDirection(axis),
                worldRadius / wrist.lossyScale.x);
            fingers.Update(grip, FingerPoseBlend());
        }

        internal void ReleaseBowFingers()
        {
            wristSkin?.LeftFingers?.Update(default, 1f);
        }

        internal bool TryGetBowQuiver(out VRBowQuiver quiver)
        {
            quiver = default;
            if (!TakeoverActive || avatar == null || bowTorso == null)
                return false;
            Transform body = avatar.transform;
            quiver = new VRBowQuiver(bowTorso.TransformPoint(bowRightShoulder), bowTorso.TransformPoint(bowLeftShoulder),
                bowTorso.TransformPoint(bowHead), body.up, body.forward);
            return true;
        }

        internal string BowArmReport(float worldScale)
        {
            return rightArm?.GripReport(worldScale) ?? "unavailable";
        }

        /// <summary>The game mesh currently rendered in the local VR avatar's right hand.</summary>
        public MeshFilter GetVisibleWeaponMeshFilter(InventoryItem item)
        {
            if (!TakeoverActive || item == null || lastWeaponId != item.id ||
                weaponFilter == null || !weaponFilter.gameObject.activeInHierarchy)
                return null;
            MeshRenderer renderer = weaponFilter.GetComponent<MeshRenderer>();
            return renderer != null && renderer.enabled ? weaponFilter : null;
        }

        // Real bone names from the live skeleton dump; overrides and heuristics still apply
        // for modded/updated rigs.
        private static readonly string[] HEAD_NAMES = { "Head", "head", "mixamorig:Head" };
        private static readonly string[] L_SHOULDER = { "Shoulder.L", "LeftArm", "upper_arm.L", "mixamorig:LeftArm" };
        private static readonly string[] L_ELBOW    = { "LeftForeArm", "forearm.L", "mixamorig:LeftForeArm" };
        private static readonly string[] L_HAND     = { "Hand.L", "LeftHand", "hand.L", "mixamorig:LeftHand" };
        private static readonly string[] R_SHOULDER = { "Shoulder.R", "RightArm", "upper_arm.R", "mixamorig:RightArm" };
        private static readonly string[] R_ELBOW    = { "RightForeArm", "forearm.R", "mixamorig:RightForeArm" };
        private static readonly string[] R_HAND     = { "Hand.R", "RightHand", "hand.R", "mixamorig:RightHand" };

        private const float BODY_YAW_DEADZONE_DEG = 45f;
        private const float BODY_YAW_TURN_SPEED = 240f;
        private const float HAND_POS_OFFSET_FWD = -0.05f;

        /// <summary>Empty-hand weapon id (decompiled from OnlinePlayer.UpdateWeapon).</summary>
        private const int NO_WEAPON_ID = -1;

        // Animator parameters, verified from the decompiled OnlinePlayer.Animate().
        private static readonly int P_SPEED = Animator.StringToHash("Speed");
        private static readonly int P_GROUNDED = Animator.StringToHash("Grounded");
        private static readonly int P_FALLSPEED = Animator.StringToHash("FallSpeed");

        // From the decompiled Animate(): Speed = Clamp(velocity.magnitude * 0.1, 0, 1), then
        // Lerp'd toward at dt*10. These are the game's own constants, not tuning values.
        private const float SPEED_NORMALIZE = 0.1f;
        private const float SPEED_LERP = 10f;

        /// <summary>
        /// How long grounded stays true after the game's flickering flag last said so.
        /// Long enough to swallow single-frame drops, short enough that a real jump still reads
        /// as airborne almost immediately.
        /// </summary>
        private const float GROUNDED_COYOTE = 0.2f;

        /// <summary>
        /// OnlinePlayer.Update grounds itself with Physics.Raycast(transform.position, down,
        /// 2.4f, whatIsGround). Muck's player root sits ~1.9 units above the ground, so the
        /// root MUST stay within this budget or the avatar is permanently "airborne" and plays
        /// the jump/fall animation forever. This is why head anchoring never touches Y.
        /// </summary>
        private const float GROUND_RAY_BUDGET = 2.4f;

        private GameObject avatar;
        private OnlinePlayer online;
        private PlayerManager avatarPlayer;
        private VRAvatarArmor armorView;
        private Animator animator;
        // Muck's arm chain, confirmed from the live skeleton dump + in-headset frames:
        //     Shoulder.L  - upper arm: origin at the SHOULDER
        //     Hand.L      - forearm+hand: origin at the ELBOW, despite the name
        //     Hand.L_end  - Blender leaf marker at the FINGERTIPS
        // The "_end" suffix is Blender's tip marker convention, carried through the FBX.
        // Treating Hand.L as the hand is what put the player's ELBOW on their controller.
        private Transform head;
        private Transform lShoulder, lForearm, lTip;
        private Transform rShoulder, rForearm, rTip;

        private VRLocalArmRig leftArm;
        private VRLocalArmRig rightArm;
        private VRStockWristSkin wristSkin;
        private VRBodyCrouch crouch;
        private VRLocalHeadShadow headShadow;
        private VRAvatarHeadPose headPose;
        private Vector3 authoredWeaponPosition, authoredWeaponScale;
        private Quaternion authoredWeaponRotation;
        private bool gripMounted;

        private Transform playerRoot;
        private Rigidbody avatarRb;
        private Rigidbody playerRb;
        private float bodyYaw;
        private bool bonesResolved;
        private int lastWeaponId = -999;   // not NO_WEAPON_ID, so the first sync always runs
        private InventoryItem lastWeaponItem;
        private float lastGroundedLog = -999f;
        private float smoothedSpeed;
        private float lastGroundedAt = -999f;
        private float lastWeaponSync = -999f;
        private MeshFilter weaponFilter;
        private bool wasGrounded;
        private int groundedFlickers;
        // Captured ONCE at spawn, in avatar-local space (adopted from Schedule 1 VR's
        // VRBodyIK, which caches _headLocalOffset rather than reading the live bone).
        // Reading the live head bone every frame fights the walk animation's head sway:
        // the anchor cancels the bob, which slides the whole body around under you.
        private Vector3 headLocalOffset;
        private bool headOffsetCaptured;
        private Transform bowTorso;
        private Vector3 bowLeftShoulder, bowRightShoulder, bowHead;
        private Quaternion upperBodyRest;
        private bool upperBodyRestCaptured;
        private float lastSpawnAttempt = -999f;
        private bool prefabMissingLogged, skeletonDumped;

        internal bool CaptureNetworkPose(VRWorldPose pose)
        {
            return TakeoverActive && avatar != null && playerRoot != null && avatar.activeInHierarchy &&
                !VRLoadFreeze.Active && VRManager.Instance?.HeadTracked == true &&
                pose.Capture(wristSkin?.PoseBones, playerRoot.position);
        }

        internal Transform PickupWrist(bool left) => left ? wristSkin?.LeftWrist : wristSkin?.RightWrist;

        private void Awake() { Instance = this; }

        /// <summary>
        /// Drive the animation parameters ourselves (OnlinePlayer's loops are disabled).
        ///
        /// Decompiled from OnlinePlayer.Animate(), which is the contract the animator
        /// controller was authored against:
        ///     speed = Lerp(speed, Clamp(rb.velocity.magnitude * 0.1f, 0, 1), dt * 10)
        ///     SetBool("Grounded", grounded); SetFloat("FallSpeed", lastFallSpeed); SetFloat("Speed", speed)
        /// "Speed" is NORMALIZED 0..1 and smoothed - not a raw velocity. Feeding it the raw
        /// magnitude (Muck's walk is ~10-20 units/s) pinned the blend tree at maximum.
        /// </summary>
        private void Update()
        {
            // Give the Animator its original pose back before it samples a new frame.
            crouch?.Restore();
            headPose?.Restore();
            if (!TakeoverActive || animator == null || PlayerMovement.Instance == null) return;

            Vector3 v = playerRb != null ? playerRb.velocity : Vector3.zero;

            // Muck's PlayerMovement.grounded FLICKERS: OnCollisionStay sets it true and an
            // Invoke("StopGrounded") clears it, so it drops false for stray frames while you
            // stand still. Vanilla never notices because the local player HAS NO BODY - and
            // note the game never animates from it either: OnlinePlayer ignores the networked
            // grounded flag and does its own Physics.Raycast(pos, down, 2.4f, whatIsGround).
            // Feeding the raw flicker to the animator is what produced the endless idle
            // jump/land cycle (log: clip='Land' with Grounded=True, FallSpeed=0, Speed=0).
            // Hold grounded true for a short window after the last true - the same idea as the
            // game's own delayed StopGrounded.
            if (PlayerMovement.Instance.grounded)
            {
                lastGroundedAt = Time.unscaledTime;
                if (!wasGrounded) groundedFlickers++;
                wasGrounded = true;
            }
            else if (Time.unscaledTime - lastGroundedAt > GROUNDED_COYOTE)
            {
                wasGrounded = false;
            }
            bool grounded = Time.unscaledTime - lastGroundedAt <= GROUNDED_COYOTE;

            // Standing on ground still carries downward velocity from Muck's extra gravity;
            // that must not read as movement.
            if (grounded) v.y = 0f;

            float target = Mathf.Clamp(v.magnitude * SPEED_NORMALIZE, 0f, 1f);
            smoothedSpeed = Mathf.Lerp(smoothedSpeed, target, Time.deltaTime * SPEED_LERP);

            animator.SetFloat(P_SPEED, smoothedSpeed);
            animator.SetBool(P_GROUNDED, grounded);
            animator.SetFloat(P_FALLSPEED, grounded ? 0f : v.y);
        }

        private void LateUpdate()
        {
            if (MuckVRPlugin.VREnabled?.Value != true) { Teardown(); return; }
            if (VRManager.Instance == null || VRManager.Instance.HMD == null) { Teardown(); return; }
            if (PlayerMovement.Instance == null) { Teardown(); return; }

            // Dead: drop the avatar entirely. The game spawns its own ragdoll on death, and our
            // body would otherwise keep standing there tracking your head and hands next to it.
            // Teardown is idempotent, so this is a no-op once it's gone, and the normal spawn
            // path brings the body back by itself on respawn.
            if (LocalPlayerIsDead()) { Teardown(); return; }
            if (avatar == null && TakeoverActive) Teardown();
            if (avatar == null && !InGameSettle.Ready()) return;

            if (avatar == null)
            {
                if (Time.unscaledTime - lastSpawnAttempt < 2f) return;
                lastSpawnAttempt = Time.unscaledTime;
                if (!SpawnAvatar()) return;
            }

            playerRoot = PlayerMovement.Instance.transform;

            FeedNetworkInputs();
            SyncWeapon();
            PlayerStatus status = PlayerStatus.Instance;
            if (status != null)
                armorView?.SyncLocal(avatarPlayer, status.armor, headShadow);
            PlaceBody();
            UpdateCrouch();

            VRManager rig = VRManager.Instance;
            if (rig.HeadTracked && !VRLoadFreeze.Active)
                headPose?.Apply(rig.HMD.rotation);
            else
                headPose?.Restore();
            if (bonesResolved && headShadow == null)
                HideHead();
            bool handsOnly = MuckVRPlugin.AvatarView.Value == VRAvatarView.HandsOnly;
            UpdateLocalArms(rig, handsOnly);
            wristSkin?.UpdateView(avatar.transform, weaponFilter != null ? weaponFilter.transform : null, handsOnly,
                rig.LeftControllerTracked && leftArm?.IsActive == true,
                rig.RightControllerTracked && rightArm?.IsActive == true);
            LogPose();
        }

        private void UpdateCrouch()
        {
            if (crouch == null)
                return;

            VRCalibration calibration = VRCalibration.Instance;
            if (VRLoadFreeze.Active || calibration == null ||
                !calibration.TryGetHeadsetDrop(PlayerMovement.Instance, VRManager.Instance, out float drop))
            {
                crouch.Reset();
                return;
            }

            bool grounded = Time.unscaledTime - lastGroundedAt <= GROUNDED_COYOTE;
            crouch.Apply(avatar.transform, drop, VRManager.Instance.transform.lossyScale.x, grounded, Time.unscaledDeltaTime);
        }

        private void UpdateLocalArms(VRManager rig, bool handsOnly)
        {
            if ((!MuckVRPlugin.LocalArmRig.Value && !handsOnly) || !rig.HeadTracked || VRLoadFreeze.Active)
            {
                twoHandGrip.Reset();
                ResetHeldWeight();
                leftArm?.Suspend();
                rightArm?.Suspend();
                wristSkin?.LeftFingers?.Update(default, 1f);
                wristSkin?.RightFingers?.Update(default, 1f);
                ApplyAuthoredItemMount(Hotbar.Instance?.currentItem);
                return;
            }
            bool grabbedBow = VRBowController.HasGrabbedBow;
            InventoryItem item = grabbedBow ? null : Hotbar.Instance?.currentItem;
            bool backpack = VRBackpack.IsOpen;
            bool takenFromBackpack = VRBackpack.ShowsTakenItem(item);
            bool bow = !backpack && (grabbedBow || VRBowController.OwnsBowInput(item));
            leftArm?.UpdatePose(rig.LeftControllerTracked ? rig.LeftDeviceIndex : -1,
                rig.LeftController, avatar.transform, rShoulder, head);
            rightArm?.UpdatePose(rig.RightDeviceIndex,
                rig.RightController, avatar.transform, lShoulder, head,
                holdBriefTrackingLoss: bow, tracked: rig.RightControllerTracked);
            float blend = FingerPoseBlend();
            bool itemLeft = VRHotbarGrip.HeldInLeftHand && !bow;
            InventoryItem visibleItem = backpack && !takenFromBackpack ? null : item;
            if (!VRBackpack.HeldBy(true) && !itemLeft && (!bow || leftArm?.IsActive != true))
            {
                var input = rig.LeftControllerTracked && leftArm?.IsActive == true ? VRInputManager.Instance : null;
                ApplyFingers(wristSkin?.LeftFingers, input, true, rig.LeftDeviceIndex, !VRPhysicalPickup.IsHoldingLeft, blend);
            }
            if (!VRBackpack.HeldBy(false))
                UpdateRightGrip(itemLeft ? null : visibleItem, bow, rig.RightControllerTracked, rig.RightDeviceIndex, blend);
            if (itemLeft && visibleItem != null && TryMountLeftHotbarItem(visibleItem, out VRHandFingers.Grip leftGrip))
            {
                wristSkin?.LeftFingers?.Update(leftGrip, blend);
                gripMounted = true;
            }
            if (backpack)
                VRBackpack.PoseHandle(this, rig.transform.lossyScale.x);
            bool leftCarrying = VRPhysicalPickup.IsHoldingLeft;
            bool rightCarrying = VRPhysicalPickup.IsHoldingRight;
            bool holderCarrying = itemLeft ? leftCarrying : rightCarrying;
            bool oppositeCarrying = itemLeft ? rightCarrying : leftCarrying;
            MeshFilter held = !bow && !holderCarrying ? GetVisibleWeaponMeshFilter(visibleItem) : null;
            if (held != null)
            {
                if (!backpack && !oppositeCarrying)
                    ApplySupportGrip(held, itemLeft);
                ApplyHeldWeight(held, visibleItem, itemLeft);
            }
        }

        private static float FingerPoseBlend() => 1f - Mathf.Exp(-Time.unscaledDeltaTime / .06f);

        private void UpdateRightGrip(InventoryItem item, bool bow, bool tracked, int device, float blend)
        {
            VRHandFingers fingers = wristSkin?.RightFingers;
            if (!bow && tracked && TryMountHotbarItem(item, out VRHandFingers.Grip grip))
            {
                fingers?.Update(grip, blend);
                gripMounted = true;
                return;
            }

            ApplyAuthoredItemMount(item);
            bool empty = item == null || (bow && !VRBowController.RightHandHasArrow);
            var input = empty && tracked && rightArm?.IsActive == true ? VRInputManager.Instance : null;
            ApplyFingers(fingers, input, false, device, !VRPhysicalPickup.IsHoldingRight, blend);
        }

        private static void ApplyFingers(VRHandFingers fingers, VRInputManager input, bool left, int device,
            bool allowTracking, float blend)
        {
            if (fingers == null)
                return;
            if (allowTracking && input != null && input.TryGetTrackedFingers(left, device, out var sample))
            {
                fingers.UpdateTracked(sample, blend);
                return;
            }

            Vector2 curl = (left ? input?.LeftFingerCurl : input?.RightFingerCurl) ?? Vector2.zero;
            bool thumb = (left ? input?.LeftThumbOnStick : input?.RightThumbOnStick) == true;
            fingers.UpdateEmpty(curl, thumb, blend);
        }

        private bool TryMountHotbarItem(InventoryItem item, out VRHandFingers.Grip grip)
        {
            grip = default;
            Transform wrist = wristSkin?.RightWrist;
            MeshFilter held = GetVisibleWeaponMeshFilter(item);
            if (wrist == null || rightArm?.IsActive != true || held == null || held.sharedMesh == null)
                return false;

            VRWeaponGripGeometry handle = VRWeaponGripGeometry.ForMesh(held.sharedMesh, Application.dataPath);
            if (handle != null)
            {
                held.transform.localScale = authoredWeaponScale;
                grip = handle.Mount(held.transform, authoredWeaponRotation, wrist, wristSkin.RightPalmSurfacePosition,
                    item.rotationOffset, item.scale);
                return true;
            }
            if (!VRWeaponGripGeometry.IsLoose(item, held.sharedMesh) || !TryGetPickupPalm(false, out VRPickupPalm palm))
                return false;

            held.transform.localScale = authoredWeaponScale;
            grip = VRWeaponGripGeometry.MountLoose(held, authoredWeaponRotation, wrist, palm,
                item.rotationOffset, item.scale, Application.dataPath);
            return true;
        }

        private bool TryMountLeftHotbarItem(InventoryItem item, out VRHandFingers.Grip grip)
        {
            grip = default;
            MeshFilter held = GetVisibleWeaponMeshFilter(item);
            if (held == null || held.sharedMesh == null || !TryGetPickupPalm(true, out VRPickupPalm palm))
                return false;

            Transform wrist = wristSkin.LeftWrist;
            Transform prop = held.transform;
            prop.localScale = authoredWeaponScale;
            Mesh mesh = held.sharedMesh;
            float authored = item.scale > 0f ? item.scale : 1f;
            VRWeaponGripGeometry handle = VRWeaponGripGeometry.ForMesh(mesh, Application.dataPath);
            if (handle != null)
            {
                prop.localScale *= authored;
                Quaternion rotation = handle.HandOrientation(palm.EquippedRotation, item.rotationOffset, left: true);
                Pose pose = handle.FitPickup(palm, prop.lossyScale, rotation);
                prop.SetPositionAndRotation(pose.position, pose.rotation);
                grip = new VRHandFingers.Grip(wrist.InverseTransformPoint(prop.TransformPoint(handle.PickupCenter)),
                    wrist.InverseTransformDirection(prop.rotation * handle.ShaftAxis),
                    handle.GripRadius * prop.lossyScale.x / wrist.lossyScale.x);
                return true;
            }

            Vector3 mirror = new Vector3(-1f, 1f, 1f);
            Quaternion nominal = palm.EquippedRotation * Quaternion.Euler(item.rotationOffset);
            Quaternion inHand = Quaternion.LookRotation(Vector3.Scale(nominal * Vector3.forward, mirror),
                Vector3.Scale(nominal * Vector3.up, mirror));
            prop.localScale *= Mathf.Min(authored, palm.LooseItemScale(mesh.bounds, prop.lossyScale));
            Vector3[] vertices = VRWeaponGripGeometry.ReadLooseVertices(mesh, Application.dataPath);
            float depth = VRPickupPalm.SupportDepth(mesh.bounds, prop.lossyScale, inHand, vertices);
            Vector3 center = palm.Surface + palm.Normal * depth;
            prop.rotation = palm.Rotation * inHand;
            prop.position = center - prop.TransformVector(mesh.bounds.center);
            Vector3 inWrist = wrist.InverseTransformPoint(center);
            grip = new VRHandFingers.Grip(inWrist, Vector3.Distance(wrist.InverseTransformPoint(palm.Surface), inWrist));
            return true;
        }

        private void RestoreAuthoredWeaponMount()
        {
            if (gripMounted && weaponFilter != null)
            {
                weaponFilter.transform.localPosition = authoredWeaponPosition;
                weaponFilter.transform.localRotation = authoredWeaponRotation;
                weaponFilter.transform.localScale = authoredWeaponScale;
            }
            gripMounted = false;
        }

        private void CaptureLocalArmRig()
        {
            weaponFilter = online.weapon != null ? online.weapon.GetComponent<MeshFilter>() : null;
            if (weaponFilter == null)
                return;
            CaptureWeaponMount();
            if (lShoulder == null)
                return;
            VRManager rig = VRManager.Instance;
            try
            {
                wristSkin = VRStockWristSkin.Attach(avatar.transform, lForearm, lTip, rForearm, rTip, Application.dataPath);
                crouch = wristSkin?.CreateCrouch();
            }
            catch (System.Exception exception)
            {
                VRDiag.Warn(DiagCat.Body, $"[VR Body] Independent wrists unavailable: {exception.Message}");
            }
            VRLocalArmRig.CreatePair(avatar.transform, lShoulder, lForearm, lTip, rShoulder, rForearm, rTip,
                weaponFilter.transform, rig.LeftController, rig.RightController, wristSkin, out leftArm, out rightArm);
            VRDiag.Info(DiagCat.Body,
                $"[VR Body] Stock arm tracking: left={leftArm != null}, right={rightArm != null}, independent wrists={wristSkin != null}.");
        }

        private void CaptureWeaponMount()
        {
            authoredWeaponPosition = weaponFilter.transform.localPosition;
            authoredWeaponRotation = weaponFilter.transform.localRotation;
            authoredWeaponScale = weaponFilter.transform.localScale;
        }

        private float AuthoredWeaponWorldScale()
        {
            // The opposite hand can still carry a pickup while a compact hotbar
            // item is equipped. Use the unchanged size of the native socket.
            if (weaponFilter == null)
                return 0f;
            Transform parent = weaponFilter.transform.parent;
            Vector3 authoredRight = authoredWeaponRotation * (Vector3.right * authoredWeaponScale.x);
            return parent != null ? parent.TransformVector(authoredRight).magnitude : authoredRight.magnitude;
        }

        private void ApplyAuthoredItemMount(InventoryItem item)
        {
            RestoreAuthoredWeaponMount();
            if (weaponFilter == null || item == null || item.type == InventoryItem.ItemType.Bow)
                return;

            weaponFilter.transform.localRotation = authoredWeaponRotation * Quaternion.Euler(item.rotationOffset);
            weaponFilter.transform.localScale = authoredWeaponScale * (item.scale > 0f ? item.scale : 1f);
            gripMounted = true;
        }

        // ------------------------------------------------------------------ spawn

        /// <summary>
        /// Is the local player dead? PlayerManager.dead is the game's own public flag - the same
        /// one ChatBox reads to grey out dead players - looked up via the static
        /// GameManager.players by LocalClient.instance.myId. PlayerStatus.dead would be the more
        /// direct answer but it's private, so hp is a backstop in case the networked flag lags;
        /// maxHp is checked too so a not-yet-initialised status can't read as dead.
        /// </summary>
        private static bool LocalPlayerIsDead()
        {
            var lc = LocalClient.instance;
            if (lc != null && GameManager.players != null)
            {
                PlayerManager pm;
                if (GameManager.players.TryGetValue(lc.myId, out pm) && pm != null && pm.dead)
                    return true;
            }

            var st = PlayerStatus.Instance;
            if (st != null && st.maxHp > 0 && st.hp <= 0f) return true;

            return false;
        }

        /// <summary>
        /// Reports which stock renderers expose CPU-side mesh data.
        /// </summary>
        private string MeshReadabilityReport()
        {
            if (avatar == null) return "no avatar";
            var sb = new System.Text.StringBuilder();
            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null) continue;
                sb.Append($"{smr.name}/'{smr.sharedMesh.name}': readable={smr.sharedMesh.isReadable}, " +
                          $"verts={smr.sharedMesh.vertexCount}, bones={(smr.bones != null ? smr.bones.Length : 0)}; ");
            }
            return sb.Length > 0 ? sb.ToString().Trim() : "no skinned meshes found";
        }

        private bool SpawnAvatar()
        {
            var gm = GameManager.instance;
            if (gm == null || gm.playerPrefab == null)
            {
                if (!prefabMissingLogged)
                {
                    prefabMissingLogged = true;
                    VRDiag.Warn(DiagCat.Body,
                        $"[VR Body] Cannot spawn avatar: GameManager.instance present={(gm != null)}, playerPrefab present={(gm != null && gm.playerPrefab != null)}.");
                }
                return false;
            }

            playerRoot = PlayerMovement.Instance.transform;
            avatar = Instantiate(gm.playerPrefab, playerRoot.position, Quaternion.identity);
            avatar.name = "MuckVR_LocalAvatar";

            online = avatar.GetComponentInChildren<OnlinePlayer>(true);
            animator = avatar.GetComponentInChildren<Animator>(true);
            if (online == null || animator == null)
            {
                VRDiag.Error(DiagCat.Body,
                    $"[VR Body] Avatar missing required components (OnlinePlayer={online != null}, Animator={animator != null}) - destroying.");
                Destroy(avatar); avatar = null; return false;
            }

            // Must be OnlinePlayer's OWN rigidbody - that's the one Animate() reads velocity from.
            avatarRb = online.GetComponent<Rigidbody>() ?? avatar.GetComponentInChildren<Rigidbody>(true);
            playerRb = PlayerMovement.Instance.GetComponent<Rigidbody>();

            MakeLocalOnly();
            avatarPlayer = online.GetComponent<PlayerManager>();
            armorView = new VRAvatarArmor(online.armor);

            // Start where the player is: OnlinePlayer lerps from its current position toward
            // desiredPos, so without this it would visibly slide in from the spawn point.
            // OnlinePlayer is disabled, but keep its state coherent for anything that inspects it.
            online.desiredPos = avatar.transform.position;

            bonesResolved = ResolveBones();
            CaptureLocalArmRig();
            try
            {
                headShadow = VRLocalHeadShadow.Attach(avatar.transform, head, online.armor);
            }
            catch (System.Exception exception)
            {
                VRDiag.Warn(DiagCat.Body, $"[VR Body] Local head shadow unavailable: {exception.Message}");
            }
            bodyYaw = GetTrackedBodyYaw();
            TakeoverActive = true;

            // Cache rest poses before any animation plays.
            if (head != null)
            {
                headPose = new VRAvatarHeadPose(head, avatar.transform, head.rotation);
                headLocalOffset = avatar.transform.InverseTransformPoint(head.position);
                headOffsetCaptured = true;
                if (rShoulder != null && lShoulder != null && rShoulder.parent == lShoulder.parent)
                {
                    // Follow the posed torso without using shoulders moved by arm IK.
                    bowTorso = rShoulder.parent;
                    bowRightShoulder = rShoulder.localPosition;
                    bowLeftShoulder = lShoulder.localPosition;
                    bowHead = bowTorso.InverseTransformPoint(head.position);
                }
            }
            if (online.upperBody != null)
            {
                upperBodyRest = online.upperBody.localRotation;
                upperBodyRestCaptured = true;
            }

            VRDiag.Block(DiagCat.Body, DiagLevel.Info, "VR Body: local visual copy of the stock multiplayer avatar",
                VRDiag.F("Prefab", gm.playerPrefab.name),
                VRDiag.F("Renderers", avatar.GetComponentsInChildren<Renderer>(true).Length),
                VRDiag.F("OnlinePlayer", "disabled; local VR body drives the animator and held item"),
                VRDiag.F("Bones resolved", bonesResolved),
                VRDiag.F("Visual crouch", crouch != null),
                VRDiag.F("Position", VRDiag.V3(avatar.transform.position)),
                VRDiag.F("Head anchor", MuckVRPlugin.FullBodyAnchorHead ? "ON (head bone -> HMD)" : "OFF (root -> player)"),
                VRDiag.F("Torso pitch", MuckVRPlugin.FullBodyTorsoPitch ? "ON" : "OFF (body stays upright)"),
                VRDiag.F("Geometry", GeometryReport()),
                VRDiag.F("Stock mesh readability", MeshReadabilityReport()));
            return true;
        }

        /// <summary>
        /// Strip only what makes the clone interact with the world; keep everything that makes
        /// it LOOK right. Colliders go (it must never block your hits, push you, or be targeted
        /// by mobs), so the rigidbody is forced kinematic - a non-kinematic body with no
        /// colliders would fall through the world forever.
        /// </summary>
        private void MakeLocalOnly()
        {
            int colliders = 0;
            foreach (var col in avatar.GetComponentsInChildren<Collider>(true)) { Destroy(col); colliders++; }

            foreach (var rb in avatar.GetComponentsInChildren<Rigidbody>(true))
            {
                rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
                rb.isKinematic = true;   // gravity can't drag it down
                rb.useGravity = false;
                rb.detectCollisions = false;
            }

            // Force the animator to always evaluate. Straight out of Schedule 1 VR's
            // MakeViewmodelVisible ("Keep Animator running... our LateUpdate IK overrides arms
            // AFTER the Animator runs"). Unity's default cullingMode is CullUpdateTransforms,
            // which gates the animator's transform writes on RENDERER VISIBILITY - and this mod
            // renders each eye with manual camera.Render() calls, which is exactly the case
            // where Unity's visibility bookkeeping is unreliable. A culled animator freezes the
            // rig, so the body would animate or not depending on what the engine thinks it can
            // see. AlwaysAnimate removes that whole class of problem.
            foreach (var an in avatar.GetComponentsInChildren<Animator>(true))
            {
                an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                an.speed = 1f;
            }

            // Run OnlinePlayer.Start() ourselves BEFORE disabling it. This is the whole reason
            // held items stopped appearing.
            //
            // Decompiled, Start() is:
            //     grounded = true;
            //     filter   = weapon.GetComponent<MeshFilter>();
            //     renderer = weapon.GetComponent<MeshRenderer>();
            // filter/renderer are NOT inspector references - they're wired up in Start. But we
            // disable this component in the same frame as Instantiate, and Unity never calls
            // Start on a component that was disabled before its first frame. So they stayed
            // null forever and UpdateWeapon died on its first line (filter.mesh = ...), which
            // is why items showed in the early builds (OnlinePlayer was still enabled then) and
            // stopped the moment we disabled it.
            //
            // Invoking Start directly is deterministic - no waiting a frame and hoping. It only
            // assigns those two references and sets grounded (which we override anyway), so it
            // cannot restart any of the loops we're disabling.
            try
            {
                var start = typeof(OnlinePlayer).GetMethod("Start",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (start != null)
                {
                    start.Invoke(online, null);
                    VRDiag.Info(DiagCat.Body, "[VR Body] Ran OnlinePlayer.Start() manually - held-item mesh refs (filter/renderer) are wired.");
                }
                else
                {
                    VRDiag.Warn(DiagCat.Body, "[VR Body] OnlinePlayer.Start() not found - held items will not appear (game update changed it?).");
                }
            }
            catch (System.Exception e)
            {
                VRDiag.Warn(DiagCat.Body, $"[VR Body] OnlinePlayer.Start() failed ({e.GetType().Name}) - held items may not appear.");
            }

            // Turn OFF OnlinePlayer's message loops. Its Update/FixedUpdate/LateUpdate exist to
            // interpolate a REMOTE player from network packets, and every one of them fought us:
            //   - FixedUpdate: rb.MovePosition toward desiredPos, tugging against our placement
            //   - Update: ground raycast + Animate() + Sfx() + FootSteps(). Sfx reads
            //     rb.velocity on a body we teleport every frame, so PhysX reported huge
            //     implicit velocities and it fired the landing smoke while standing still.
            //   - LateUpdate: writes upperBody.localRotation, dragging the shoulders (and our
            //     IK'd hands) off target.
            // We already drive position, rotation, and every animator parameter ourselves, so
            // none of it is needed. Disabling a MonoBehaviour does NOT stop us calling its
            // methods directly - UpdateWeapon() still works, which is the one piece we want.
            // The body is still the game's multiplayer body: same prefab, same mesh, same
            // animator controller, same weapon code. It just isn't pretending to be networked.
            // Bonus: no duplicate footstep/smoke FX, since the real player already emits those.
            online.enabled = false;

            // Nameplate + hp bar: other-player UI. Disable the canvas, not the hpBar transform
            // itself - OnlinePlayer.Update writes hpBar.localScale every frame.
            foreach (var c in avatar.GetComponentsInChildren<Canvas>(true))
                c.gameObject.SetActive(false);

            // Something is re-posing the arm bones after our LateUpdate - rotation writes do
            // not survive while position writes do. List every behaviour riding on this avatar
            // so the culprit can't hide. The Animator's settings decide whether it can clobber
            // us, so report those too.
            var sb = new System.Text.StringBuilder();
            foreach (var mb in avatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                sb.Append($"{mb.GetType().Name}(on '{mb.gameObject.name}', enabled={mb.enabled}) ");
            }
            foreach (var an in avatar.GetComponentsInChildren<Animator>(true))
            {
                sb.Append($"| Animator(on '{an.gameObject.name}', enabled={an.enabled}, ");
                sb.Append($"updateMode={an.updateMode}, culling={an.cullingMode}, ");
                sb.Append($"rootMotion={an.applyRootMotion}, controller='{(an.runtimeAnimatorController != null ? an.runtimeAnimatorController.name : "none")}') ");
            }
            VRDiag.Info(DiagCat.Body,
                $"[VR Body] Local-only conversion: destroyed {colliders} colliders, forced rigidbodies kinematic, disabled nameplate canvases, OnlinePlayer disabled.\n" +
                $"  Behaviours still on the avatar: {sb}");
        }

        private void OnDestroy() => Teardown();

        private void Teardown()
        {
            twoHandGrip.Reset();
            ResetHeldWeight();
            VRHeldMeshShape.Clear();
            leftArm?.Suspend();
            rightArm?.Suspend();
            RestoreAuthoredWeaponMount();
            leftArm = null;
            rightArm = null;
            crouch?.Reset();
            crouch = null;
            headPose?.Restore();
            headPose = null;
            headShadow?.Dispose();
            headShadow = null;
            armorView?.Dispose();
            armorView = null;
            avatarPlayer = null;
            wristSkin?.Dispose();
            wristSkin = null;
            if (avatar != null)
            {
                Destroy(avatar);
                VRDiag.Info(DiagCat.Body, "[VR Body] Local avatar destroyed (full body inactive).");
            }
            avatar = null; online = null; animator = null; avatarRb = null; playerRb = null; weaponFilter = null;
            lastSpawnAttempt = -999f;   // so the body comes straight back on respawn
            headOffsetCaptured = false; upperBodyRestCaptured = false;
            bowTorso = null;
            bonesResolved = false; TakeoverActive = false; lastWeaponId = -999;
            lastWeaponItem = null;
            lastWeaponSync = -999f;
        }

        // ------------------------------------------------------------------ drive as the network would

        /// <summary>
        /// Track your head yaw. (Position, animation, and the weapon are driven elsewhere;
        /// OnlinePlayer's own loops are disabled - see MakeLocalOnly.)
        /// </summary>
        private void FeedNetworkInputs()
        {
            float hmdYaw = GetTrackedBodyYaw();
            float deadzone = MuckVRPlugin.FullBodyYawDeadzone;
            if (deadzone <= 0.01f)
            {
                bodyYaw = hmdYaw;   // rigid 1:1 lock
            }
            else
            {
                float delta = Mathf.DeltaAngle(bodyYaw, hmdYaw);
                if (Mathf.Abs(delta) > deadzone)
                {
                    float step = BODY_YAW_TURN_SPEED * Time.deltaTime;
                    bodyYaw = Mathf.MoveTowardsAngle(bodyYaw, hmdYaw,
                        Mathf.Min(step, Mathf.Abs(delta) - deadzone + step));
                }
            }

            // Torso pitch is ours to apply now. Off by default: bending the torso with your
            // head swings the body out from under you in VR.
            if (online.upperBody != null && upperBodyRestCaptured)
            {
                if (MuckVRPlugin.FullBodyTorsoPitch)
                {
                    float pitch = VRManager.Instance.HMD.eulerAngles.x;
                    if (pitch > 180f) pitch -= 360f;
                    online.upperBody.localRotation = upperBodyRest * Quaternion.Euler(pitch, 0f, 0f);
                }
                else
                {
                    online.upperBody.localRotation = upperBodyRest;
                }
            }
        }

        private float GetTrackedBodyYaw()
        {
            VRManager rig = VRManager.Instance;
            if (!rig.HeadTracked)
                return bodyYaw;
            Vector3 forward = VRCameraController.HeadPlanarForward(rig.HMD.rotation);
            return forward.sqrMagnitude > Mathf.Epsilon
                ? Quaternion.LookRotation(forward, Vector3.up).eulerAngles.y : bodyYaw;
        }

        /// <summary>
        /// Position the body directly (no lerp lag), anchored by the head bone so your headset
        /// is where the model's head is. Runs after the Animator has posed the rig, so the
        /// (HMD - head) shift is exact for this frame.
        /// </summary>
        private void PlaceBody()
        {
            Vector3 offset = ParseVec(MuckVRPlugin.FullBodyPositionOffset);

            avatar.transform.SetPositionAndRotation(
                playerRoot.position + offset, Quaternion.Euler(0f, bodyYaw, 0f));

            bool anchorHead = headOffsetCaptured &&
                (MuckVRPlugin.FullBodyAnchorHead);
            if (!anchorHead) return;

            // Place the body so its head REST position lands under the headset - horizontally.
            //
            // Y is deliberately untouched: OnlinePlayer.Update grounds itself with a 2.4-unit
            // downward raycast from the root, and Muck's player root already sits ~1.9 units
            // above ground. Anchoring Y lifted it past that budget, so grounded went false
            // forever and the avatar played the jump animation nonstop.
            //
            // Using the CACHED rest offset (not the live bone) keeps the walk animation's head
            // sway from being cancelled out - otherwise the body slides around beneath you.
            // Both ideas are lifted from Schedule 1 VR's VRBodyIK.
            Quaternion bodyRot = avatar.transform.rotation;
            Vector3 rotatedHeadOffset = bodyRot * headLocalOffset;

            // Your eyes sit at the FRONT of your head, not on the neck, so a body centred on the
            // headset intersects your view. Push it back a little. (S1VR uses a fixed -0.15 m;
            // ours is scaled into game units by the rig's world scale.)
            float rigScale = VRManager.Instance.transform.lossyScale.x;
            float pushBack = MuckVRPlugin.FullBodyHeadPushBack * Mathf.Max(rigScale, 0.001f);
            Vector3 push = bodyRot * new Vector3(0f, 0f, -pushBack);

            Vector3 hmd = VRManager.Instance.HMD.position;
            avatar.transform.position = new Vector3(
                hmd.x - rotatedHeadOffset.x + push.x,
                avatar.transform.position.y,          // capsule height - never anchored
                hmd.z - rotatedHeadOffset.z + push.z);
        }

        private void LogPose()
        {
            float rigScale = VRManager.Instance.transform.lossyScale.x;
            // Always-on (throttled) trace. Both open bugs are invisible from the outside, so
            // report the two things that settle them: the animation clip the Animator is
            // ACTUALLY playing, and whether each arm's solve is landing on the controller.
            if (Time.unscaledTime - lastGroundedLog > 3f)
            {
                lastGroundedLog = Time.unscaledTime;
                Vector3 pv = playerRb != null ? playerRb.velocity : Vector3.zero;
                string clip = "(none)";
                try
                {
                    var info = animator.GetCurrentAnimatorClipInfo(0);
                    if (info != null && info.Length > 0 && info[0].clip != null) clip = info[0].clip.name;
                }
                catch { }

                VRDiag.Info(DiagCat.Body,
                    $"[VR Body] clip='{clip}' | animator: Speed={animator.GetFloat(P_SPEED):0.00} " +
                    $"Grounded={animator.GetBool(P_GROUNDED)} FallSpeed={animator.GetFloat(P_FALLSPEED):0.00} | " +
                    $"player: grounded={PlayerMovement.Instance.grounded} (raw flickers so far={groundedFlickers}) vel={VRDiag.V3(pv)} | " +
                    $"OnlinePlayer.enabled={online.enabled} | Visual pelvis drop={(crouch?.PelvisDrop ?? 0f) / rigScale:0.000} m | " +
                    $"Tracked grip error L={leftArm?.GripReport(rigScale) ?? "unavailable"} " +
                    $"R={rightArm?.GripReport(rigScale) ?? "unavailable"}");
            }
        }

        /// <summary>Render the exact hotbar stack on the local avatar.</summary>
        private void SyncWeapon()
        {
            if (online == null) return;

            var item = VRBowController.HasGrabbedBow ? null : Hotbar.Instance?.currentItem;
            int id = item != null ? item.id : NO_WEAPON_ID;
            bool changed = id != lastWeaponId || item != lastWeaponItem;
            if (!changed && Time.unscaledTime - lastWeaponSync < 1f) return;
            if (changed)
                twoHandGrip.Reset();
            lastWeaponSync = Time.unscaledTime;
            lastWeaponId = id;
            lastWeaponItem = item;

            // OnlinePlayer.UpdateWeapon resolves a network ID through the world
            // registry. The local hotbar already has its mesh and material.
            online.currentWeaponId = id;
            if (weaponFilter == null)
            {
                weaponFilter = online.weapon != null ? online.weapon.GetComponent<MeshFilter>() :
                    rTip != null ? rTip.GetComponentInChildren<MeshFilter>(true) : null;
                if (weaponFilter != null)
                    CaptureWeaponMount();
            }
            if (weaponFilter == null)
                return;
            if (weaponFilter.sharedMesh != (item != null ? item.mesh : null))
                weaponFilter.sharedMesh = item != null ? item.mesh : null;
            if (item != null && animator != null)
                animator.SetFloat("AnimationSpeed", item.attackSpeed);

            if (!weaponFilter.gameObject.activeSelf)
                weaponFilter.gameObject.SetActive(true);
            var renderer = weaponFilter.GetComponent<MeshRenderer>();
            if (renderer != null)
            {
                if (item != null && renderer.sharedMaterial != item.material)
                    renderer.sharedMaterial = item.material;
                renderer.enabled = true;
            }
            if (changed)
            {
                string mesh = weaponFilter.sharedMesh != null ? weaponFilter.sharedMesh.name : "none";
                VRDiag.Info(DiagCat.Body, $"[VR Body] Held item -> id={id} ('{(item != null ? item.name : "empty hand")}') | mesh='{mesh}'.");
            }
        }

        private void HideHead()
        {
            head.localScale = Vector3.one * 0.0001f;
        }

        private bool ResolveBones()
        {
            if (!skeletonDumped)
            {
                skeletonDumped = true;
                VRDiag.Block(DiagCat.Body, DiagLevel.Verbose, "Avatar skeleton (reference for Player.FullBodyBoneOverrides)",
                    VRDiag.F("Animator", animator.name + (animator.isHuman ? " (humanoid)" : " (generic)")),
                    VRDiag.F("Tree", VRDiag.Tree(animator.transform, maxDepth: 10)));
            }

            var o = ParseOverrides();
            if (o.Count > 0)
            {
                head      = FindExact(animator.transform, Get(o, "Head"));
                lShoulder = FindExact(animator.transform, Get(o, "LUpperArm"));
                lForearm  = FindExact(animator.transform, Get(o, "LLowerArm"));
                lTip      = FindExact(animator.transform, Get(o, "LHand"));
                rShoulder = FindExact(animator.transform, Get(o, "RUpperArm"));
                rForearm  = FindExact(animator.transform, Get(o, "RLowerArm"));
                rTip      = FindExact(animator.transform, Get(o, "RHand"));
            }
            else if (animator.isHuman)
            {
                head      = animator.GetBoneTransform(HumanBodyBones.Head);
                lShoulder = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                lForearm  = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                lTip      = animator.GetBoneTransform(HumanBodyBones.LeftHand);
                rShoulder = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                rForearm  = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                rTip      = animator.GetBoneTransform(HumanBodyBones.RightHand);
            }
            else
            {
                head = FindBone(animator.transform, HEAD_NAMES) ?? FindHeuristic(animator.transform, "head", ' ');
                lShoulder = FindBone(animator.transform, L_SHOULDER) ?? FindHeuristic(animator.transform, "upper", 'L');
                rShoulder = FindBone(animator.transform, R_SHOULDER) ?? FindHeuristic(animator.transform, "upper", 'R');
                // Walk the chain instead of guessing names: whatever hangs off the shoulder is
                // the forearm, and its "_end" leaf is the fingertip. This is what makes the
                // difference between putting your PALM on the controller and your ELBOW.
                ResolveArmChain(lShoulder, out lForearm, out lTip);
                ResolveArmChain(rShoulder, out rForearm, out rTip);
            }

            bool armsOk = lShoulder && lForearm && rShoulder && rForearm;
            bool ok = head && armsOk;

            VRDiag.Block(DiagCat.Body, ok ? DiagLevel.Info : DiagLevel.Warn,
                ok ? "VR Body: arm chain resolved (upper arm -> forearm/hand -> fingertip)"
                   : "VR Body: bone resolution INCOMPLETE - body shows, but head-hide/IK are limited. Use the skeleton dump with Player.FullBodyBoneOverrides.",
                VRDiag.F("Head", ObjectInspector.BoneReport(head, "Head")),
                VRDiag.F("L upper arm", ObjectInspector.BoneReport(lShoulder, "L upper arm")),
                VRDiag.F("L forearm/hand (origin = ELBOW)", ObjectInspector.BoneReport(lForearm, "L forearm")),
                VRDiag.F("L fingertip", lTip != null ? ObjectInspector.BoneReport(lTip, "L tip") : "none - palm placement will be approximate"),
                VRDiag.F("R upper arm", ObjectInspector.BoneReport(rShoulder, "R upper arm")),
                VRDiag.F("R forearm/hand (origin = ELBOW)", ObjectInspector.BoneReport(rForearm, "R forearm")),
                VRDiag.F("R fingertip", rTip != null ? ObjectInspector.BoneReport(rTip, "R tip") : "none - palm placement will be approximate"));

            return head != null;
        }

        /// <summary>
        /// Follow the arm down from the shoulder. Blender exports a leaf "_end" marker for every
        /// bone tip, so the chain reads Shoulder.L -> Hand.L -> Hand.L_end: the first real child
        /// is the forearm (its origin is the elbow), and the "_end" leaf marks the fingertips.
        /// Children like "Weapon (1)" under Hand.R are skipped.
        /// </summary>
        private static void ResolveArmChain(Transform shoulder, out Transform forearm, out Transform tip)
        {
            forearm = null; tip = null;
            if (shoulder == null) return;

            for (int i = 0; i < shoulder.childCount; i++)
            {
                var c = shoulder.GetChild(i);
                if (c.name.EndsWith("_end")) continue;
                forearm = c;
                break;
            }
            if (forearm == null) return;

            for (int i = 0; i < forearm.childCount; i++)
            {
                var c = forearm.GetChild(i);
                if (c.name.EndsWith("_end")) { tip = c; return; }
            }
        }

        /// <summary>Sizes that decide whether the body can physically line up with you.</summary>
        private string GeometryReport()
        {
            if (head == null) return "head bone unresolved";
            var sb = new System.Text.StringBuilder();
            float upperLen = (lShoulder != null && lForearm != null)
                ? Vector3.Distance(lShoulder.position, lForearm.position) : -1f;
            Transform reachEnd = wristSkin != null ? wristSkin.LeftWrist : lTip;
            float foreLen = (lForearm != null && reachEnd != null)
                ? Vector3.Distance(lForearm.position, reachEnd.position) : -1f;
            float rigScale = VRManager.Instance != null ? VRManager.Instance.transform.lossyScale.x : 1f;
            sb.Append($"model head above root = {(head.position.y - avatar.transform.position.y):0.###} units; ");
            sb.Append($"upper arm = {upperLen:0.###}, forearm = {foreLen:0.###}, full reach = {(upperLen + foreLen):0.###} units ");
            sb.Append($"(~{(upperLen + foreLen) / Mathf.Max(rigScale, 0.001f):0.###} m at rigScale {rigScale:0.###}); ");
            sb.Append($"HMD - head at spawn = {VRDiag.V3(VRManager.Instance.HMD.position - head.position)}");
            return sb.ToString();
        }

        public string DiagReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"VRBodyController: takeover={TakeoverActive} bonesResolved={bonesResolved} bodyYaw={bodyYaw:0.#} weaponId={lastWeaponId}");
            sb.AppendLine($"  Avatar: {(avatar != null ? VRDiag.Ctx(avatar) : "none spawned")}");
            if (online != null)
                sb.AppendLine($"  OnlinePlayer.enabled={online.enabled} (we drive position/animation/weapon ourselves)");
            sb.AppendLine($"  Animator: {(animator != null ? ObjectInspector.DescribeAnimator(animator) : "null")}");
            sb.AppendLine("  " + ObjectInspector.BoneReport(head, "Head"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(lShoulder, "L.UpperArm"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(lForearm, "L.Forearm (origin=elbow)"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(lTip, "L.Fingertip"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(rShoulder, "R.UpperArm"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(rForearm, "R.Forearm (origin=elbow)"));
            sb.AppendLine("  " + ObjectInspector.BoneReport(rTip, "R.Fingertip"));
            sb.AppendLine($"  Stock arm tracking: left={leftArm?.IsActive == true}, right={rightArm?.IsActive == true}, independent wrists={wristSkin != null}");
            float rigScale = VRManager.Instance != null ? VRManager.Instance.transform.lossyScale.x : 1f;
            sb.AppendLine($"  Tracked grip error L={leftArm?.GripReport(rigScale) ?? "unavailable"} R={rightArm?.GripReport(rigScale) ?? "unavailable"}");
            if (avatar != null && PlayerMovement.Instance != null)
                sb.AppendLine($"  Avatar pos={VRDiag.V3(avatar.transform.position)} player pos={VRDiag.V3(PlayerMovement.Instance.transform.position)}");
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ helpers

        private static Transform FindBone(Transform root, string[] names)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                foreach (var n in names)
                    if (t.name == n) return t;
            return null;
        }

        private static Transform FindExact(Transform root, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        private static Transform FindHeuristic(Transform root, string part, char side)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if (!SideMatches(n, side)) continue;
                bool hit =
                    part == "head"  ? n.Contains("head") :
                    part == "hand"  ? (n.Contains("hand") || n.Contains("wrist")) :
                    part == "upper" ? (n.Contains("shoulder") || n.Contains("upper") ||
                                       (n.Contains("arm") && !n.Contains("forearm"))) : false;
                if (hit) return t;
            }
            return null;
        }

        private static bool SideMatches(string lower, char side)
        {
            bool hasL = lower.Contains("left")  || lower.EndsWith(".l") || lower.EndsWith("_l") || lower.EndsWith(" l");
            bool hasR = lower.Contains("right") || lower.EndsWith(".r") || lower.EndsWith("_r") || lower.EndsWith(" r");
            if (side == 'L') return hasL && !hasR;
            if (side == 'R') return hasR && !hasL;
            return !hasL && !hasR;
        }

        private static System.Collections.Generic.Dictionary<string, string> ParseOverrides()
        {
            var d = new System.Collections.Generic.Dictionary<string, string>();
            string raw = MuckVRPlugin.FullBodyBoneOverrides;
            if (string.IsNullOrEmpty(raw)) return d;
            foreach (var pair in raw.Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) d[pair.Substring(0, eq).Trim()] = pair.Substring(eq + 1).Trim();
            }
            return d;
        }

        private static string Get(System.Collections.Generic.Dictionary<string, string> d, string k)
            => d.TryGetValue(k, out var v) ? v : null;

        private static Vector3 ParseVec(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return Vector3.zero;
            var p = raw.Split(',');
            if (p.Length != 3) return Vector3.zero;
            float x, y, z;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            float.TryParse(p[0], System.Globalization.NumberStyles.Float, ci, out x);
            float.TryParse(p[1], System.Globalization.NumberStyles.Float, ci, out y);
            float.TryParse(p[2], System.Globalization.NumberStyles.Float, ci, out z);
            return new Vector3(x, y, z);
        }

    }
}
