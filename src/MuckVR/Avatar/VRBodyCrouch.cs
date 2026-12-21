using UnityEngine;

namespace MuckVR
{
    /// <summary>Applies headset height to the stock avatar after animation, before arm IK.</summary>
    internal sealed class VRBodyCrouch
    {
        // Verified forefoot contacts on Cube mesh 576. The left uses the
        // outer sole vertex that supports the tucked, outward stance.
        internal static readonly Vector3 LeftToe = new Vector3(-1.0827834f, 3.0860934f, .209131f);
        internal static readonly Vector3 RightToe = new Vector3(1.234573f, 3.082272f, .001043f);
        private const float PoseResponseSeconds = .06f;
        private const float StandingAllowanceMetres = .12f;
        private const float MinSegment = .0001f;

        private readonly Transform hips;
        private readonly Transform torso;
        private readonly Transform head;
        private readonly Leg left;
        private readonly Leg right;
        private Vector3 animatedHips;
        private Quaternion animatedTorso;
        private float smoothedDrop;
        private float groundedBlend;
        private bool hasSample;
        private bool applied;

        internal float PelvisDrop { get; private set; }

        internal static VRBodyCrouch Create(Transform[] stockBones)
        {
            Transform hips = stockBones[0], torso = stockBones[1], head = stockBones[3];
            if (hips == null || torso == null || torso.parent != hips || head == null || !head.IsChildOf(torso))
                return null;

            Leg left = Leg.Create(hips, stockBones[8], stockBones[9], "Foot.L_end", LeftToe);
            Leg right = Leg.Create(hips, stockBones[10], stockBones[11], "Foot.R_end", RightToe);
            return left != null && right != null ? new VRBodyCrouch(hips, torso, head, left, right) : null;
        }

        private VRBodyCrouch(Transform hips, Transform torso, Transform head, Leg left, Leg right)
        {
            this.hips = hips;
            this.torso = torso;
            this.head = head;
            this.left = left;
            this.right = right;
        }

        internal void Apply(Transform body, float headsetDrop, float worldUnitsPerMetre, bool grounded, float deltaTime)
        {
            float response = 1f - Mathf.Exp(-deltaTime / PoseResponseSeconds);
            float groundTarget = grounded ? 1f : 0f;
            smoothedDrop = hasSample ? Mathf.Lerp(smoothedDrop, headsetDrop, response) : headsetDrop;
            groundedBlend = hasSample ? Mathf.Lerp(groundedBlend, groundTarget, response) : groundTarget;
            hasSample = true;
            float drop = ApplyStandingAllowance(smoothedDrop, worldUnitsPerMetre);
            if (drop <= MinSegment)
                return;

            Vector3 up = body.up;
            left.Capture(up);
            right.Capture(up);
            Vector3 toHead = head.position - torso.position;
            float torsoHeight = Vector3.Dot(toHead, up);
            float legReach = (left.Reach + right.Reach) * .5f;
            if (torsoHeight <= MinSegment || legReach <= MinSegment)
                return;

            float pelvisLimit = Mathf.Max(0f, Mathf.Min(left.PelvisDropLimit, right.PelvisDropLimit));
            // Divide the fold between torso and legs by their measured height.
            // The torso moves forward as the pelvis moves back, leaving the
            // head over its established tracking anchor.
            float lean = Mathf.Min(drop, pelvisLimit) / (legReach + torsoHeight);
            Quaternion tilt = Quaternion.AngleAxis(Mathf.Asin(lean) * Mathf.Rad2Deg, body.right);
            Vector3 headShift = tilt * toHead - toHead;
            PelvisDrop = Mathf.Clamp(drop + Vector3.Dot(headShift, up), 0f, pelvisLimit);

            animatedHips = hips.localPosition;
            animatedTorso = torso.localRotation;
            applied = true;
            hips.position -= Vector3.ProjectOnPlane(headShift, up) + up * PelvisDrop;
            torso.rotation = tilt * torso.rotation;

            // Use the measured stance width for the rear toe target and the
            // separation of the knee bend directions.
            Vector3 rightward = body.right;
            float stanceWidth = Mathf.Abs(Vector3.Dot(right.HipPosition - left.HipPosition, rightward));
            float thighLength = (left.ThighLength + right.ThighLength) * .5f;
            float rearStep = Mathf.Min(PelvisDrop, stanceWidth);
            Vector3 outward = rightward * (stanceWidth / Mathf.Max(MinSegment, thighLength));
            float leftForward = thighLength / Mathf.Max(MinSegment, thighLength + rearStep);
            float easeDistance = Mathf.Max(MinSegment, (left.SoleDepth + right.SoleDepth) * .5f);
            float contactWeight = groundedBlend * Mathf.SmoothStep(0f, 1f, drop / easeDistance);
            if (contactWeight > MinSegment)
            {
                left.Solve(body.forward * leftForward - outward, -rightward, -body.forward * rearStep, contactWeight);
                right.Solve(body.forward + outward, rightward, Vector3.zero, contactWeight);
            }
        }

