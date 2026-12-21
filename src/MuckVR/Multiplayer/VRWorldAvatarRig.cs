using System;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRWorldAvatarRig : IDisposable
    {
        // Renderer bone order from the installed GameManager.playerPrefab, Cube mesh 576.
        private static readonly string[] StockNames =
        {
            "Hips", "Torso 1", "Neck", "Head", "Shoulder.L", "Hand.L",
            "Shoulder.R", "Hand.R", "Leg.L", "Foot.L", "Leg.R", "Foot.R"
        };

        private readonly Transform playerRoot;
        private readonly VRStockWristSkin skin;
        private readonly VRAvatarArmor armor;
        private readonly Transform[] bones;
        private readonly Quaternion[] animatedRotations = new Quaternion[VRWorldPose.BoneCount];
        private Vector3 animatedHips, animatedLeftShoulder, animatedRightShoulder;
        private bool posed;

        internal static VRWorldAvatarRig Bind(Transform player, string dataPath, SkinnedMeshRenderer[] armor = null)
        {
            foreach (var renderer in player.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null || renderer.sharedMesh.name != "Cube")
                    continue;

                Transform[] stock = renderer.bones;
                if (!MatchesStock(stock))
                    continue;

                Transform leftForearm = stock[5];
                Transform rightForearm = stock[7];
                VRStockWristSkin skin = VRStockWristSkin.Attach(player, leftForearm, leftForearm.Find("Hand.L_end"),
                    rightForearm, rightForearm.Find("Hand.R_end"), dataPath);
                if (skin == null)
                    continue;
                if (skin.PoseBones.Length == VRWorldPose.BoneCount)
                    return new VRWorldAvatarRig(player, skin, armor);

                skin.Dispose();
                return null;
            }
            return null;
        }

        private static bool MatchesStock(Transform[] stock)
        {
            if (stock.Length != StockNames.Length)
                return false;
            for (int i = 0; i < stock.Length; i++)
                if (stock[i] == null || stock[i].name != StockNames[i])
                    return false;
            return true;
        }

        private VRWorldAvatarRig(Transform playerRoot, VRStockWristSkin skin, SkinnedMeshRenderer[] armor)
        {
            this.playerRoot = playerRoot;
            this.skin = skin;
            this.armor = new VRAvatarArmor(armor);
            bones = skin.PoseBones;
        }

        internal Transform Wrist(bool left) => left ? skin.LeftWrist : skin.RightWrist;

        internal void Apply(VRWorldPose pose)
        {
            if (playerRoot == null || bones[VRWorldPose.Hips] == null)
                return;

            animatedHips = bones[VRWorldPose.Hips].localPosition;
            animatedLeftShoulder = bones[VRWorldPose.LeftShoulder].localPosition;
            animatedRightShoulder = bones[VRWorldPose.RightShoulder].localPosition;
            for (int i = 0; i < bones.Length; i++)
                animatedRotations[i] = bones[i].localRotation;

            // Drive just the skeleton. The native root, rigidbody, colliders, effects and network position stay stock.
            bones[VRWorldPose.Hips].SetPositionAndRotation(playerRoot.position + pose.HipsOffset, pose.Rotations[VRWorldPose.Hips]);
            bones[VRWorldPose.LeftShoulder].localPosition = pose.LeftShoulderPosition;
            bones[VRWorldPose.RightShoulder].localPosition = pose.RightShoulderPosition;
            for (int i = 1; i < bones.Length; i++)
                bones[i].localRotation = pose.Rotations[i];
            posed = true;
        }

        internal void Restore()
        {
            if (!posed)
                return;
            posed = false;
            if (bones[VRWorldPose.Hips] != null)
                bones[VRWorldPose.Hips].localPosition = animatedHips;
            if (bones[VRWorldPose.LeftShoulder] != null)
                bones[VRWorldPose.LeftShoulder].localPosition = animatedLeftShoulder;
            if (bones[VRWorldPose.RightShoulder] != null)
                bones[VRWorldPose.RightShoulder].localPosition = animatedRightShoulder;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null)
                    bones[i].localRotation = animatedRotations[i];
        }

        public void Dispose()
        {
            Restore();
            armor.Dispose();
            skin.Dispose();
        }
    }
}
