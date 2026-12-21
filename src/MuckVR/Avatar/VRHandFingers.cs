using UnityEngine;

namespace MuckVR
{
    internal sealed class VRHandFingers
    {
        internal readonly struct Grip
        {
            public readonly Vector3 Center, Axis;
            public readonly float Radius;

            internal Grip(Vector3 center, Vector3 axis, float radius)
            {
                Center = center;
                Axis = axis.normalized;
                Radius = radius;
            }

            // A loose prop uses a sphere tangent to the palm. Shafts use the
            // existing infinite section along their measured handle axis.
            internal Grip(Vector3 center, float radius) : this(center, Vector3.zero, radius) { }

            internal Vector3 SectionOffset(Vector3 offset) =>
                Axis == Vector3.zero ? offset : Vector3.ProjectOnPlane(offset, Axis);
        }

        private const int FitSteps = 16;
        private const int ContactRefinements = 6;
        // Limits of this two-joint animation, in degrees.
        private const float RootFlex = 95f;
        private const float MiddleFlex = 110f;
        private const float ThumbFlex = 85f;
        private readonly VRFingerSkin.Digit[] digits;
        private readonly Transform[] roots, middles;
        private readonly Quaternion[] curledRoots, curledMiddles;

        // Neutral middle fingertip including the last ring's pad.
        internal Vector3 MiddlePad => digits[2].Tip +
            (digits[2].Tip - digits[2].Middle).normalized * digits[2].TipRadius;
        internal int PoseSize => roots.Length * 2;

        internal void CapturePose(Quaternion[] pose)
        {
            for (int i = 0; i < roots.Length; i++)
            {
                pose[i * 2] = roots[i].localRotation;
                pose[i * 2 + 1] = middles[i] != null ? middles[i].localRotation : Quaternion.identity;
            }
        }

        internal void SetPose(Quaternion[] from, Quaternion[] to, float blend)
        {
            for (int i = 0; i < roots.Length; i++)
            {
                roots[i].localRotation = Quaternion.Slerp(from[i * 2], to[i * 2], blend);
                if (middles[i] != null)
                    middles[i].localRotation = Quaternion.Slerp(from[i * 2 + 1], to[i * 2 + 1], blend);
            }
        }

        internal VRHandFingers(Transform wrist, VRFingerSkin.Digit[] digits, Transform[] bones,
            Vector3 palmCenter, Vector3 palmSurface)
        {
            this.digits = digits;
            roots = new Transform[digits.Length];
            middles = new Transform[digits.Length];
            curledRoots = new Quaternion[digits.Length];
            curledMiddles = new Quaternion[digits.Length];
            Vector3 outside = palmSurface - palmCenter;
            // Stop the empty-hand curl against a cross-section tangent to the
            // stock palm face. Its radius comes from the palm's measured depth.
            var closedHand = new Grip(palmSurface + outside, Vector3.right, outside.magnitude);
            string[] names = { "Little", "Ring", "Middle", "Index", "Thumb" };
            for (int i = 0; i < digits.Length; i++)
            {
                VRFingerSkin.Digit digit = digits[i];
                roots[i] = bones[digit.RootBone] = Joint(wrist, names[i] + " Base", digit.Root);
                if (!digit.IsThumb)
                    middles[i] = bones[digit.MiddleBone] = Joint(roots[i], names[i] + " Bend", digit.Middle - digit.Root);
                Fit(digit, closedHand, out curledRoots[i], out curledMiddles[i]);
            }
        }

        internal void Update(Grip grip, float blend)
        {
            for (int i = 0; i < digits.Length; i++)
            {
                Fit(digits[i], grip, out Quaternion root, out Quaternion middle);
                Apply(i, root, middle, blend);
            }
        }

        internal void UpdateEmpty(Vector2 curl, bool thumbOnStick, float blend)
        {
            for (int i = 0; i < digits.Length; i++)
            {
                float amount = i == 3 ? curl.x : curl.y;
                if (digits[i].IsThumb)
                    amount = thumbOnStick ? 1f : 0f;
                ApplyCurl(i, amount, blend);
            }
        }

        internal void UpdateTracked(VRIndexFingerSample sample, float blend)
        {
            // This is the order extracted from the stock Muck hand mesh.
            ApplyCurl(0, sample.Little, blend);
            ApplyCurl(1, sample.Ring, blend);
            ApplyCurl(2, sample.Middle, blend);
            ApplyCurl(3, sample.Index, blend);
            ApplyCurl(4, sample.Thumb, blend);
        }

