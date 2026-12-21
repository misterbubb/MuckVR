using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRHeldMass
    {
        internal readonly Vector3 Center, Variance;
        internal readonly float Volume;

        private VRHeldMass(Vector3 center, Vector3 variance, float volume)
        {
            Center = center;
            Variance = variance;
            Volume = volume;
        }

        internal static VRHeldMass FromBounds(Bounds bounds)
        {
            Vector3 size = bounds.size;
            return new VRHeldMass(bounds.center, Vector3.Scale(size, size) / 12f, size.x * size.y * size.z);
        }

        internal static VRHeldMass Measure(Bounds bounds, Vector3[] vertices, int[] triangles)
        {
            // Integrate signed tetrahedra about the centre of the source
            // bounds. This captures a tool head's mass away from the grip.
            Vector3 origin = bounds.center, first = Vector3.zero, second = Vector3.zero;
            float signedVolume = 0f;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 a = vertices[triangles[i]] - origin, b = vertices[triangles[i + 1]] - origin, c = vertices[triangles[i + 2]] - origin;
                float volume = Vector3.Dot(a, Vector3.Cross(b, c)) / 6f;
                Vector3 sum = a + b + c;
                signedVolume += volume;
                first += sum * (volume / 4f);
                second += (Square(sum) + Square(a) + Square(b) + Square(c)) * (volume / 20f);
            }

            VRHeldMass envelope = FromBounds(bounds);
            float absoluteVolume = Mathf.Abs(signedVolume);
            if (absoluteVolume <= 1e-8f || absoluteVolume > envelope.Volume)
                return envelope;
            Vector3 mean = first / signedVolume;
            Vector3 variance = second / signedVolume - Square(mean);
            if (!bounds.Contains(origin + mean) || variance.x < 0f || variance.y < 0f || variance.z < 0f)
                return envelope;
            return new VRHeldMass(origin + mean, variance, absoluteVolume);
        }

        internal static Vector3 Square(Vector3 value) => Vector3.Scale(value, value);
    }

    // The controller is the grip target. The weapon and its holding wrist
    // move together under a damped spring in tracking space.
    internal sealed class VRHeldItemResponse
    {
        private MeshFilter item;
        private Mesh mesh;
        private InventoryItem stack;
        private Transform tracking;
        private float scale;
        private int frame = -1;
        private VRHeldMass geometry;
        private Pose gripTarget, driven;
        private Vector3 gripVelocity, gripAngularVelocity;

        internal void Reset()
        {
            item = null;
            mesh = null;
            stack = null;
            tracking = null;
            frame = -1;
            gripVelocity = gripAngularVelocity = Vector3.zero;
        }

        internal Pose Drive(MeshFilter tool, InventoryItem selected, Pose target, Vector3 grip, float palmReach,
            Transform trackingSpace, float worldScale, float supportSpacing, float seconds)
        {
            Quaternion inverseTracking = Quaternion.Inverse(trackingSpace.rotation);
            Pose local = new Pose(trackingSpace.InverseTransformPoint(grip), inverseTracking * target.rotation);
            bool continuous = item == tool && mesh == tool.sharedMesh && stack == selected && tracking == trackingSpace &&
                Mathf.Approximately(scale, worldScale) && frame >= Time.frameCount - 1 && seconds <= .09f;
            frame = Time.frameCount;
            if (!continuous)
            {
                Reset();
                item = tool;
                mesh = tool.sharedMesh;
                stack = selected;
                tracking = trackingSpace;
                scale = worldScale;
                frame = Time.frameCount;
                geometry = VRHeldMeshShape.For(mesh, Application.dataPath)?.Mass ?? VRHeldMass.FromBounds(mesh.bounds);
                gripTarget = driven = local;
            }

            Vector3 size = tool.transform.lossyScale / worldScale;
            float litres = 1000f * geometry.Volume * Mathf.Abs(size.x * size.y * size.z);
            // The stock drop object has a shared mass. Use the real fitted
            // mesh volume as relative weight, with limits for tiny or very
            // large carried objects.
            float simulatedMass = Mathf.Clamp(litres, .12f, 6f);
            Vector3 fromGrip = Vector3.Scale(geometry.Center, tool.transform.lossyScale) +
                Quaternion.Inverse(target.rotation) * (target.position - grip);
            Vector3 spread = VRHeldMass.Square(fromGrip / worldScale) + Vector3.Scale(geometry.Variance, VRHeldMass.Square(size));
            float inertia = simulatedMass * spread.magnitude;
            float angularResistance = inertia / (inertia + .06f);

            if (!continuous || seconds <= 0f)
            {
                gripTarget = driven = local;
                return target;
            }

            float reach = palmReach / worldScale;
            float support = supportSpacing > 0f ? 1f + Mathf.Clamp01(supportSpacing / (4f * palmReach)) : 1f;
            float load = Mathf.Sqrt(simulatedMass) / (Mathf.Sqrt(simulatedMass) + .65f);
            float linearTime = Mathf.Lerp(.022f, .089f, load) / Mathf.Sqrt(support);
            float turnLoad = Mathf.Max(load * .55f, Mathf.Sqrt(angularResistance));
            float turnTime = Mathf.Lerp(.026f, .145f, turnLoad) / support;
            float maxTurn = Mathf.Lerp(14f, 36f, turnLoad) / Mathf.Sqrt(support);

            Vector3 gravity = inverseTracking * Physics.gravity / worldScale;
            Vector3 recentMotion = local.position - gripTarget.position;
            Vector3 predicted = Vector3.ClampMagnitude(recentMotion * (.18f * linearTime / seconds), reach * .24f);
            Vector3 goal = local.position + predicted + gravity * (linearTime * linearTime * .25f);
            Vector3 next = Vector3.SmoothDamp(driven.position, goal, ref gripVelocity, linearTime, Mathf.Infinity, seconds);
            driven.position = local.position + Vector3.ClampMagnitude(next - local.position, reach * .8f);

            Vector3 recentTurn = RotationVector(local.rotation * Quaternion.Inverse(gripTarget.rotation));
            Vector3 centre = local.rotation * (fromGrip / worldScale);
            Vector3 sag = Vector3.Cross(centre, gravity) * (Mathf.Rad2Deg * turnTime * turnTime * .25f /
                Mathf.Max(spread.magnitude, reach * reach));
            Vector3 anticipation = Vector3.ClampMagnitude(recentTurn * (.18f * turnTime / seconds), maxTurn * .3f);
            Quaternion aim = MakeRotation(anticipation + Vector3.ClampMagnitude(sag, maxTurn * .4f)) * local.rotation;
            Vector3 error = RotationVector(driven.rotation * Quaternion.Inverse(aim));
            Vector3 residual = Vector3.SmoothDamp(error, Vector3.zero, ref gripAngularVelocity, turnTime, Mathf.Infinity, seconds);
            Quaternion nextRotation = MakeRotation(residual) * aim;
            driven.rotation = Quaternion.RotateTowards(local.rotation, nextRotation, maxTurn);
            gripTarget = local;

            Quaternion worldRotation = trackingSpace.rotation * driven.rotation;
            Quaternion turn = worldRotation * Quaternion.Inverse(target.rotation);
            return new Pose(trackingSpace.TransformPoint(driven.position) + turn * (target.position - grip), worldRotation);
        }

        private static Quaternion MakeRotation(Vector3 vector)
        {
            float angle = vector.magnitude;
            return angle > .0001f ? Quaternion.AngleAxis(angle, vector / angle) : Quaternion.identity;
        }

        private static Vector3 RotationVector(Quaternion rotation)
        {
            rotation.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f)
                angle -= 360f;
            return float.IsNaN(axis.x) ? Vector3.zero : axis * angle;
        }
    }
}
