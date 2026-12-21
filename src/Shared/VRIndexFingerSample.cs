using System.IO;
using System.Runtime.InteropServices;

namespace MuckVR
{
    internal readonly struct VRIndexFingerSample
    {
        // Muck uses Mono and the reader uses .NET Framework. Compare samples against
        // the same Windows uptime clock instead of the two runtimes' Stopwatches.
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        internal static ulong Now => GetTickCount64();

        internal readonly int Device;
        internal readonly float Thumb, Index, Middle, Ring, Little;

        internal VRIndexFingerSample(int device, float thumb, float index, float middle, float ring, float little)
        {
            Device = device;
            Thumb = thumb;
            Index = index;
            Middle = middle;
            Ring = ring;
            Little = little;
        }

        internal static VRIndexFingerSample Unavailable => new VRIndexFingerSample(-1, 0f, 0f, 0f, 0f, 0f);

        internal bool Matches(int device) => device >= 0 && Device == device &&
            InRange(Thumb) && InRange(Index) && InRange(Middle) && InRange(Ring) && InRange(Little);

        private static bool InRange(float value) => value >= 0f && value <= 1f;

        internal static VRIndexFingerSample Read(BinaryReader reader) => new VRIndexFingerSample(
            reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        internal void Write(BinaryWriter writer)
        {
            writer.Write(Device);
            writer.Write(Thumb);
            writer.Write(Index);
            writer.Write(Middle);
            writer.Write(Ring);
            writer.Write(Little);
        }
    }
}
