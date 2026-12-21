using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MuckVR
{
    internal static class VRPickupRelease
    {
        private static Collider[] releaseOverlaps = new Collider[16];

        internal static bool Drop(VRPickupTarget target, Pose pose, Vector3 controllerPosition,
            Vector3 handVelocity, Vector3 handSpin, out VRPickupMotion motion)
            => Launch(GetBody(target), pose, controllerPosition, handVelocity, handSpin, out motion);

        internal static bool Launch(Rigidbody body, Pose pose, Vector3 controllerPosition,
            Vector3 handVelocity, Vector3 handSpin, out VRPickupMotion motion)
        {
            motion = default;
            if (body == null)
                return false;

            pose = SeparateFromWorld(body, pose);
            Vector3 center = pose.position + pose.rotation * Vector3.Scale(body.centerOfMass, body.transform.lossyScale);
            motion = new VRPickupMotion(pose, handVelocity + Vector3.Cross(handSpin, center - controllerPosition), handSpin);
            Apply(body, motion, landed: false);
            return true;
        }

        private static Pose SeparateFromWorld(Rigidbody body, Pose pose)
        {
            BoxCollider shape = body.GetComponent<BoxCollider>();
            if (shape == null)
                shape = body.GetComponentInChildren<BoxCollider>();
            if (shape == null || shape.isTrigger)
                return pose;

            Transform shapeTransform = shape.transform;
            Transform root = body.transform;
            Quaternion fromRoot = Quaternion.Inverse(root.rotation);
            Vector3 shapeOffset = fromRoot * (shapeTransform.position - root.position);
            Quaternion shapeRotation = pose.rotation * fromRoot * shapeTransform.rotation;
            Vector3 halfSize = Vector3.Scale(shape.size * .5f, shapeTransform.lossyScale);
            Vector3 shapeCenter = shapeRotation * Vector3.Scale(shape.center, shapeTransform.lossyScale);
            PhysicsScene physics = body.gameObject.scene.GetPhysicsScene();

            // A prop regains its native size when let go. Preserve the visible pose
            // wherever possible and separate from surfaces using the actual collider.
            for (int pass = 0; pass < 4; pass++)
            {
                Vector3 shapePosition = pose.position + pose.rotation * shapeOffset;
                int count;
                while ((count = physics.OverlapBox(shapePosition + shapeCenter, halfSize,
                    releaseOverlaps, shapeRotation, VRPickupTargeting.WorldBarriers, QueryTriggerInteraction.Ignore)) ==
                    releaseOverlaps.Length)
                    Array.Resize(ref releaseOverlaps, releaseOverlaps.Length * 2);

                float deepest = 0f;
                Vector3 correction = Vector3.zero;
                for (int i = 0; i < count; i++)
                {
                    Collider other = releaseOverlaps[i];
                    if (other.attachedRigidbody == body || Physics.GetIgnoreLayerCollision(shape.gameObject.layer, other.gameObject.layer))
                        continue;
                    if (Physics.ComputePenetration(shape, shapePosition, shapeRotation, other,
                        other.transform.position, other.transform.rotation, out Vector3 direction, out float distance) && distance > deepest)
                    {
                        deepest = distance;
                        correction = direction * distance;
                    }
                }
                if (deepest == 0f)
                    break;
                pose.position += correction;
            }
            return pose;
        }

        internal static Rigidbody Apply(VRPickupTarget target, VRPickupMotion motion, bool landed)
        {
            Rigidbody body = GetBody(target);
            if (body != null)
                Apply(body, motion, landed);
            return body;
        }

        internal static Rigidbody ApplyAuthoritative(VRPickupTarget target, ref VRPickupMotion motion)
        {
            Rigidbody body = GetBody(target);
            if (body != null)
            {
                motion = new VRPickupMotion(SeparateFromWorld(body, motion.Pose), motion.Velocity, motion.Spin);
                Apply(body, motion, landed: false);
            }
            return body;
        }

        private static Rigidbody GetBody(VRPickupTarget target)
        {
            if (!VRPickupPatches.CanGrab(target))
                return null;
            GameObject source = target.Source.gameObject;
            Rigidbody body = source.GetComponent<Rigidbody>();
            if (body == null && target.Source is PickupInteract)
                body = AddForagePhysics(target);
            return body;
        }

        private static void Apply(Rigidbody body, VRPickupMotion motion, bool landed)
        {
            Pose pose = motion.Pose;
            // The original renderer becomes visible on this frame. Align it
            // now instead of waiting for the next interpolated physics step.
            body.transform.SetPositionAndRotation(pose.position, pose.rotation);
            body.position = pose.position;
            body.rotation = pose.rotation;
            body.isKinematic = false;
            body.velocity = landed ? Vector3.zero : motion.Velocity;
            body.angularVelocity = landed ? Vector3.zero : motion.Spin;
            if (landed)
                body.Sleep();
            else
                body.WakeUp();
        }

        private static Rigidbody AddForagePhysics(VRPickupTarget target)
        {
            // Give the original registered pickup the same kind of physics
            // body as a normal stack without changing the world registry.
            GameObject source = target.Source.gameObject;
            var body = source.AddComponent<Rigidbody>();
            var template = ItemManager.Instance?.dropItem?.GetComponent<Rigidbody>();
            if (template != null)
            {
                body.mass = template.mass;
                body.drag = template.drag;
                body.angularDrag = template.angularDrag;
                body.maxAngularVelocity = template.maxAngularVelocity;
            }
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            // Keep the vanilla Interact trigger. Its physics layer differs
            // from the layer of a dropped stack's solid collider.
            var collision = new GameObject("MuckVR Forage Collider") { layer = LayerMask.NameToLayer("Pickup") };
            collision.transform.SetParent(source.transform, false);
            var box = collision.AddComponent<BoxCollider>();
            Bounds mesh = target.Filter.sharedMesh.bounds;
            box.center = mesh.center;
            box.size = mesh.size;
            return body;
        }
    }
}
