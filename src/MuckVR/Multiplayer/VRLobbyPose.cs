using System;
using System.IO;
using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRLobbyHand
    {
        internal readonly bool Tracked, Thumb;
        internal readonly Pose Grip;
        internal readonly Vector2 Curl;

        internal VRLobbyHand(Pose grip, Vector2 curl, bool thumb)
        {
            Tracked = true;
            Grip = grip;
            Curl = curl;
            Thumb = thumb;
        }

        internal static VRLobbyHand Blend(VRLobbyHand from, VRLobbyHand to, float weight)
        {
            if (!from.Tracked || !to.Tracked)
                return to;
            var grip = new Pose(Vector3.Lerp(from.Grip.position, to.Grip.position, weight),
                Quaternion.Slerp(from.Grip.rotation, to.Grip.rotation, weight));
            return new VRLobbyHand(grip, Vector2.Lerp(from.Curl, to.Curl, weight), to.Thumb);
        }
    }

    internal readonly struct VRLobbyPose
    {
        internal readonly VRLobbyHand Left, Right;
        internal readonly Quaternion? Head;
        internal bool HasHands => Left.Tracked || Right.Tracked;
        internal bool HasPose => HasHands || Head.HasValue;

        internal VRLobbyPose(VRLobbyHand left, VRLobbyHand right, Quaternion? head = null)
        {
            Left = left;
            Right = right;
            Head = head;
        }
    }

    internal static class VRLobbyPosePacket
    {
        // Four-byte signature, version, lobby, sequence, flags, and two 16-byte hands.
        private const uint Signature = 0x504C564D;
        internal const byte LegacyVersion = 1, Version = 2;
        internal const int LegacySize = 50, Size = LegacySize + 8;
        private const float PositionUnits = 8192f;
        private const float RotationUnits = 32767f;
        private const float MaxRelativeReach = 3f;

        internal static bool IsUsable(Pose pose)
        {
            float length = Quaternion.Dot(pose.rotation, pose.rotation);
            return pose.position.sqrMagnitude <= MaxRelativeReach * MaxRelativeReach && length >= .98f && length <= 1.02f;
        }

        internal static void Write(byte[] bytes, ulong lobby, uint sequence, VRLobbyPose pose)
        {
            bool includeHead = bytes.Length == Size;
            using (var stream = new MemoryStream(bytes, true))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Signature);
                writer.Write(includeHead ? Version : LegacyVersion);
                writer.Write(lobby);
                writer.Write(sequence);
                byte flags = 0;
                if (pose.Left.Tracked) flags |= 1;
                if (pose.Right.Tracked) flags |= 2;
                if (pose.Left.Thumb) flags |= 4;
                if (pose.Right.Thumb) flags |= 8;
                if (includeHead && pose.Head.HasValue) flags |= 16;
                writer.Write(flags);
                WriteHand(writer, pose.Left);
                WriteHand(writer, pose.Right);
                if (includeHead)
                    VRWorldPosePacket.WriteRotation(writer, pose.Head ?? Quaternion.identity);
            }
        }

        internal static bool TryRead(byte[] bytes, ulong lobby, out uint sequence, out VRLobbyPose pose)
        {
            sequence = 0;
            pose = default;
            if (bytes == null || (bytes.Length != LegacySize && bytes.Length != Size) || lobby == 0)
                return false;
            bool includeHead = bytes.Length == Size;
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != Signature || reader.ReadByte() != (includeHead ? Version : LegacyVersion) ||
                    reader.ReadUInt64() != lobby)
                    return false;
                sequence = reader.ReadUInt32();
                byte flags = reader.ReadByte();
                if ((flags & (includeHead ? 0xE0 : 0xF0)) != 0 || !ReadHand(reader, (flags & 1) != 0, (flags & 4) != 0, out VRLobbyHand left) ||
                    !ReadHand(reader, (flags & 2) != 0, (flags & 8) != 0, out VRLobbyHand right))
                    return false;
                Quaternion? head = null;
                if ((flags & 16) != 0)
                {
                    Quaternion rotation = VRWorldPosePacket.ReadRotation(reader);
                    if (!VRWorldPosePacket.ValidRotation(rotation))
                        return false;
                    head = rotation.normalized;
                }
                pose = new VRLobbyPose(left, right, head);
                return true;
            }
        }

        private static void WriteHand(BinaryWriter writer, VRLobbyHand hand)
        {
            Vector3 point = hand.Grip.position;
            Quaternion q = hand.Tracked ? hand.Grip.rotation : Quaternion.identity;
            writer.Write((short)Mathf.RoundToInt(point.x * PositionUnits));
            writer.Write((short)Mathf.RoundToInt(point.y * PositionUnits));
            writer.Write((short)Mathf.RoundToInt(point.z * PositionUnits));
            writer.Write((short)Mathf.RoundToInt(q.x * RotationUnits));
            writer.Write((short)Mathf.RoundToInt(q.y * RotationUnits));
            writer.Write((short)Mathf.RoundToInt(q.z * RotationUnits));
            writer.Write((short)Mathf.RoundToInt(q.w * RotationUnits));
            writer.Write((byte)Mathf.RoundToInt(Mathf.Clamp01(hand.Curl.x) * 255f));
            writer.Write((byte)Mathf.RoundToInt(Mathf.Clamp01(hand.Curl.y) * 255f));
        }

        private static bool ReadHand(BinaryReader reader, bool tracked, bool thumb, out VRLobbyHand hand)
        {
            hand = default;
            var position = new Vector3(reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16()) / PositionUnits;
            var q = new Quaternion(reader.ReadInt16() / RotationUnits, reader.ReadInt16() / RotationUnits,
                reader.ReadInt16() / RotationUnits, reader.ReadInt16() / RotationUnits);
            var curl = new Vector2(reader.ReadByte(), reader.ReadByte()) / 255f;
            if (!tracked)
                return !thumb;
            var grip = new Pose(position, q);
            if (!IsUsable(grip))
                return false;
            hand = new VRLobbyHand(new Pose(position, q.normalized), curl, thumb);
            return true;
        }
    }

    internal sealed class VRLobbyPoseBuffer
    {
        internal const float StaleAfter = .45f;
        private VRLobbyPose newest, displayed;
        private float received;
        private uint lastSequence;
        private bool hasSequence;

        internal void Accept(uint sequence, VRLobbyPose pose, float now)
        {
            if (hasSequence && unchecked((int)(sequence - lastSequence)) <= 0)
                return;

            if (!hasSequence || now - received >= StaleAfter)
                displayed = default;
            hasSequence = true;
            lastSequence = sequence;
            received = now;
            newest = pose;
        }

        internal VRLobbyPose Sample(float now, float delta)
        {
            if (!hasSequence || now - received >= StaleAfter)
            {
                displayed = default;
                return displayed;
            }

            float blend = 1f - Mathf.Exp(-delta / .065f);
            Quaternion? head = newest.Head;
            if (head.HasValue && displayed.Head.HasValue)
                head = Quaternion.Slerp(displayed.Head.Value, head.Value, blend);
            displayed = new VRLobbyPose(VRLobbyHand.Blend(displayed.Left, newest.Left, blend),
                VRLobbyHand.Blend(displayed.Right, newest.Right, blend), head);
            return displayed;
        }

        internal void Clear()
        {
            hasSequence = false;
            newest = displayed = default;
        }
    }
}
