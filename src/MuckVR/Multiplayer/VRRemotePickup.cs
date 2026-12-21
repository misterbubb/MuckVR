using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRRemotePickup : IDisposable
    {
        private const float FollowResponse = .06f;
        internal readonly VRPickupTarget Target;
        private readonly GameObject visual;
        private readonly bool rendererWasHidden;
        private readonly Collider[] colliders;
        private readonly bool[] colliderWasEnabled;
        private readonly Rigidbody body;
        private readonly bool wasKinematic, wasSleeping;
        private readonly CollisionDetectionMode detectionMode;
        private readonly Vector3 velocity, spin;
        private bool posed;
        private VRPickupCarryPose displayed;

        internal VRRemotePickup(VRPickupTarget target)
        {
            Target = target;
            visual = new GameObject("MuckVR Remote Carried Item") { layer = target.Filter.gameObject.layer };
            visual.AddComponent<MeshFilter>().sharedMesh = target.Filter.sharedMesh;
            target.ApplyCarryMaterial(visual.AddComponent<MeshRenderer>());
            rendererWasHidden = target.Renderer.forceRenderingOff;
            target.Renderer.forceRenderingOff = true;

            colliders = target.Source.GetComponentsInChildren<Collider>(true);
            colliderWasEnabled = new bool[colliders.Length];
            for (int i = 0; i < colliders.Length; i++)
            {
                colliderWasEnabled[i] = colliders[i].enabled;
                colliders[i].enabled = false;
            }
            body = target.Source.GetComponent<Rigidbody>();
            if (body != null)
            {
                wasKinematic = body.isKinematic;
                wasSleeping = body.IsSleeping();
                velocity = body.velocity;
                spin = body.angularVelocity;
                detectionMode = body.collisionDetectionMode;
                if (!wasKinematic)
                {
                    body.collisionDetectionMode = CollisionDetectionMode.Discrete;
                    body.isKinematic = true;
                }
            }
        }

        internal void Draw(VRPickupCarryPose pose, Transform wrist, float deltaTime)
        {
            float blend = posed ? 1f - Mathf.Exp(-deltaTime / FollowResponse) : 1f;
            displayed = posed ? VRPickupCarryPose.Blend(displayed, pose, blend) : pose;
            Pose model = displayed.Model;
            if (wrist != null && displayed.Attached)
                model = new Pose(wrist.position + wrist.rotation * displayed.InWrist.position, wrist.rotation * displayed.InWrist.rotation);
            visual.transform.SetPositionAndRotation(model.position, model.rotation);
            visual.transform.localScale = displayed.Scale;
            posed = true;
        }

        public void Dispose()
        {
            if (visual != null)
            {
                visual.SetActive(false);
                Object.Destroy(visual);
            }
            if (Target.Renderer != null)
                Target.Renderer.forceRenderingOff = rendererWasHidden;
            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null)
                    colliders[i].enabled = colliderWasEnabled[i];
            if (body != null && !wasKinematic)
            {
                body.isKinematic = false;
                body.collisionDetectionMode = detectionMode;
                body.velocity = velocity;
                body.angularVelocity = spin;
                if (wasSleeping)
                    body.Sleep();
            }
        }
    }
}
