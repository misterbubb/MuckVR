using System;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRLobbyArmRig : IDisposable
    {
        private readonly Transform root, torso, head;
        private readonly Transform leftShoulder, rightShoulder;
        private readonly Vector3 headInTorso;
        private readonly float bindHeight;
        private readonly VRStockWristSkin skin;
        private readonly Arm left, right;
        private readonly VRAvatarHeadPose headPose;

        internal static VRLobbyArmRig Bind(GameObject actor, string dataPath)
        {
            foreach (var renderer in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null || renderer.sharedMesh.name != "Cube")
                    continue;

                Transform[] bones = renderer.bones;
                if (bones.Length != 12 || Array.Exists(bones, bone => bone == null) ||
                    bones[1].name != "Torso 1" || bones[3].name != "Head" ||
                    bones[4].name != "Shoulder.L" || bones[5].name != "Hand.L" ||
                    bones[6].name != "Shoulder.R" || bones[7].name != "Hand.R" ||
                    bones[4].parent != bones[1] || bones[6].parent != bones[1])
                    continue;

                Transform leftLeaf = bones[5].Find("Hand.L_end");
                Transform rightLeaf = bones[7].Find("Hand.R_end");
                var skin = VRStockWristSkin.Attach(actor.transform, bones[5], leftLeaf, bones[7], rightLeaf, dataPath);
                if (skin == null)
                    continue;
                try
                {
                    return new VRLobbyArmRig(actor.transform, skin, bones, leftLeaf, rightLeaf);
                }
                catch
                {
                    skin.Dispose();
                    throw;
                }
            }
            return null;
        }

        private VRLobbyArmRig(Transform root, VRStockWristSkin skin, Transform[] bones, Transform leftLeaf, Transform rightLeaf)
        {
            this.root = root;
            this.skin = skin;
            torso = bones[1];
            head = bones[3];
            headPose = new VRAvatarHeadPose(head, root, skin.NeutralHeadRotation(head));
            leftShoulder = bones[4];
            rightShoulder = bones[6];

            Matrix4x4[] bind = skin.BindPoses;
            headInTorso = (bind[1] * bind[3].inverse).MultiplyPoint3x4(Vector3.zero);
            Vector3 leftSole = (bind[1] * bind[9].inverse).MultiplyPoint3x4(VRBodyCrouch.LeftToe);
            Vector3 rightSole = (bind[1] * bind[11].inverse).MultiplyPoint3x4(VRBodyCrouch.RightToe);
            bindHeight = headInTorso.y - (leftSole.y + rightSole.y) * .5f;

            // The scene Animator may have already evaluated Idle. Use the
            // real bind transforms to calibrate the same arm solver as gameplay.
            var animatedLeft = new ArmTransforms(bones[4], bones[5]);
            var animatedRight = new ArmTransforms(bones[6], bones[7]);
            try
            {
                ApplyBind(bones[4], bind[1] * bind[4].inverse);
                ApplyBind(bones[5], bind[4] * bind[5].inverse);
                ApplyBind(bones[6], bind[1] * bind[6].inverse);
                ApplyBind(bones[7], bind[6] * bind[7].inverse);
                VRLocalArmRig.CreatePair(torso, bones[4], bones[5], leftLeaf, bones[6], bones[7], rightLeaf,
                    null, null, null, skin, out VRLocalArmRig leftRig, out VRLocalArmRig rightRig);
                if (bindHeight <= 0f || leftRig == null || rightRig == null)
                    throw new InvalidOperationException("The lobby armature does not match Muck's stock bind pose.");
                left = new Arm(leftRig, skin.LeftFingers, bones[4], bones[5]);
                right = new Arm(rightRig, skin.RightFingers, bones[6], bones[7]);
            }
            finally
            {
                animatedLeft.Restore(bones[4], bones[5]);
                animatedRight.Restore(bones[6], bones[7]);
            }
        }

        private static void ApplyBind(Transform bone, Matrix4x4 bind)
        {
            bone.localPosition = bind.GetColumn(3);
            bone.localRotation = bind.rotation;
        }

        internal void BeforeAnimation()
        {
            headPose.Restore();
            left.Restore();
            right.Restore();
        }

        internal void Apply(VRLobbyPose sample, VRIndexFingerSample? leftFingers = null, VRIndexFingerSample? rightFingers = null)
        {
            if (root == null)
                return;

            if (sample.Head.HasValue)
                headPose.Apply(root.rotation * sample.Head.Value);
            else
                headPose.Restore();
            Vector3 headAnchor = torso.TransformPoint(headInTorso);
            float worldHeight = torso.TransformVector(Vector3.up * bindHeight).magnitude;
            left.Apply(sample.Left, root, head, rightShoulder, headAnchor, worldHeight, leftFingers);
            right.Apply(sample.Right, root, head, leftShoulder, headAnchor, worldHeight, rightFingers);
        }

        public void Dispose()
        {
            BeforeAnimation();
            skin.Dispose();
        }

        private sealed class Arm
        {
            private readonly VRLocalArmRig rig;
            private readonly VRHandFingers fingers;
            private readonly Transform shoulder, forearm;
            private ArmTransforms animated;
            private bool posed;

            internal Arm(VRLocalArmRig rig, VRHandFingers fingers, Transform shoulder, Transform forearm)
            {
                this.rig = rig;
                this.fingers = fingers;
                this.shoulder = shoulder;
                this.forearm = forearm;
            }

            internal void Apply(VRLobbyHand hand, Transform body, Transform head, Transform otherShoulder,
                Vector3 anchor, float height, VRIndexFingerSample? trackedFingers)
            {
                animated = new ArmTransforms(shoulder, forearm);
                if (!hand.Tracked)
                {
                    if (rig.IsActive)
                    {
                        rig.Suspend();
                        animated.Restore(shoulder, forearm);
                        fingers?.Update(default, 1f);
                    }
                    return;
                }

                var target = new Pose(anchor + body.rotation * (hand.Grip.position * height),
                    body.rotation * hand.Grip.rotation);
                rig.ApplyGripPose(target, body, otherShoulder, head, Time.unscaledDeltaTime);
                if (trackedFingers.HasValue)
                    fingers?.UpdateTracked(trackedFingers.Value, 1f);
                else
                    fingers?.UpdateEmpty(hand.Curl, hand.Thumb, 1f);
                posed = true;
            }

            internal void Restore()
            {
                if (!posed || shoulder == null || forearm == null)
                    return;
                animated.Restore(shoulder, forearm);
                posed = false;
            }
        }

        private readonly struct ArmTransforms
        {
            private readonly Vector3 position;
            private readonly Quaternion upper, lower;

            internal ArmTransforms(Transform shoulder, Transform forearm)
            {
                position = shoulder.localPosition;
                upper = shoulder.localRotation;
                lower = forearm.localRotation;
            }

            internal void Restore(Transform shoulder, Transform forearm)
            {
                shoulder.localPosition = position;
                shoulder.localRotation = upper;
                forearm.localRotation = lower;
            }
        }
    }
}
