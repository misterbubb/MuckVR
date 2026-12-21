using UnityEngine;

namespace MuckVR
{
    internal static class VRCameraController
    {
        private static PlayerMovement player;
        private static Vector3 roomAnchor;
        private static float rigScale;
        private static Vector3 lastHeadPlanarOffset;
        private static Quaternion movementYaw = Quaternion.identity;
        private static bool trackedLastFrame;
        private static MoveCamera.CameraState? cameraState;
        private static Vector3 observerAnchor;

        private static Quaternion RigYaw => Quaternion.Euler(0f, VRManager.Instance.SnapTurnYaw, 0f);

        internal static bool UpdateVRCamera(MoveCamera camera)
        {
            VRManager rig = VRManager.Instance;
            PlayerMovement localPlayer = PlayerMovement.Instance;
            if (rig == null || localPlayer == null || rig.HMD == null || VRLoadFreeze.Active)
                return false;

            if (player != localPlayer || cameraState != MoveCamera.CameraState.Player)
            {
                player = localPlayer;
                cameraState = MoveCamera.CameraState.Player;
                roomAnchor = Planar(rig.HMD.localPosition);
                lastHeadPlanarOffset = Vector3.zero;
                trackedLastFrame = false;
                rigScale = VRCalibration.Scale;
            }

            float floorOffset;
            if (VRCalibration.Instance == null ||
                !VRCalibration.Instance.TryGetFloorOffset(player, camera, rig, out floorOffset))
            {
                // Follow the authored game camera while waiting for a standing
                // height sample. Leaving the rig at the menu origin would strand the view.
                floorOffset = camera.offset.y - VRCalibration.Scale * rig.HMD.localPosition.y;
            }

            float nextScale = VRCalibration.Scale;
            if (rig.HeadTracked && (!trackedLastFrame || nextScale != rigScale))
                AnchorAtHeadOffset(rig, lastHeadPlanarOffset, nextScale);
            rigScale = nextScale;
            trackedLastFrame = rig.HeadTracked;
            rig.transform.localScale = Vector3.one * rigScale;
            rig.transform.SetPositionAndRotation(
                player.transform.position + Vector3.up * floorOffset - RigYaw * (roomAnchor * rigScale),
                RigYaw);

            if (trackedLastFrame)
                lastHeadPlanarOffset = Planar(rig.HMD.position - player.transform.position);
            camera.transform.SetPositionAndRotation(rig.HMD.position, rig.HMD.rotation);
            return true;
        }

        internal static void UpdateObserverCamera(MoveCamera camera)
        {
            VRManager rig = VRManager.Instance;
            if (rig == null || rig.HMD == null || VRLoadFreeze.Active)
                return;

            if (cameraState != camera.state)
            {
                cameraState = camera.state;
                trackedLastFrame = false;
                observerAnchor = rig.HMD.localPosition;
            }
            rig.transform.SetPositionAndRotation(
                camera.transform.position - RigYaw * (observerAnchor * VRCalibration.Scale), RigYaw);
        }

        internal static void ApplyHeadDirection(PlayerInput input)
        {
            VRManager rig = VRManager.Instance;
            if (rig == null || !rig.HeadTracked || PlayerMovement.Instance == null)
                return;

            Quaternion headsetRotation = RigYaw * rig.HMD.localRotation;
            Vector3 forward = HeadPlanarForward(headsetRotation);
            if (forward.sqrMagnitude > Mathf.Epsilon)
                movementYaw = Quaternion.LookRotation(forward, Vector3.up);

            Transform orientation = PlayerMovement.Instance.orientation;
            if (orientation != null)
                orientation.rotation = movementYaw;
            input.cameraRot = headsetRotation.eulerAngles;
        }

        internal static Vector3 HeadPlanarForward(Quaternion rotation)
        {
            Vector3 forward = Planar(rotation * Vector3.forward);
            Vector3 right = Planar(rotation * Vector3.right);
            // When looking almost straight up or down, the right vector
            // keeps the heading continuous across vertical.
            return forward.sqrMagnitude < right.sqrMagnitude * .25f ? Vector3.Cross(right, Vector3.up) : forward;
        }

        internal static void SnapTurn(float degrees)
        {
            if (!Turn(degrees, out _))
                return;
            VRMeleeCombat.CancelForRigTurn();
            VRManager.Instance.ResetDesktopFraming();
        }

