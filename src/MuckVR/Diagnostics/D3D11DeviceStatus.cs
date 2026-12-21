using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace MuckVR.Diagnostics
{
    internal sealed class D3D11DeviceStatus : IDisposable
    {
        // Windows SDK d3d11.h C vtables, including the three IUnknown entries.
        private const int GetDeviceSlot = 3;
        private const int GetDeviceRemovedReasonSlot = 39;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GetDevice(IntPtr child, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDeviceRemovedReason(IntPtr device);

        private IntPtr device;
        private GetDeviceRemovedReason getReason;

        internal static bool Supported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
            (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor);

        internal void Attach(IntPtr resource)
        {
            // Unity supplies an ID3D11Resource on D3D11. That interface inherits ID3D11DeviceChild.
            if (!Supported || resource == IntPtr.Zero)
                throw new InvalidOperationException("No live Direct3D 11 eye resource.");

            var getDevice = Method<GetDevice>(resource, GetDeviceSlot);
            getDevice(resource, out device);
            if (device == IntPtr.Zero)
                throw new InvalidOperationException("The eye resource returned no Direct3D device.");
            getReason = Method<GetDeviceRemovedReason>(device, GetDeviceRemovedReasonSlot);
        }

        internal int ReadReason() => getReason(device);

        private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

        public void Dispose()
        {
            // GetDevice returns an owned COM reference. The eye resource is borrowed from Unity.
            if (device != IntPtr.Zero)
                Marshal.Release(device);
            device = IntPtr.Zero;
            getReason = null;
        }
    }
}