        internal static float ApplyStandingAllowance(float drop, float worldUnitsPerMetre)
        {
            // The 01:13 headset run held close to 0.10 m of apparent drop
            // while standing and looking down. Ease into the crouch over the
            // next band so deeper motion reaches the full measured depth.
            float allowance = StandingAllowanceMetres * worldUnitsPerMetre;
            return drop * Mathf.SmoothStep(0f, 1f, (drop - allowance) / allowance);
        }

        internal void Restore()
        {
            if (!applied)
                return;

            applied = false;
            PelvisDrop = 0f;
            // Unity can destroy the avatar before its persistent VR controller resets the pose.
            if (hips != null)
                hips.localPosition = animatedHips;
            if (torso != null)
                torso.localRotation = animatedTorso;
            left.Restore();
            right.Restore();
        }

        internal void Reset()
        {
            Restore();
            hasSample = false;
        }

        private sealed class Leg
        {
            private readonly Transform thigh;
            private readonly Transform shin;
            private readonly Vector3 soleLocal;
            private Quaternion animatedThigh;
            private Quaternion animatedShin;
            private Vector3 contact;
            private float thighLength;
            private float shinLength;

            internal float Reach => thighLength + shinLength;
            internal Vector3 HipPosition => thigh.position;
            internal float ThighLength => thighLength;
            internal float SoleDepth { get; }
            internal float PelvisDropLimit { get; private set; }

            internal static Leg Create(Transform hips, Transform thigh, Transform shin, string endName, Vector3 sole)
            {
                if (thigh == null || thigh.parent != hips || shin == null || shin.parent != thigh)
                    return null;
                Transform end = shin.Find(endName);
                return end != null ? new Leg(thigh, shin, end, sole) : null;
            }

            private Leg(Transform thigh, Transform shin, Transform end, Vector3 sole)
            {
                this.thigh = thigh;
                this.shin = shin;
                soleLocal = sole;
                SoleDepth = Mathf.Abs(Vector3.Dot(end.position - shin.TransformPoint(sole), Vector3.up));
            }

            internal void Capture(Vector3 up)
            {
                animatedThigh = thigh.localRotation;
                animatedShin = shin.localRotation;
                contact = shin.TransformPoint(soleLocal);
                thighLength = Vector3.Distance(thigh.position, shin.position);
                shinLength = Vector3.Distance(shin.position, contact);
                // Retain half the lower segment in height at the deepest pose.
                PelvisDropLimit = Vector3.Dot(thigh.position - contact, up) - shinLength * .5f;
            }

            internal void Solve(Vector3 kneeDirection, Vector3 outward, Vector3 contactOffset, float weight)
            {
                Vector3 hip = thigh.position;
                Vector3 delta = contact + contactOffset - hip;
                float distance = delta.magnitude;
                if (distance <= MinSegment || thighLength <= MinSegment || shinLength <= MinSegment)
                    return;
                Vector3 axis = delta / distance;
                float span = Mathf.Clamp(distance, Mathf.Max(MinSegment, Mathf.Abs(thighLength - shinLength)), Reach);
                Vector3 bend = Vector3.ProjectOnPlane(kneeDirection, axis);
                if (bend.sqrMagnitude <= MinSegment)
                    bend = Vector3.ProjectOnPlane(outward, axis);
                float along = (thighLength * thighLength - shinLength * shinLength + span * span) / (2f * span);
                float kneeHeight = Mathf.Sqrt(Mathf.Max(0f, thighLength * thighLength - along * along));
                Vector3 knee = hip + axis * along + bend.normalized * kneeHeight;

                Quaternion thighGoal = Quaternion.FromToRotation(shin.position - hip, knee - hip) * thigh.rotation;
                thigh.rotation = thighGoal;
                Quaternion shinGoal = Quaternion.FromToRotation(shin.TransformPoint(soleLocal) - shin.position,
                    hip + axis * span - shin.position) * shin.rotation;
                Quaternion solvedThigh = thigh.localRotation;
                Quaternion solvedShin = Quaternion.Inverse(thigh.rotation) * shinGoal;
                thigh.localRotation = Quaternion.Slerp(animatedThigh, solvedThigh, weight);
                shin.localRotation = Quaternion.Slerp(animatedShin, solvedShin, weight);
            }

            internal void Restore()
            {
                if (thigh != null)
                    thigh.localRotation = animatedThigh;
                if (shin != null)
                    shin.localRotation = animatedShin;
            }
        }
    }
}
