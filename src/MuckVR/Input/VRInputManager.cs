using System.Text;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    [DefaultExecutionOrder(-100)]
    public class VRInputManager : MonoBehaviour
    {
        public static VRInputManager Instance { get; private set; }

        private sealed class Controller
        {
            public int Index = -1;
            public int StickAxis;
            public int ThumbTouchAxis = -1;
            public int TriggerAxis = 1;
            public int GripAxis = -1;
            public bool UsesTrackpad;
            public bool HasTriggerAxis;
            public ulong Pressed;
            public Vector2 Stick;
            public Vector2 FingerCurl;
            public bool ThumbOnStick;
            public bool HasState;
            public bool IsIndex;
            public bool HasTrackedFingers;
            public VRIndexFingerSample TrackedFingers;

            public bool IsPressed(EVRButtonId button)
            {
                int bit = button == EVRButtonId.k_EButton_SteamVR_Touchpad ? (int)EVRButtonId.k_EButton_Axis0 + StickAxis :
                    button == EVRButtonId.k_EButton_SteamVR_Trigger ? (int)EVRButtonId.k_EButton_Axis0 + TriggerAxis :
                    (int)button;
                return (Pressed & (1ul << bit)) != 0;
            }
        }

        private static readonly uint StateSize =
            (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(VRControllerState_t));
        private readonly Controller left = new Controller();
        private readonly Controller right = new Controller();
        private readonly VRIndexFingerInput indexInput = new VRIndexFingerInput();
        private const int AxisCount = 5;

        public bool LeftGripPressed => left.IsPressed(EVRButtonId.k_EButton_Grip);
        public bool RightGripPressed => right.IsPressed(EVRButtonId.k_EButton_Grip);
        internal bool TryGetGrip(bool leftHand, int device, out bool pressed) =>
            TryGetButtonState(EVRButtonId.k_EButton_Grip, leftHand, device, out pressed);

        internal bool TryGetButtonState(EVRButtonId button, bool leftHand, int device, out bool pressed)
        {
            Controller controller = leftHand ? left : right;
            pressed = controller.IsPressed(button);
            return controller.HasState && controller.Index == device;
        }
        public bool LeftTriggerPressed => left.IsPressed(EVRButtonId.k_EButton_SteamVR_Trigger);
        public bool RightTriggerPressed => right.IsPressed(EVRButtonId.k_EButton_SteamVR_Trigger);
        public Vector2 LeftTouchpad => left.Stick;
        public Vector2 RightTouchpad => right.Stick;
        internal bool TryGetStick(bool leftHand, int device, out Vector2 stick)
        {
            Controller controller = leftHand ? left : right;
            stick = controller.Stick;
            return controller.HasState && controller.Index == device;
        }

        internal bool UsesTrackpad(bool leftHand) => (leftHand ? left : right).UsesTrackpad;
        // X is trigger pull (index), Y is grip pull (middle, ring and little).
        internal Vector2 LeftFingerCurl => left.FingerCurl;
        internal Vector2 RightFingerCurl => right.FingerCurl;
        internal bool LeftThumbOnStick => left.ThumbOnStick;
        internal bool RightThumbOnStick => right.ThumbOnStick;

        internal bool TryGetTrackedFingers(bool leftHand, int device, out VRIndexFingerSample sample)
        {
            Controller controller = leftHand ? left : right;
            sample = controller.TrackedFingers;
            return controller.HasTrackedFingers && controller.Index == device;
        }

        private void Awake() => Instance = this;

        private void Update()
        {
            CVRSystem system = VRLoadFreeze.Active ? null : OpenVR.System;
            Poll(system, left, ETrackedControllerRole.LeftHand);
            Poll(system, right, ETrackedControllerRole.RightHand);
            if (system != null)
                indexInput.Poll((left.Index >= 0 && left.IsIndex) || (right.Index >= 0 && right.IsIndex), Application.dataPath);
            UpdateTrackedFingers(left, true);
            UpdateTrackedFingers(right, false);
        }

        private void UpdateTrackedFingers(Controller controller, bool leftHand)
        {
            bool tracked = controller.Index >= 0 && controller.IsIndex &&
                indexInput.TryGet(leftHand, controller.Index, out controller.TrackedFingers);
            if (tracked != controller.HasTrackedFingers)
            {
                string hand = leftHand ? "Left" : "Right";
                Diagnostics.VRDiag.Info(Diagnostics.DiagCat.Input, tracked
                    ? $"{hand} Index controller is supplying independent finger curls."
                    : $"{hand} Index finger data is unavailable. Using the existing controller pose.");
            }
            controller.HasTrackedFingers = tracked;
        }

        private void OnDestroy()
        {
            indexInput.Dispose();
            if (Instance == this)
                Instance = null;
        }

        private static void Poll(CVRSystem system, Controller controller, ETrackedControllerRole role)
        {
            controller.Pressed = 0;
            controller.Stick = Vector2.zero;
            controller.FingerCurl = Vector2.zero;
            controller.ThumbOnStick = false;
            controller.HasState = false;
            if (system == null)
            {
                controller.Index = -1;
                return;
            }

            uint index = system.GetTrackedDeviceIndexForControllerRole(role);
            if (index >= OpenVR.k_unMaxTrackedDeviceCount || !system.IsTrackedDeviceConnected(index))
            {
                controller.Index = -1;
                return;
            }

            if (controller.Index != (int)index)
            {
                controller.Index = (int)index;
                ReadAxisLayout(system, index, controller);
            }

            VRControllerState_t state = default;
            if (!system.GetControllerState(index, ref state, StateSize))
                return;

            controller.HasState = true;
            controller.Pressed = state.ulButtonPressed;
            VRControllerAxis_t axis = ReadAxis(state, controller.StickAxis);
            controller.Stick = Vector2.ClampMagnitude(new Vector2(axis.x, axis.y), 1f);
            controller.FingerCurl = ReadFingerCurl(state, controller.TriggerAxis, controller.GripAxis, controller.HasTriggerAxis);
            controller.ThumbOnStick = ReadThumbTouch(state, controller.ThumbTouchAxis);
        }

        internal static bool ReadThumbTouch(VRControllerState_t state, int axis)
        {
            return axis >= 0 && axis < AxisCount
                && (state.ulButtonTouched & (1ul << ((int)EVRButtonId.k_EButton_Axis0 + axis))) != 0;
        }

        internal static Vector2 ReadFingerCurl(VRControllerState_t state, int triggerAxis, int gripAxis, bool hasTriggerAxis)
        {
            float trigger = hasTriggerAxis ? ReadAxis(state, triggerAxis).x : 0f;
            float grip = gripAxis >= 0 ? ReadAxis(state, gripAxis).x : 0f;
            return new Vector2(
                CurlAmount(trigger, (state.ulButtonPressed & (1ul << ((int)EVRButtonId.k_EButton_Axis0 + triggerAxis))) != 0),
                CurlAmount(grip, (state.ulButtonPressed & (1ul << (int)EVRButtonId.k_EButton_Grip)) != 0));
        }

        private static float CurlAmount(float analog, bool pressed) =>
            analog > 0f && !float.IsInfinity(analog) ? Mathf.Clamp01(analog) : pressed ? 1f : 0f;

        internal static int GripAxisForBinding(string type, int stickAxis, int triggerAxis)
        {
            // The installed Oculus Touch legacy binding sends grip pull to
            // axis2_value1. Other layouts keep the known digital grip bit.
            return type == "oculus_touch" && stickAxis != 2 && triggerAxis != 2 ? 2 : -1;
        }

        private static void ReadAxisLayout(CVRSystem system, uint index, Controller controller)
        {
            int joystick = -1;
            int trackpad = -1;
            int trigger = -1;
            for (int i = 0; i < AxisCount; i++)
            {
                ETrackedPropertyError error = ETrackedPropertyError.TrackedProp_Success;
                var property = (ETrackedDeviceProperty)((int)ETrackedDeviceProperty.Prop_Axis0Type_Int32 + i);
                var kind = (EVRControllerAxisType)system.GetInt32TrackedDeviceProperty(index, property, ref error);
                if (error != ETrackedPropertyError.TrackedProp_Success)
                    continue;

                if (kind == EVRControllerAxisType.k_eControllerAxis_Joystick && joystick < 0)
                    joystick = i;
                if (kind == EVRControllerAxisType.k_eControllerAxis_TrackPad && trackpad < 0)
                    trackpad = i;
                if (kind == EVRControllerAxisType.k_eControllerAxis_Trigger && trigger < 0)
                    trigger = i;
            }
            controller.ThumbTouchAxis = joystick >= 0 ? joystick : trackpad;
            controller.UsesTrackpad = joystick < 0 && trackpad >= 0;
            controller.StickAxis = Mathf.Max(0, controller.ThumbTouchAxis);
            controller.TriggerAxis = trigger >= 0 ? trigger : 1;
            controller.HasTriggerAxis = trigger >= 0;
            var typeError = ETrackedPropertyError.TrackedProp_Success;
            var type = new StringBuilder(128);
            system.GetStringTrackedDeviceProperty(index, ETrackedDeviceProperty.Prop_ControllerType_String,
                type, (uint)type.Capacity, ref typeError);
            string controllerType = typeError == ETrackedPropertyError.TrackedProp_Success ? type.ToString() : null;
            controller.IsIndex = controllerType == "knuckles";
            controller.GripAxis = GripAxisForBinding(controllerType, controller.StickAxis, controller.TriggerAxis);
            Diagnostics.VRDiag.Info(Diagnostics.DiagCat.Input,
                $"OpenVR controller {index}: joystick axis {joystick}, trackpad axis {trackpad}, " +
                $"movement axis {controller.StickAxis}, trigger axis {controller.TriggerAxis}, " +
                $"analog grip axis {controller.GripAxis}.");
        }

        private static VRControllerAxis_t ReadAxis(VRControllerState_t state, int axis)
        {
            switch (axis)
            {
                case 1: return state.rAxis1;
                case 2: return state.rAxis2;
                case 3: return state.rAxis3;
                case 4: return state.rAxis4;
                default: return state.rAxis0;
            }
        }

        // Legacy callers use this as a held state and track edges where needed.
        public bool GetButtonDown(EVRButtonId button, bool leftHand) =>
            (leftHand ? left : right).IsPressed(button);

        public void TriggerHapticPulse(bool leftHand, ushort durationMicroseconds = 3000)
        {
            Controller controller = leftHand ? left : right;
            if (controller.Index >= 0)
                OpenVR.System?.TriggerHapticPulse((uint)controller.Index, 0, durationMicroseconds);
        }
    }
}
