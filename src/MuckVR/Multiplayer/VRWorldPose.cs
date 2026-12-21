using System;
using System.IO;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRWorldPose
    {
        // Stock body (12), wrists (2), and the nine generated finger joints on each hand.
        internal const int BoneCount = 32;
        internal const int Hips = 0, LeftShoulder = 4, RightShoulder = 6;
        internal readonly Quaternion[] Rotations = new Quaternion[BoneCount];
        internal Vector3 HipsOffset, LeftShoulderPosition, RightShoulderPosition;
        internal VRWorldEquipmentPose Equipment;

        internal bool Capture(Transform[] bones, Vector3 playerPosition)
        {
            if (bones == null || bones.Length != BoneCount)
                return false;

            for (int i = 0; i < BoneCount; i++)
                if (bones[i] == null)
                    return false;
            HipsOffset = bones[Hips].position - playerPosition;
            LeftShoulderPosition = bones[LeftShoulder].localPosition;
            RightShoulderPosition = bones[RightShoulder].localPosition;
            Rotations[Hips] = bones[Hips].rotation;
            for (int i = 1; i < BoneCount; i++)
                Rotations[i] = bones[i].localRotation;
            return VRWorldPosePacket.IsValid(this);
        }

        internal void BlendFrom(VRWorldPose pose, float blend)
        {
            HipsOffset = Vector3.Lerp(HipsOffset, pose.HipsOffset, blend);
            LeftShoulderPosition = Vector3.Lerp(LeftShoulderPosition, pose.LeftShoulderPosition, blend);
            RightShoulderPosition = Vector3.Lerp(RightShoulderPosition, pose.RightShoulderPosition, blend);
            for (int i = 0; i < BoneCount; i++)
                Rotations[i] = blend >= 1f ? pose.Rotations[i] : Quaternion.Slerp(Rotations[i], pose.Rotations[i], blend);
            Equipment = blend >= 1f ? pose.Equipment : VRWorldEquipmentPose.Blend(Equipment, pose.Equipment, blend);
        }
    }

    internal static class VRWorldPosePacket
    {
        private const uint Signature = 0x5057564D;
        internal const byte Version = 2;
        internal const int Size = 22 + 36 + VRWorldPose.BoneCount * 8 + VRWorldEquipmentPose.Size;
        private const int QuaternionUnits = short.MaxValue;
        private const float MaxPosition = 32f;

        internal static bool IsValid(VRWorldPose pose)
        {
            if (!ValidPosition(pose.HipsOffset) || !ValidPosition(pose.LeftShoulderPosition) ||
                !ValidPosition(pose.RightShoulderPosition))
                return false;
            foreach (Quaternion q in pose.Rotations)
                if (!ValidRotation(q))
                    return false;
            return true;
        }

        internal static void Write(byte[] bytes, ulong lobby, uint sequence, int player, VRWorldPose pose)
        {
            using (var writer = new BinaryWriter(new MemoryStream(bytes, true)))
            {
                writer.Write(Signature);
                writer.Write(Version);
                writer.Write(lobby);
                writer.Write(sequence);
                writer.Write(player);
                writer.Write((byte)(pose == null ? 0 : 1));
                if (pose == null)
                {
                    Array.Clear(bytes, (int)writer.BaseStream.Position, Size - (int)writer.BaseStream.Position);
                    return;
                }
                WritePosition(writer, pose.HipsOffset);
                WritePosition(writer, pose.LeftShoulderPosition);
                WritePosition(writer, pose.RightShoulderPosition);
                foreach (Quaternion q in pose.Rotations)
                    WriteRotation(writer, q);
                pose.Equipment.Write(writer);
            }
        }

        internal static bool TryRead(byte[] bytes, ulong lobby, VRWorldPose pose, out uint sequence, out int player, out bool active)
        {
            sequence = 0;
            player = -1;
            active = false;
            if (bytes == null || bytes.Length != Size || lobby == 0)
                return false;
            using (var reader = new BinaryReader(new MemoryStream(bytes, false)))
            {
                if (reader.ReadUInt32() != Signature || reader.ReadByte() != Version || reader.ReadUInt64() != lobby)
                    return false;
                sequence = reader.ReadUInt32();
                player = reader.ReadInt32();
                byte flags = reader.ReadByte();
                if (flags > 1 || player < 0)
                    return false;
                active = flags == 1;
                if (!active)
                    return true;

                pose.HipsOffset = ReadPosition(reader);
                pose.LeftShoulderPosition = ReadPosition(reader);
                pose.RightShoulderPosition = ReadPosition(reader);
                if (!ValidPosition(pose.HipsOffset) || !ValidPosition(pose.LeftShoulderPosition) ||
                    !ValidPosition(pose.RightShoulderPosition))
                    return false;
                for (int i = 0; i < VRWorldPose.BoneCount; i++)
                {
                    Quaternion q = ReadRotation(reader);
                    if (!ValidRotation(q))
                        return false;
                    pose.Rotations[i] = q.normalized;
                }
                return VRWorldEquipmentPose.TryRead(reader, out pose.Equipment);
            }
        }

        // Only bounded offsets relative to the existing avatar may cross this visual channel.
        private static bool ValidPosition(Vector3 position) => position.sqrMagnitude <= MaxPosition * MaxPosition;

        internal static bool ValidRotation(Quaternion q)
        {
            float length = Quaternion.Dot(q, q);
            return length >= .98f && length <= 1.02f;
        }

        internal static void WritePosition(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        internal static Vector3 ReadPosition(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        internal static void WriteRotation(BinaryWriter writer, Quaternion rotation)
        {
            writer.Write(Quantize(rotation.x));
            writer.Write(Quantize(rotation.y));
            writer.Write(Quantize(rotation.z));
            writer.Write(Quantize(rotation.w));
        }

        internal static Quaternion ReadRotation(BinaryReader reader) => new Quaternion(
            ReadComponent(reader), ReadComponent(reader), ReadComponent(reader), ReadComponent(reader));
        private static short Quantize(float value) => (short)Mathf.RoundToInt(Mathf.Clamp(value, -1f, 1f) * QuaternionUnits);
        private static float ReadComponent(BinaryReader reader) => (float)reader.ReadInt16() / QuaternionUnits;
    }

    internal sealed class VRWorldPoseBuffer
    {
        private const float StaleAfter = .45f;
        private readonly VRWorldPose latest = new VRWorldPose();
        private readonly VRWorldPose displayed = new VRWorldPose();
        private float received;
        private uint lastSequence;
        private bool hasSequence, hasPose, showing;

        internal bool Accept(uint sequence, VRWorldPose pose, bool tracked, float now)
        {
            if (hasSequence && unchecked((int)(sequence - lastSequence)) <= 0)
                return false;
            lastSequence = sequence;
            hasSequence = true;
            // A short tracker blank is sent as an inactive packet. Keep the last
            // valid pose until its usual deadline. Inactive repeats never extend it.
            if (tracked)
            {
                if (!hasPose || now - received >= StaleAfter)
                    showing = false;
                hasPose = true;
                received = now;
                latest.BlendFrom(pose, 1f);
            }
            return true;
        }

        internal VRWorldPose Sample(float now, float delta)
        {
            if (!hasPose || now - received >= StaleAfter)
            {
                showing = false;
                return null;
            }
            float blend = showing ? 1f - Mathf.Exp(-delta / .065f) : 1f;
            displayed.BlendFrom(latest, blend);
            showing = true;
            return displayed;
        }
    }
}
