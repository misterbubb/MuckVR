using UnityEngine;

namespace MuckVR
{
    /// <summary>Drives the local avatar's original skinned arm and hand.</summary>
    internal sealed class VRLocalArmRig
    {
        // The stock arm ends in an unweighted fingertip marker on the combined
        // forearm/hand bone. This check also guards the grip-frame mapping below.
        private const float ForearmLeafY = 2.6612358f;
        private const float Tolerance = 0.0001f;
        private const float BowPoseHoldSeconds = .15f;
        private const float ElbowTurnSpeed = 1080f;

        private readonly Transform shoulder;
        private readonly Transform forearm;
        private readonly Transform wrist;
        private readonly Transform armSpace;
        private readonly Transform gripBone;
        private readonly Vector3 gripPointLocal;
        private readonly Vector3 shoulderRestPosition;
        private readonly Vector3 restShoulderSpan;
        private readonly Quaternion shoulderRest;
        private readonly Quaternion forearmRest;
        private readonly Vector3 endPointLocal;
        private readonly Vector3 wristToGrip;
        private readonly Quaternion forearmInGrip;
        private readonly float upperLength;
        private readonly float lowerLength;
        private readonly float shoulderTravelLimit;
        private readonly VRRenderModel controllerModel;
        private readonly VRControllerGrip controllerGrip = new VRControllerGrip();

        private Vector3 bend;
        private Vector3 lastReachAxis;
        private Quaternion lastForearmRotation;
        private Quaternion lastSolvedForearm;
        private Vector3 lastSolvedArmAxis;
        private Pose lastGripInTrackingSpace;
        private float lastTrackedAt = float.NegativeInfinity;
        private int lastTrackedDevice = -1;
        private float gripErrorWorld;
        private float shoulderTravelWorld;
        private bool reachLimited;
        internal bool IsActive { get; private set; }

        private static bool SupportsStockArm(Transform shoulder, Transform forearm, Transform leaf, Transform wrist)
        {
            if (shoulder == null || shoulder.parent == null || forearm == null || leaf == null ||
                forearm.parent != shoulder || leaf.parent != (wrist != null ? wrist : forearm) ||
                (wrist != null && wrist.parent != forearm))
                return false;

            Vector3 leafPosition = leaf.localPosition + (wrist != null ? wrist.localPosition : Vector3.zero);
            return (leafPosition - Vector3.up * ForearmLeafY).sqrMagnitude < Tolerance * Tolerance;
        }

        internal static void CreatePair(Transform body, Transform leftShoulder, Transform leftForearm, Transform leftTip,
            Transform rightShoulder, Transform rightForearm, Transform rightTip, Transform weapon,
            Transform leftController, Transform rightController, VRStockWristSkin skin,
            out VRLocalArmRig left, out VRLocalArmRig right)
        {
            left = null;
            right = null;
            Transform rightWrist = skin?.RightWrist;
            Transform leftWrist = skin?.LeftWrist;
            bool preview = leftController == null && rightController == null;
            if (!SupportsStockArm(rightShoulder, rightForearm, rightTip, rightWrist) ||
                (preview ? skin == null : weapon == null || weapon.parent != rightTip))
                return;

            // The stock right hand has its thumb on forearm-local +X and its
            // palm facing -Z. OpenXR grip forward points toward the thumb.
            // Grip right points into the right
            // palm and away from the left palm, as defined in the grip pose spec.
            Vector3 thumb = rightForearm.right;
            Vector3 intoPalm = rightForearm.forward;
            Vector3 gripUp = Vector3.Cross(thumb, intoPalm);
            if (rightController != null || preview)
                right = new VRLocalArmRig(rightShoulder, leftShoulder, rightForearm, rightWrist, rightController,
                    new Pose(skin?.RightPalmPosition ?? weapon.position, Quaternion.LookRotation(thumb, gripUp)));

            if ((leftController != null || preview) && SupportsStockArm(leftShoulder, leftForearm, leftTip, leftWrist))
            {
                Vector3 leftPosition = skin?.LeftPalmPosition ??
                    body.TransformPoint(Reflect(body.InverseTransformPoint(weapon.position)));
                Vector3 leftForward = body.TransformDirection(Reflect(body.InverseTransformDirection(thumb)));
                Vector3 leftUp = body.TransformDirection(Reflect(body.InverseTransformDirection(gripUp)));
                left = new VRLocalArmRig(leftShoulder, rightShoulder, leftForearm, leftWrist, leftController,
                    new Pose(leftPosition, Quaternion.LookRotation(leftForward, leftUp)));
            }
        }

