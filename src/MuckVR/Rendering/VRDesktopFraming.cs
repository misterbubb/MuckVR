using UnityEngine;

namespace MuckVR
{
    internal sealed class VRDesktopFraming
    {
        internal const int MinFov = 35, MaxFov = 110, MaxSmoothingMs = 500;

        private Matrix4x4 eyeProjection;
        private Quaternion eyeRotation, stabilizedRotation;
        private bool hasFrame;

        internal void Present(Matrix4x4 projection, Quaternion rotation, float elapsed, int smoothingMs)
        {
            eyeProjection = projection;
            eyeRotation = rotation;
            stabilizedRotation = hasFrame
                ? Quaternion.Slerp(stabilizedRotation, eyeRotation, Blend(elapsed, smoothingMs)) : rotation;
            hasFrame = true;
        }

        internal static float Blend(float elapsed, int smoothingMs) =>
            smoothingMs > 0 ? 1f - Mathf.Pow(.5f, elapsed * 1000f / smoothingMs) : 1f;

        internal bool TryGetCrop(float windowAspect, int verticalFov, out Rect uv)
        {
            uv = default;
            if (!hasFrame || windowAspect <= 0f)
                return false;

            float tangent = Mathf.Tan(0.5f * verticalFov * Mathf.Deg2Rad);
            float width = eyeProjection.m00 * tangent * windowAspect;
            float height = eyeProjection.m11 * tangent;
            if (!(width > 0f && height > 0f) || float.IsInfinity(width) || float.IsInfinity(height))
                return false;

            // A wider requested lens can only use as much of the recorded eye as fits the window.
            float fit = Mathf.Max(1f, Mathf.Max(width, height));
            width /= fit;
            height /= fit;

            Vector3 forward = Quaternion.Inverse(eyeRotation) * (stabilizedRotation * Vector3.forward);
            Vector4 clip = eyeProjection * new Vector4(forward.x, forward.y, -forward.z, 0f);
            if (clip.w <= 0f)
            {
                // During a large turn the previous aim may leave the source image entirely.
                stabilizedRotation = eyeRotation;
                clip = eyeProjection * new Vector4(0f, 0f, -1f, 0f);
            }
            if (!(clip.w > 0f) || float.IsNaN(clip.x) || float.IsNaN(clip.y))
                return false;

            // Pan within the rendered pixels, with the forward direction of the off-axis eye as the center.
            float centerX = 0.5f * (1f + clip.x / clip.w);
            float centerY = 0.5f * (1f + clip.y / clip.w);
            uv = new Rect(Mathf.Clamp(centerX - width * 0.5f, 0f, 1f - width),
                Mathf.Clamp(centerY - height * 0.5f, 0f, 1f - height), width, height);
            return true;
        }

        internal void Reset() => hasFrame = false;
    }
}
