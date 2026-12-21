using System;
using System.IO;
using UnityEngine;

namespace MuckVR
{
    internal enum VRPickupMessage : byte { Grab, Cancel, Release, Moving, Landed, Hold, Carried, CarryEnded, GrabDenied }

    internal readonly struct VRPickupKey : IEquatable<VRPickupKey>
    {
        internal readonly bool Forage;
        internal readonly int Id;

        internal VRPickupKey(bool forage, int id) { Forage = forage; Id = id; }

        internal static VRPickupKey From(VRPickupTarget target) => target.Source is PickupInteract forage
            ? new VRPickupKey(true, forage.id) : new VRPickupKey(false, ((Item)target.Source).objectID);

        internal bool TryResolve(out VRPickupTarget target)
        {
            target = default;
            var registry = Forage ? ResourceManager.Instance?.list : ItemManager.Instance?.list;
            if (registry == null || !registry.TryGetValue(Id, out GameObject root) || root == null)
                return false;
            MonoBehaviour source = Forage ? (MonoBehaviour)root.GetComponentInChildren<PickupInteract>() : root.GetComponent<Item>();
            return VRPickupTarget.TryResolve(source, out target);
        }

        public bool Equals(VRPickupKey other) => Forage == other.Forage && Id == other.Id;
        public override bool Equals(object obj) => obj is VRPickupKey other && Equals(other);
        public override int GetHashCode() => (Id * 397) ^ (Forage ? 1 : 0);
    }

    internal readonly struct VRPickupMotion
    {
        internal readonly Pose Pose;
        internal readonly Vector3 Velocity, Spin;

        internal VRPickupMotion(Pose pose, Vector3 velocity, Vector3 spin)
        {
            Pose = pose;
            Velocity = velocity;
            Spin = spin;
        }

        internal static VRPickupMotion ReadBody(Rigidbody body, bool landed) =>
            new VRPickupMotion(new Pose(body.position, body.rotation),
                landed ? Vector3.zero : body.velocity, landed ? Vector3.zero : body.angularVelocity);

        internal bool IsFinite => Finite(Pose.position) && Finite(Velocity) && Finite(Spin) &&
            Quaternion.Dot(Pose.rotation, Pose.rotation) >= .98f && Quaternion.Dot(Pose.rotation, Pose.rotation) <= 1.02f;

        private static bool Finite(Vector3 value)
        {
            float magnitude = value.sqrMagnitude;
            return !float.IsNaN(magnitude) && !float.IsInfinity(magnitude);
        }
    }

    internal readonly struct VRPickupCarryPose
    {
        internal readonly Pose Model, InWrist;
        internal readonly Vector3 Scale;
        internal readonly bool Left, Attached;

        internal VRPickupCarryPose(Pose model, Vector3 scale, bool left, bool attached, Pose inWrist)
        {
            Model = model;
            Scale = scale;
            Left = left;
            Attached = attached;
            InWrist = inWrist;
        }

        internal bool IsValid => ValidPose(Model) && (!Attached || (ValidPose(InWrist) && InWrist.position.sqrMagnitude <= 36f)) &&
            Scale.x != 0f && Scale.y != 0f && Scale.z != 0f && Scale.sqrMagnitude <= 192f;

        private static bool ValidPose(Pose pose) => new VRPickupMotion(pose, Vector3.zero, Vector3.zero).IsFinite;

        internal static VRPickupCarryPose Blend(VRPickupCarryPose from, VRPickupCarryPose to, float weight) =>
            new VRPickupCarryPose(BlendPose(from.Model, to.Model, weight), Vector3.Lerp(from.Scale, to.Scale, weight),
                to.Left, to.Attached, from.Attached && to.Attached ? BlendPose(from.InWrist, to.InWrist, weight) : to.InWrist);

        private static Pose BlendPose(Pose from, Pose to, float weight) => new Pose(
            Vector3.Lerp(from.position, to.position, weight), Quaternion.Slerp(from.rotation, to.rotation, weight));
    }