        private VRLocalArmRig(Transform shoulder, Transform otherShoulder, Transform forearm, Transform wrist,
            Transform controller, Pose restGrip)
        {
            this.shoulder = shoulder;
            this.forearm = forearm;
            this.wrist = wrist;
            armSpace = shoulder.parent;
            gripBone = wrist != null ? wrist : forearm;
            gripPointLocal = gripBone.InverseTransformPoint(restGrip.position);
            shoulderRestPosition = shoulder.localPosition;
            shoulderRest = shoulder.localRotation;
            forearmRest = forearm.localRotation;
            endPointLocal = wrist != null ? wrist.localPosition : forearm.InverseTransformPoint(restGrip.position);
            forearmInGrip = Quaternion.Inverse(restGrip.rotation) * forearm.rotation;
            Vector3 elbow = armSpace.InverseTransformPoint(forearm.position);
            Vector3 endPoint = armSpace.InverseTransformPoint(forearm.TransformPoint(endPointLocal));
            upperLength = Vector3.Distance(shoulder.localPosition, elbow);
            lowerLength = Vector3.Distance(elbow, endPoint);
            if (wrist != null)
            {
                Vector3 offset = armSpace.InverseTransformPoint(restGrip.position) - endPoint;
                wristToGrip = Quaternion.Inverse(shoulderRest * forearmRest) * offset;
                if (otherShoulder != null)
                {
                    restShoulderSpan = shoulderRestPosition - armSpace.InverseTransformPoint(otherShoulder.position);
                    shoulderTravelLimit = restShoulderSpan.magnitude * 0.5f;
                }
            }
            controllerModel = controller != null ? controller.GetComponent<VRRenderModel>() : null;
        }

        internal void UpdatePose(int deviceIndex, Transform controller, Transform body, Transform otherShoulder, Transform head,
            bool holdBriefTrackingLoss = false, bool tracked = true)
        {
            Transform trackingSpace = controller != null ? controller.parent : null;
            if (tracked && controllerGrip.TryGetWorldPose(deviceIndex, controller, out Pose grip))
            {
                if (holdBriefTrackingLoss && trackingSpace != null)
                {
                    lastGripInTrackingSpace = new Pose(trackingSpace.InverseTransformPoint(grip.position),
                        Quaternion.Inverse(trackingSpace.rotation) * grip.rotation);
                    lastTrackedAt = Time.unscaledTime;
                    lastTrackedDevice = deviceIndex;
                }
                else
                {
                    lastTrackedDevice = -1;
                }
                ApplyGripPose(grip, body, otherShoulder, head, Time.unscaledDeltaTime);
            }
            else if (holdBriefTrackingLoss && trackingSpace != null && IsActive &&
                CanHoldBowPose(deviceIndex, lastTrackedDevice, Time.unscaledTime - lastTrackedAt))
            {
                // Keep the same skin and pose through short occlusion behind the
                // shoulder. The bow still requires live tracking for interaction.
                ApplyGripPose(VRControllerGrip.ToWorld(trackingSpace, lastGripInTrackingSpace),
                    body, otherShoulder, head, Time.unscaledDeltaTime);
            }
            else
                Suspend();
        }

        internal static bool CanHoldBowPose(int deviceIndex, int lastDevice, float elapsed) =>
            deviceIndex >= 0 && deviceIndex == lastDevice && elapsed >= 0f && elapsed <= BowPoseHoldSeconds;

        internal void ApplyWristPose(Pose pose, Transform body, Transform otherShoulder, Transform head)
        {
            Vector3 gripOffset = pose.rotation * Vector3.Scale(gripPointLocal, gripBone.lossyScale);
            ApplyGripPose(new Pose(pose.position + gripOffset, pose.rotation * Quaternion.Inverse(forearmInGrip)),
                body, otherShoulder, head, 0f);
        }