        private void ApplyCurl(int digit, float amount, float blend) =>
            Apply(digit, Quaternion.Slerp(Quaternion.identity, curledRoots[digit], amount),
                Quaternion.Slerp(Quaternion.identity, curledMiddles[digit], amount), blend);

        private void Apply(int digit, Quaternion root, Quaternion middle, float blend)
        {
            roots[digit].localRotation = Quaternion.Slerp(roots[digit].localRotation, root, blend);
            if (middles[digit] != null)
                middles[digit].localRotation = Quaternion.Slerp(middles[digit].localRotation, middle, blend);
        }

        internal static void Fit(VRFingerSkin.Digit digit, Grip grip, out Quaternion root, out Quaternion middle)
        {
            root = middle = Quaternion.identity;
            if (grip.Radius <= 0f)
                return;

            Vector3 forward = (digit.IsThumb ? digit.Tip : digit.Middle) - digit.Root;
            Vector3 towards = Vector3.back;
            if (digit.IsThumb)
            {
                // Oppose the other digits toward the held shaft.
                towards = -grip.SectionOffset(digit.Root - grip.Center);
            }
            Vector3 axis = Vector3.Cross(forward, towards).normalized;
            if (axis.sqrMagnitude < .5f)
                return;

            float openGap = Clearance(digit, grip, axis, 0f);
            // The stock hand can already touch a large handle at a knuckle.
            // Permit its neutral contact, then look for the first new contact.
            float limit = Mathf.Min(0f, openGap);
            float bestGap = openGap;
            float best = 0f;
            float previous = 0f;
            for (int step = 1; step <= FitSteps; step++)
            {
                float amount = (float)step / FitSteps;
                float gap = Clearance(digit, grip, axis, amount);
                if (gap < limit)
                {
                    for (int refine = 0; refine < ContactRefinements; refine++)
                    {
                        float test = (previous + amount) * .5f;
                        if (Clearance(digit, grip, axis, test) >= limit)
                            previous = test;
                        else
                            amount = test;
                    }
                    best = previous;
                    break;
                }
                if (gap <= bestGap)
                {
                    bestGap = gap;
                    best = amount;
                }
                previous = amount;
            }

            root = Quaternion.AngleAxis((digit.IsThumb ? ThumbFlex : RootFlex) * best, axis);
            if (!digit.IsThumb)
                middle = Quaternion.AngleAxis(MiddleFlex * best, axis);
        }

        private static float Clearance(VRFingerSkin.Digit digit, Grip grip, Vector3 axis, float amount)
        {
            Quaternion root = Quaternion.AngleAxis((digit.IsThumb ? ThumbFlex : RootFlex) * amount, axis);
            if (digit.IsThumb)
            {
                Vector3 tip = digit.Root + root * (digit.Tip - digit.Root);
                // The thumb base shares the palm's contact. Its pad supplies
                // the independent stopping point on the front of the handle.
                return grip.SectionOffset(tip - grip.Center).magnitude - digit.TipRadius - grip.Radius;
            }

            Vector3 mid = digit.Root + root * (digit.Middle - digit.Root);
            Quaternion middle = Quaternion.AngleAxis(MiddleFlex * amount, axis);
            Vector3 end = mid + root * middle * (digit.Tip - digit.Middle);
            return Mathf.Min(SegmentGap(digit.Root, mid, digit.RootRadius, digit.MiddleRadius, grip, .25f),
                SegmentGap(mid, end, digit.MiddleRadius, digit.TipRadius, grip, 0f));
        }

        private static float SegmentGap(Vector3 a, Vector3 b, float aRadius, float bRadius, Grip grip, float start)
        {
            Vector3 offset = grip.SectionOffset(a - grip.Center);
            Vector3 delta = grip.SectionOffset(b - a);
            float t = delta.sqrMagnitude > .000001f ? Mathf.Clamp(-Vector3.Dot(offset, delta) / delta.sqrMagnitude, start, 1f) : start;
            return (offset + delta * t).magnitude - Mathf.Lerp(aRadius, bRadius, t) - grip.Radius;
        }

        private static Transform Joint(Transform parent, string name, Vector3 point)
        {
            var joint = new GameObject(name).transform;
            joint.SetParent(parent, false);
            joint.localPosition = point;
            return joint;
        }
    }
}
