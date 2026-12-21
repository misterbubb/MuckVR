using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRHandsOnlyView : IDisposable
    {
        // The open wrist borders of the installed Cube, in cap winding order.
        // Duplicated seam vertices share the same weights and skin positions.
        private static readonly int[] LeftRim = { 325, 406, 504, 328, 399, 395, 391, 392 };
        private static readonly int[] RightRim = { 963, 923, 780, 908, 907, 911, 915, 783 };
        private const int SkinMaterial = 1;

        private readonly SkinnedMeshRenderer skin;
        private readonly Mesh body, hands;
        private readonly int[][] handIndices;
        private readonly List<HiddenRenderer> hiddenRenderers = new List<HiddenRenderer>();
        private bool showing;
        private bool originalSkinHidden;
        private Transform shownWeapon;
        private int shownHands = -1;

        internal VRHandsOnlyView(SkinnedMeshRenderer skin, Mesh body, int leftWrist, int rightWrist,
            VRFingerSkin.Digit[] leftDigits, VRFingerSkin.Digit[] rightDigits)
        {
            this.skin = skin;
            this.body = body;
            var sides = new int[body.bindposes.Length];
            MarkHandBones(sides, 1, leftWrist, leftDigits);
            MarkHandBones(sides, 2, rightWrist, rightDigits);
            BoneWeight[] weights = body.boneWeights;
            var hand = new int[weights.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight weight = weights[i];
                hand[i] = sides[weight.boneIndex0];
                if (weight.weight1 > 0f)
                    hand[i] |= sides[weight.boneIndex1];
            }
            var left = new List<int>();
            var right = new List<int>();
            int[] indices = body.GetTriangles(SkinMaterial);
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                int side = hand[a] & hand[b] & hand[c];
                if (side == 1)
                    AddTriangle(left, a, b, c);
                else if (side == 2)
                    AddTriangle(right, a, b, c);
            }
            AddCap(left, LeftRim);
            AddCap(right, RightRim);
            var both = new List<int>(left.Count + right.Count);
            both.AddRange(left);
            both.AddRange(right);
            handIndices = new[] { Array.Empty<int>(), left.ToArray(), right.ToArray(), both.ToArray() };
            hands = Object.Instantiate(body);
            hands.name = "MuckVR Hands Only";
            for (int i = 0; i < hands.subMeshCount; i++)
                hands.SetTriangles(Array.Empty<int>(), i, false);
        }

        internal void Show(Transform avatar, Transform weapon, bool leftTracked, bool rightTracked)
        {
            if (showing && shownWeapon != weapon)
                Restore();
            if (!showing)
            {
                shownWeapon = weapon;
                originalSkinHidden = skin.forceRenderingOff;
                foreach (Renderer renderer in avatar.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer != skin && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                        hiddenRenderers.Add(new HiddenRenderer(renderer, weapon));
                }
                skin.sharedMesh = hands;
                showing = true;
            }

            int mask = (leftTracked ? 1 : 0) | (rightTracked ? 2 : 0);
            if (shownHands != mask)
            {
                hands.SetTriangles(handIndices[mask], SkinMaterial, false);
                skin.forceRenderingOff = originalSkinHidden || mask == 0;
                foreach (HiddenRenderer part in hiddenRenderers)
                    part.SetHandsOnly(rightTracked);
                shownHands = mask;
            }
        }

        internal void Restore()
        {
            if (!showing)
                return;
            if (skin != null)
            {
                skin.sharedMesh = body;
                skin.forceRenderingOff = originalSkinHidden;
            }
            foreach (HiddenRenderer part in hiddenRenderers)
                part.Restore();
            hiddenRenderers.Clear();
            showing = false;
            shownWeapon = null;
            shownHands = -1;
        }

        public void Dispose()
        {
            Restore();
            Object.Destroy(hands);
        }

        private static void MarkHandBones(int[] sides, int side, int wrist, VRFingerSkin.Digit[] digits)
        {
            sides[wrist] = side;
            if (digits == null)
                return;
            foreach (VRFingerSkin.Digit digit in digits)
            {
                sides[digit.RootBone] = side;
                if (!digit.IsThumb)
                    sides[digit.MiddleBone] = side;
            }
        }

        private static void AddCap(List<int> indices, int[] rim)
        {
            for (int i = 1; i + 1 < rim.Length; i++)
                AddTriangle(indices, rim[0], rim[i], rim[i + 1]);
        }

        private static void AddTriangle(List<int> indices, int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        private readonly struct HiddenRenderer
        {
            private readonly Renderer renderer;
            private readonly bool wasHidden;
            private readonly bool weapon;

            internal HiddenRenderer(Renderer renderer, Transform weaponRoot)
            {
                this.renderer = renderer;
                wasHidden = renderer.forceRenderingOff;
                weapon = weaponRoot != null &&
                    (renderer.transform == weaponRoot || renderer.transform.IsChildOf(weaponRoot));
            }

            internal void SetHandsOnly(bool rightTracked)
            {
                if (renderer != null)
                    renderer.forceRenderingOff = wasHidden || !weapon || !rightTracked;
            }

            internal void Restore()
            {
                if (renderer != null)
                    renderer.forceRenderingOff = wasHidden;
            }
        }
    }
}