        internal void ApplyGripPose(Pose grip, Transform body, Transform otherShoulder, Transform head, float deltaTime)
        {
            shoulder.localRotation = shoulderRest;
            forearm.localRotation = forearmRest;
            // Solve in the torso's coordinate space so the prefab's model and
            // parent scales do not distort the two segment lengths.
            Quaternion trackedForearm = Quaternion.Inverse(armSpace.rotation) * grip.rotation * forearmInGrip;
            // Solve to the wrist joint or, on the stock fallback, to the grip.
            Vector3 endTarget = armSpace.InverseTransformPoint(grip.position) - trackedForearm * wristToGrip;
            if (shoulderTravelLimit > 0f)
                shoulder.localPosition = shoulderRestPosition + GetShoulderTravel(endTarget);
            Vector3 shoulderPosition = shoulder.localPosition;
            Vector3 stockEnd = armSpace.InverseTransformPoint(forearm.TransformPoint(endPointLocal));
            // Base elbow direction on the rest shoulders so moving one arm
            // cannot change the other arm's bend direction.
            Vector3 pole = shoulderTravelLimit > 0f ? restShoulderSpan :
                shoulderPosition - armSpace.InverseTransformPoint(otherShoulder.position);
            if (head != null)
            {
                Vector3 up = armSpace.InverseTransformVector(body.up).normalized;
                Vector3 poleOrigin = shoulderTravelLimit > 0f ? shoulderRestPosition : shoulderPosition;
                Vector3 toHead = armSpace.InverseTransformPoint(head.position) - poleOrigin;
                pole -= up * Mathf.Abs(Vector3.Dot(toHead, up));
            }
            Vector3 reachAxis = (endTarget - shoulderPosition).normalized;
            if (lastReachAxis != Vector3.zero && reachAxis != Vector3.zero &&
                Vector3.Dot(lastReachAxis, reachAxis) > -1f + Tolerance)
                bend = Quaternion.FromToRotation(lastReachAxis, reachAxis) * bend;
            Vector3 elbow = SolveElbow(shoulderPosition, endTarget, upperLength, lowerLength,
                stockEnd - shoulderPosition, pole, ref bend, out Vector3 reachableEnd, deltaTime);
            lastReachAxis = reachAxis;

            Vector3 stockElbow = armSpace.InverseTransformPoint(forearm.position);
            shoulder.localRotation = Quaternion.FromToRotation(stockElbow - shoulderPosition,
                elbow - shoulderPosition) * shoulderRest;

            Vector3 posedElbow = armSpace.InverseTransformPoint(forearm.position);
            Vector3 armAxis = (reachableEnd - posedElbow).normalized;
            Vector3 stockArmAxis = armSpace.InverseTransformPoint(forearm.TransformPoint(endPointLocal)) - posedElbow;
            Quaternion aimedForearm = Quaternion.FromToRotation(stockArmAxis, armAxis) * shoulder.localRotation * forearmRest;

            // Roll along the solved forearm axis. The wrist handles the rest of
            // the orientation without changing either arm segment's length.
            Quaternion roll = trackedForearm * Quaternion.Inverse(aimedForearm);
            Quaternion posedForearm;
            if (wrist != null)
            {
                // Transport the previous roll with the solved forearm. When a
                // folded wrist points back along it, the twist extracted from
                // the controller becomes ambiguous. The independent wrist
                // still reaches the exact tracked orientation.
                Quaternion carried = IsActive
                    ? Quaternion.FromToRotation(lastSolvedArmAxis, armAxis) * lastSolvedForearm
                    : aimedForearm;
                posedForearm = BlendForearmRoll(roll, armAxis, aimedForearm, carried);
            }
            else
            {
                if (!TryGetTwist(roll, armAxis, out Quaternion twist) && IsActive)
                {
                    Quaternion previous = shoulder.localRotation * lastForearmRotation;
                    TryGetTwist(previous * Quaternion.Inverse(aimedForearm), armAxis, out twist);
                }
                posedForearm = twist * aimedForearm;
            }
            forearm.localRotation = Quaternion.Inverse(shoulder.localRotation) * posedForearm;
            if (wrist != null)
                wrist.localRotation = Quaternion.Inverse(posedForearm) * trackedForearm;
            lastForearmRotation = forearm.localRotation;
            lastSolvedForearm = posedForearm;
            lastSolvedArmAxis = armAxis;
            reachLimited = (reachableEnd - endTarget).sqrMagnitude > Tolerance * Tolerance;
            gripErrorWorld = Vector3.Distance(grip.position, gripBone.TransformPoint(gripPointLocal));
            if (shoulderTravelLimit > 0f)
                shoulderTravelWorld = armSpace.TransformVector(shoulderPosition - shoulderRestPosition).magnitude;

            if (!IsActive && controllerModel != null)
                controllerModel.SetMeshVisible(false);
            IsActive = true;
        }

        private Vector3 GetShoulderTravel(Vector3 wristTarget)
        {
            Vector3 toWrist = wristTarget - shoulderRestPosition;
            float distance = toWrist.magnitude;
            float extendedReach = upperLength + lowerLength;
            if (distance <= extendedReach)
                return Vector3.zero;

            // Keep the full stock arm available before translating the
            // shoulder. Extra travel only closes the remaining reach gap.
            float shoulderReach = Mathf.Min(shoulderTravelLimit, distance - extendedReach);
            return toWrist * (shoulderReach / distance);
        }

