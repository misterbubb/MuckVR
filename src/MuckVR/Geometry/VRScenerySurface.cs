using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRScenerySurface
    {
        internal static readonly int ObjectLayer = LayerMask.NameToLayer("Object");
        internal readonly Mesh Mesh;
        internal readonly Transform Transform;
        internal readonly Bounds Bounds;

        private VRScenerySurface(Mesh mesh, Transform transform, Bounds bounds)
        {
            Mesh = mesh;
            Transform = transform;
            Bounds = bounds;
        }

        internal static bool TryGet(Collider collider, out VRScenerySurface surface) => TryGet(collider, null, out surface);

        internal static bool TryGet(Collider collider, Bounds? interest, out VRScenerySurface surface)
        {
            surface = default;
            // Keep the existing solid collider as the object's identity, layer
            // and hit target. Its co-located visible mesh supplies the surface.
            if (collider.gameObject.layer == ObjectLayer &&
                collider.TryGetComponent(out MeshFilter filter) &&
                collider.TryGetComponent(out MeshRenderer renderer) && renderer.enabled && filter.sharedMesh != null)
            {
                Bounds bounds = renderer.bounds;
                if (!interest.HasValue || bounds.Intersects(interest.Value))
                {
                    Mesh mesh = filter.sharedMesh;
                    Mesh readable = mesh.isReadable ? mesh : VRHeldMeshShape.For(mesh, Application.dataPath)?.Surface;
                    if (readable != null)
                    {
                        surface = new VRScenerySurface(readable, filter.transform, bounds);
                        return true;
                    }
                }
            }
            if (collider is MeshCollider meshCollider && meshCollider.sharedMesh != null && meshCollider.sharedMesh.isReadable)
            {
                Bounds bounds = meshCollider.bounds;
                if (interest.HasValue && !bounds.Intersects(interest.Value))
                    return false;
                surface = new VRScenerySurface(meshCollider.sharedMesh, meshCollider.transform, bounds);
                return true;
            }
            return false;
        }

    }
}
