using System.IO;
using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRWorldItemPose
    {
        // Zero encodes an absent item. Muck's stock registry starts at ID zero.
        private readonly int item;
        internal int Id => item - 1;
        internal bool Active => item > 0;
        internal readonly Pose Offset;
        internal readonly Vector3 Scale;

        internal VRWorldItemPose(int id, Pose offset, Vector3 scale)
        {
            item = id + 1;
            Offset = offset;
            Scale = scale;
        }

        internal static VRWorldItemPose Capture(int id, Transform model, Transform wrist)
        {
            if (model == null || wrist == null || id < 0)
                return default;
            Quaternion inverse = Quaternion.Inverse(wrist.rotation);
            var pose = new VRWorldItemPose(id, new Pose(inverse * (model.position - wrist.position), inverse * model.rotation), model.lossyScale);
            return pose.IsValid ? pose : default;
        }

        internal Pose AtWrist(Transform wrist) => new Pose(wrist.position + wrist.rotation * Offset.position, wrist.rotation * Offset.rotation);

        internal bool IsValid => item == 0 || (item > 0 && Offset.position.sqrMagnitude <= 36f &&
            VRWorldPosePacket.ValidRotation(Offset.rotation) && Scale.x > 0f && Scale.y > 0f && Scale.z > 0f && Scale.sqrMagnitude <= 192f);

        internal static VRWorldItemPose Blend(VRWorldItemPose from, VRWorldItemPose to, float blend)
        {
            if (!to.Active || from.Id != to.Id)
                return to;
            return new VRWorldItemPose(to.Id, new Pose(Vector3.Lerp(from.Offset.position, to.Offset.position, blend),
                Quaternion.Slerp(from.Offset.rotation, to.Offset.rotation, blend)), Vector3.Lerp(from.Scale, to.Scale, blend));
        }

        internal void Write(BinaryWriter writer)
        {
            writer.Write(Id);
            VRWorldPosePacket.WritePosition(writer, Offset.position);
            VRWorldPosePacket.WriteRotation(writer, Offset.rotation);
            VRWorldPosePacket.WritePosition(writer, Scale);
        }

        internal static VRWorldItemPose Read(BinaryReader reader)
        {
            int id = reader.ReadInt32();
            var offset = new Pose(VRWorldPosePacket.ReadPosition(reader), VRWorldPosePacket.ReadRotation(reader));
            Vector3 scale = VRWorldPosePacket.ReadPosition(reader);
            // Preserve invalid IDs so the packet validator rejects them.
            if (id < -1 || id == int.MaxValue)
                return new VRWorldItemPose(-2, default, default);
            return new VRWorldItemPose(id, offset, scale);
        }
    }

    internal readonly struct VRWorldEquipmentPose
    {
        internal const int Size = 1 + 2 * (4 + 12 + 8 + 12) + 12;
        internal readonly VRWorldItemPose Weapon, Arrow;
        internal readonly bool IsBow;
        internal readonly Vector3 Nock;

        internal VRWorldEquipmentPose(VRWorldItemPose weapon, bool isBow, Vector3 nock = default, VRWorldItemPose arrow = default)
        {
            Weapon = weapon;
            IsBow = isBow;
            Nock = nock;
            Arrow = arrow;
        }

        internal bool IsValid => Weapon.IsValid && Arrow.IsValid && (IsBow
            ? Weapon.Active && Nock.sqrMagnitude <= 36f : !Arrow.Active && Nock == Vector3.zero);

        internal static VRWorldEquipmentPose Blend(VRWorldEquipmentPose from, VRWorldEquipmentPose to, float blend)
        {
            if (from.IsBow != to.IsBow || from.Weapon.Id != to.Weapon.Id)
                return to;
            return new VRWorldEquipmentPose(VRWorldItemPose.Blend(from.Weapon, to.Weapon, blend), to.IsBow,
                Vector3.Lerp(from.Nock, to.Nock, blend), VRWorldItemPose.Blend(from.Arrow, to.Arrow, blend));
        }

        internal void Write(BinaryWriter writer)
        {
            writer.Write(IsBow);
            Weapon.Write(writer);
            Arrow.Write(writer);
            VRWorldPosePacket.WritePosition(writer, Nock);
        }

        internal static bool TryRead(BinaryReader reader, out VRWorldEquipmentPose equipment)
        {
            byte flags = reader.ReadByte();
            VRWorldItemPose weapon = VRWorldItemPose.Read(reader);
            VRWorldItemPose arrow = VRWorldItemPose.Read(reader);
            equipment = new VRWorldEquipmentPose(weapon, flags == 1, VRWorldPosePacket.ReadPosition(reader), arrow);
            return flags <= 1 && equipment.IsValid;
        }
    }
}