        internal string GripReport(float worldUnitsPerMeter)
        {
            if (!IsActive)
                return "inactive";
            float millimetersPerWorldUnit = 1000f / Mathf.Max(worldUnitsPerMeter, 0.001f);
            string error = $"{gripErrorWorld * millimetersPerWorldUnit:0.0} mm";
            if (reachLimited)
                error += " (reach limited)";
            if (shoulderTravelWorld > Tolerance)
                error += $" (shoulder travel {shoulderTravelWorld * millimetersPerWorldUnit:0.0} mm)";
            return error;
        }

        internal static Vector3 SolveElbow(Vector3 shoulder, Vector3 grip, float upperLength, float lowerLength,
            Vector3 restDirection, Vector3 pole, ref Vector3 previousBend, out Vector3 reachableGrip, float deltaTime)
        {
            Vector3 target = grip - shoulder;
            float actualDistance = target.magnitude;
            Vector3 axis = actualDistance > Tolerance ? target / actualDistance : restDirection.normalized;
            float distance = Mathf.Clamp(actualDistance, Mathf.Max(Tolerance, Mathf.Abs(upperLength - lowerLength)),
                upperLength + lowerLength);
            reachableGrip = shoulder + axis * distance;

            Vector3 hint = Vector3.ProjectOnPlane(pole, axis);
            Vector3 previous = Vector3.ProjectOnPlane(previousBend, axis);
            float poleLength = pole.magnitude;
            float confidence = poleLength > Tolerance ? Mathf.Clamp01(hint.magnitude / poleLength) : 0f;
            Vector3 bend = confidence > Tolerance ? hint.normalized : previous.normalized;
            if (previous.sqrMagnitude > Tolerance && confidence > Tolerance)
            {
                // Near the shoulder-to-wrist line the projected pole can flip
                // sides. Turn around the elbow circle toward the real pole;
                // the previous bend controls continuity, never the final side.
                float angle = Vector3.SignedAngle(previous, bend, axis);
                float limit = ElbowTurnSpeed * Mathf.Clamp(deltaTime, 0f, 1f / 30f);
                float turn = Mathf.Clamp(angle, -limit, limit) * confidence;
                bend = Quaternion.AngleAxis(turn, axis) * previous.normalized;
            }
            if (bend.sqrMagnitude < Tolerance)
            {
                Vector3 fallback = Mathf.Abs(axis.y) < Mathf.Abs(axis.x) ? Vector3.up : Vector3.right;
                bend = Vector3.ProjectOnPlane(fallback, axis).normalized;
            }
            previousBend = bend;

            float along = (upperLength * upperLength - lowerLength * lowerLength + distance * distance) / (2f * distance);
            float height = distance < upperLength + lowerLength
                ? Mathf.Sqrt(Mathf.Max(0f, upperLength * upperLength - along * along)) : 0f;
            return shoulder + axis * along + bend * height;
        }

        private static bool TryGetTwist(Quaternion rotation, Vector3 axis, out Quaternion twist)
        {
            float along = Vector3.Dot(new Vector3(rotation.x, rotation.y, rotation.z), axis);
            if (along * along + rotation.w * rotation.w < Tolerance * Tolerance)
            {
                twist = Quaternion.identity;
                return false;
            }
            Vector3 imaginary = axis * along;
            twist = new Quaternion(imaginary.x, imaginary.y, imaginary.z, rotation.w).normalized;
            return true;
        }

        internal static Quaternion BlendForearmRoll(Quaternion roll, Vector3 armAxis, Quaternion aimed, Quaternion carried)
        {
            if (!TryGetTwist(roll, armAxis, out Quaternion twist))
                return carried;
            float along = Vector3.Dot(new Vector3(roll.x, roll.y, roll.z), armAxis);
            float confidence = Mathf.Clamp01(along * along + roll.w * roll.w);
            return Quaternion.Slerp(carried, twist * aimed, confidence);
        }

        internal void Suspend()
        {
            if (!IsActive)
                return;

            if (shoulder != null)
            {
                shoulder.localRotation = shoulderRest;
                if (shoulderTravelLimit > 0f)
                    shoulder.localPosition = shoulderRestPosition;
            }
            if (forearm != null)
                forearm.localRotation = forearmRest;
            if (wrist != null)
                wrist.localRotation = Quaternion.identity;
            bend = Vector3.zero;
            lastReachAxis = Vector3.zero;
            lastTrackedDevice = -1;
            if (controllerModel != null)
                controllerModel.SetMeshVisible(true);
            IsActive = false;
        }

        private static Vector3 Reflect(Vector3 vector) => new Vector3(-vector.x, vector.y, vector.z);
    }
}
