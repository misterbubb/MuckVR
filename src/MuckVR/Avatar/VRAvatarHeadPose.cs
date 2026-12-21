using UnityEngine;

namespace MuckVR
{
    internal sealed class VRAvatarHeadPose
    {
        private readonly Transform head;
        private readonly Quaternion boneInView;
        private Quaternion animated;
        private bool posed;

        internal VRAvatarHeadPose(Transform head, Transform facing, Quaternion neutralHead)
        {
            this.head = head;
            boneInView = Quaternion.Inverse(facing.rotation) * neutralHead;
        }

        internal void Apply(Quaternion view)
        {
            if (head == null)
                return;
            if (!posed)
                animated = head.localRotation;
            head.rotation = view * boneInView;
            posed = true;
        }

        internal void Restore()
        {
            if (posed && head != null)
                head.localRotation = animated;
            posed = false;
        }
    }
}