        internal static void SmoothTurn(float degrees)
        {
            if (Turn(degrees, out Vector3 pivot))
                VRMeleeCombat.RebaseForSmoothTurn(pivot, Quaternion.Euler(0f, degrees, 0f));
        }

        private static bool Turn(float degrees, out Vector3 pivot)
        {
            VRManager rig = VRManager.Instance;
            pivot = default;
            if (rig == null || !rig.HeadTracked || degrees == 0f)
                return false;

            Vector3 headPosition = Planar(rig.HMD.localPosition);
            pivot = rig.transform.TransformPoint(headPosition);
            Vector3 headOffset = RigYaw * ((headPosition - roomAnchor) * rigScale);
            rig.SnapTurnYaw = Mathf.Repeat(rig.SnapTurnYaw + degrees, 360f);
            if (rigScale > 0f)
            {
                AnchorAtHeadOffset(rig, headOffset, rigScale);
                lastHeadPlanarOffset = headOffset;
            }
            return true;
        }

        internal static void MoveRoomScale(PlayerMovement currentPlayer)
        {
            VRManager rig = VRManager.Instance;
            if (!MuckVRPlugin.RoomScaleMovement.Value || rig == null || !rig.HeadTracked ||
                !trackedLastFrame || player != currentPlayer || cameraState != MoveCamera.CameraState.Player ||
                VRCalibration.Scale != rigScale)
                return;

            Rigidbody body = currentPlayer.GetRb();
            Collider capsule = currentPlayer.GetPlayerCollider();
            if (body == null || body.isKinematic || capsule == null || !capsule.enabled)
                return;

            Vector3 head = Planar(rig.HMD.localPosition);
            Vector3 requested = RigYaw * ((head - roomAnchor) * rigScale);
            float skin = capsule.contactOffset;
            if (requested.sqrMagnitude <= Mathf.Max(skin * skin * 0.0625f, Mathf.Epsilon))
                return;

            Vector3 start = body.position;
            Vector3 allowed = Sweep(body, capsule, requested, out Vector3 wallNormal);
            body.position = start + allowed;

            Vector3 normal = Planar(wallNormal).normalized;
            Vector3 remainder = requested - allowed;
            if (normal.sqrMagnitude > 0f && Vector3.Dot(remainder, normal) < 0f)
            {
                // Continue across the face of a wall when walking into it obliquely.
                Vector3 alongWall = remainder - Vector3.Project(remainder, normal);
                body.position += Sweep(body, capsule, alongWall, out _);
            }

            // The game interpolates this Rigidbody. Consume the tracking delta
            // only after its visible root also reflects the collision-checked move.
            if (body.position != start)
            {
                body.transform.position = body.position;
                Physics.SyncTransforms();
            }
            roomAnchor = head;
        }

        private static Vector3 Sweep(Rigidbody body, Collider capsule, Vector3 delta, out Vector3 normal)
        {
            normal = Vector3.zero;
            float distance = delta.magnitude;
            if (distance <= Mathf.Epsilon)
                return Vector3.zero;

            Vector3 direction = delta / distance;
            float allowed = distance;
            foreach (RaycastHit hit in body.SweepTestAll(direction, distance + capsule.contactOffset,
                QueryTriggerInteraction.Ignore))
            {
                Collider obstacle = hit.collider;
                if (obstacle == null || obstacle.attachedRigidbody == body ||
                    Physics.GetIgnoreLayerCollision(capsule.gameObject.layer, obstacle.gameObject.layer) ||
                    Physics.GetIgnoreCollision(capsule, obstacle) || Vector3.Dot(direction, hit.normal) >= 0f)
                    continue;

                float limit = Mathf.Max(0f, hit.distance - capsule.contactOffset);
                if (limit < allowed)
                {
                    allowed = limit;
                    normal = hit.normal;
                }
            }
            return direction * allowed;
        }

        private static void AnchorAtHeadOffset(VRManager rig, Vector3 headOffset, float scale)
        {
            roomAnchor = Planar(rig.HMD.localPosition) - Quaternion.Inverse(RigYaw) * (headOffset / scale);
        }

        private static Vector3 Planar(Vector3 vector) => new Vector3(vector.x, 0f, vector.z);
    }
}