    internal readonly struct VRPickupPacket
    {
        private const uint Signature = 0x4450564D;
        internal const byte Version = 2;
        internal const int Size = 124;
        internal readonly VRPickupMessage Message;
        internal readonly VRPickupKey Key;
        internal readonly uint Sequence;
        internal readonly VRPickupMotion Motion;
        internal readonly uint Claim;
        internal readonly int Carrier;
        internal readonly VRPickupCarryPose Carry;

        internal VRPickupPacket(VRPickupMessage message, VRPickupKey key, uint sequence, VRPickupMotion motion = default,
            uint claim = 0, int carrier = -1, VRPickupCarryPose carry = default)
        {
            Message = message;
            Key = key;
            Sequence = sequence;
            Motion = motion;
            Claim = claim;
            Carrier = carrier;
            Carry = carry;
        }

        internal void Write(byte[] bytes, ulong lobby)
        {
            using (var stream = new MemoryStream(bytes, true))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Signature);
                writer.Write(Version);
                writer.Write((byte)Message);
                writer.Write(Key.Forage);
                writer.Write((byte)((Carry.Left ? 1 : 0) | (Carry.Attached ? 2 : 0)));
                writer.Write(lobby);
                writer.Write(Key.Id);
                writer.Write(Sequence);
                WritePose(writer, Message is VRPickupMessage.Hold or VRPickupMessage.Carried ? Carry.Model : Motion.Pose);
                WriteVector(writer, Motion.Velocity);
                WriteVector(writer, Motion.Spin);
                writer.Write(Claim);
                writer.Write(Carrier);
                WriteVector(writer, Carry.Scale);
                WritePose(writer, Carry.InWrist);
            }
        }

        internal static bool TryRead(byte[] bytes, ulong lobby, out VRPickupPacket packet)
        {
            packet = default;
            if (lobby == 0 || bytes == null || bytes.Length != Size)
                return false;
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != Signature || reader.ReadByte() != Version)
                    return false;
                byte message = reader.ReadByte(), kind = reader.ReadByte();
                byte flags = reader.ReadByte();
                if (message > (byte)VRPickupMessage.GrabDenied || kind > 1 || flags > 3 || reader.ReadUInt64() != lobby)
                    return false;
                int id = reader.ReadInt32();
                uint sequence = reader.ReadUInt32();
                Pose pose = ReadPose(reader);
                var motion = new VRPickupMotion(pose, ReadVector(reader), ReadVector(reader));
                uint claim = reader.ReadUInt32();
                int carrier = reader.ReadInt32();
                var carry = new VRPickupCarryPose(pose, ReadVector(reader), (flags & 1) != 0, (flags & 2) != 0, ReadPose(reader));
                var type = (VRPickupMessage)message;
                if ((type is VRPickupMessage.Release or VRPickupMessage.Moving or VRPickupMessage.Landed) && !motion.IsFinite)
                    return false;
                if (type is VRPickupMessage.Hold or VRPickupMessage.Carried)
                {
                    if (!carry.IsValid || (type == VRPickupMessage.Carried && carrier < 0))
                        return false;
                }
                else if (flags != 0)
                    return false;
                packet = new VRPickupPacket(type, new VRPickupKey(kind != 0, id), sequence, motion, claim, carrier, carry);
                return true;
            }
        }

        internal static bool IsNewer(uint incoming, uint previous) => unchecked((int)(incoming - previous)) > 0;

        private static Pose ReadPose(BinaryReader reader) => new Pose(ReadVector(reader),
            new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));

        private static void WritePose(BinaryWriter writer, Pose pose)
        {
            WriteVector(writer, pose.position);
            writer.Write(pose.rotation.x);
            writer.Write(pose.rotation.y);
            writer.Write(pose.rotation.z);
            writer.Write(pose.rotation.w);
        }

        private static Vector3 ReadVector(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static void WriteVector(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }
    }
}
