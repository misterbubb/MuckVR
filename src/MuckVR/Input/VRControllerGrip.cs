using System.Runtime.InteropServices;
using System.Text;
using MuckVR.Diagnostics;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    internal sealed class VRControllerGrip
    {
        private readonly string componentName;
        private int deviceIndex = -1;
        private string modelName;
        private bool hasGrip;
        private Pose localGrip;
        private float retryAfter;
        private static readonly uint StateSize = (uint)Marshal.SizeOf(typeof(VRControllerState_t));

        internal VRControllerGrip(string componentName = OpenVR.k_pch_Controller_Component_OpenXR_Grip)
        {
            this.componentName = componentName;
        }

        internal bool TryGetWorldPose(int index, Transform controller, out Pose grip)
        {
            grip = default;
            if (controller == null || index < 0)
            {
                deviceIndex = -1;
                return false;
            }
            if (deviceIndex != index)
            {
                deviceIndex = index;
                modelName = null;
                hasGrip = false;
                retryAfter = 0f;
            }
            if (!hasGrip && Time.unscaledTime >= retryAfter)
                ReadModelPoses((uint)index);
            if (!hasGrip)
                return false;
            grip = ToWorld(controller, localGrip);
            return true;
        }

        private void ReadModelPoses(uint index)
        {
            // Static component definitions need reading only when the device changes.
            // Retry failures while the runtime loads the render model.
            retryAfter = Time.unscaledTime + 1f;
            CVRSystem system = OpenVR.System;
            CVRRenderModels models = OpenVR.RenderModels;
            if (system == null || models == null)
                return;
            var error = ETrackedPropertyError.TrackedProp_Success;
            var property = ETrackedDeviceProperty.Prop_RenderModelName_String;
            uint size = system.GetStringTrackedDeviceProperty(index, property, null, 0, ref error);
            if (size <= 1)
                return;
            var name = new StringBuilder((int)size);
            system.GetStringTrackedDeviceProperty(index, property, name, size, ref error);
            if (error != ETrackedPropertyError.TrackedProp_Success)
                return;

            string currentModel = name.ToString();
            hasGrip = TryReadPose(system, models, index, currentModel, out localGrip);
            if (currentModel != modelName || hasGrip)
            {
                modelName = currentModel;
                VRDiag.Info(DiagCat.Hands,
                    $"[VR Grip] {modelName}: {componentName}={hasGrip}");
            }
        }

        private bool TryReadPose(CVRSystem system, CVRRenderModels models, uint index, string model, out Pose pose)
        {
            pose = default;
            RenderModel_ControllerMode_State_t mode = default;
            RenderModel_ComponentState_t component = default;
            var role = system.GetControllerRoleForTrackedDeviceIndex(index);
            string sourcePath = role == ETrackedControllerRole.LeftHand ? "/user/hand/left" :
                role == ETrackedControllerRole.RightHand ? "/user/hand/right" : null;
            ulong source = 0;
            CVRInput input = OpenVR.Input;
            if (sourcePath != null && input != null &&
                input.GetInputSourceHandle(sourcePath, ref source) == EVRInputError.None && source != 0 &&
                models.GetComponentStateForDevicePath(model, componentName, source, ref mode, ref component) &&
                TryConvert(component.mTrackingToComponentLocal, out pose))
                return true;

            // Older runtimes also expose the same component through the state API.
            VRControllerState_t state = default;
            return system.GetControllerState(index, ref state, StateSize) &&
                models.GetComponentState(model, componentName, ref state, ref mode, ref component) &&
                TryConvert(component.mTrackingToComponentLocal, out pose);
        }

        internal static bool TryConvert(HmdMatrix34_t matrix, out Pose pose)
        {
            // Convert the tracked component basis to Unity by reflecting Z on both
            // sides of the transform. The matrix translation is in tracked metres.
            Vector3 forward = new Vector3(-matrix.m2, -matrix.m6, matrix.m10);
            Vector3 up = new Vector3(matrix.m1, matrix.m5, -matrix.m9);
            Vector3 position = new Vector3(matrix.m3, matrix.m7, -matrix.m11);
            pose = default;
            if (!IsFinite(position) || !IsFinite(forward) || !IsFinite(up) ||
                Vector3.Cross(forward, up).sqrMagnitude <= Mathf.Epsilon)
                return false;
            pose = new Pose(position, Quaternion.LookRotation(forward, up));
            return true;
        }

        private static bool IsFinite(Vector3 value) =>
            !float.IsNaN(value.sqrMagnitude) && !float.IsInfinity(value.sqrMagnitude);

        internal static Pose ToWorld(Transform tracking, Pose local) =>
            new Pose(tracking.TransformPoint(local.position), tracking.rotation * local.rotation);
    }
}
