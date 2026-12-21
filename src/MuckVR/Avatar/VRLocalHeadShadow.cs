using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRLocalHeadShadow : IDisposable
    {
        private readonly List<Skin> skins = new List<Skin>();
        private readonly List<HeadPart> parts = new List<HeadPart>();
        private Transform firstPersonHead;

        internal static VRLocalHeadShadow Attach(Transform avatar, Transform head, SkinnedMeshRenderer[] armor = null)
        {
            if (head == null)
                return null;

            var view = new VRLocalHeadShadow();
            try
            {
                foreach (Renderer renderer in avatar.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                        continue;
                    // Stock armor slot zero is the helmet. Some of its vertices are
                    // weighted to the neck and shoulders, so hiding just the head
                    // bone can leave part of the helmet in front of the eyes.
                    if ((armor?.Length > 0 && renderer == armor[0]) ||
                        renderer.transform == head || renderer.transform.IsChildOf(head))
                        view.parts.Add(new HeadPart(renderer));
                    else if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh != null)
                    {
                        // The stock pants and boots have no head weights. Keep their
                        // normal renderer and shadow instead of duplicating the skin.
                        if (armor?.Length == 4 && (skin == armor[2] || skin == armor[3]))
                            continue;
                        view.AddSkin(skin, head);
                    }
                }
                return view.skins.Count != 0 || view.parts.Count != 0 ? view : null;
            }
            catch
            {
                view.Dispose();
                throw;
            }
        }

        internal void SyncArmorMaterial(SkinnedMeshRenderer renderer)
        {
            foreach (Skin skin in skins)
                skin.SyncMaterial(renderer);
        }

        private void AddSkin(SkinnedMeshRenderer renderer, Transform head)
        {
            Transform[] bones = renderer.bones;
            Transform[] viewBones = null;
            for (int i = 0; i < bones.Length; i++)
            {
                Transform bone = bones[i];
                if (bone == null || (bone != head && !bone.IsChildOf(head)))
                    continue;
                if (firstPersonHead == null)
                {
                    firstPersonHead = new GameObject("MuckVR First-Person Head").transform;
                    firstPersonHead.SetParent(head, false);
                    firstPersonHead.localScale = Vector3.one * .0001f;
                }
                if (viewBones == null)
                    viewBones = (Transform[])bones.Clone();
                viewBones[i] = firstPersonHead;
            }
            if (viewBones != null)
                skins.Add(new Skin(renderer, bones, viewBones));
        }

        public void Dispose()
        {
            foreach (Skin skin in skins)
                skin.Restore();
            foreach (HeadPart part in parts)
                part.Restore();
            skins.Clear();
            parts.Clear();
            if (firstPersonHead != null)
                Object.Destroy(firstPersonHead.gameObject);
            firstPersonHead = null;
        }

        private readonly struct Skin
        {
            private readonly SkinnedMeshRenderer renderer, shadow;
            private readonly Transform[] bones;
            private readonly ShadowCastingMode casting;

            internal Skin(SkinnedMeshRenderer renderer, Transform[] bones, Transform[] viewBones)
            {
                this.renderer = renderer;
                this.bones = bones;
                casting = renderer.shadowCastingMode;
                shadow = null;
                if (casting != ShadowCastingMode.Off)
                {
                    // The original skin uses blended head and neck weights. The full mesh
                    // and live bones preserve its silhouette after animation and VR IK.
                    var caster = new GameObject("MuckVR Body Shadow") { layer = renderer.gameObject.layer };
                    caster.transform.SetParent(renderer.transform, false);
                    shadow = caster.AddComponent<SkinnedMeshRenderer>();
                    shadow.sharedMesh = renderer.sharedMesh;
                    shadow.bones = bones;
                    shadow.rootBone = renderer.rootBone;
                    shadow.localBounds = renderer.localBounds;
                    shadow.sharedMaterials = renderer.sharedMaterials;
                    shadow.quality = renderer.quality;
                    shadow.updateWhenOffscreen = renderer.updateWhenOffscreen;
                    shadow.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                    shadow.receiveShadows = false;
                    shadow.enabled = renderer.enabled;
                    shadow.forceRenderingOff = renderer.forceRenderingOff;
                }

                renderer.bones = viewBones;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
            }

            internal void Restore()
            {
                if (renderer != null)
                {
                    renderer.bones = bones;
                    renderer.shadowCastingMode = casting;
                }
                if (shadow != null)
                {
                    shadow.enabled = false;
                    Object.Destroy(shadow.gameObject);
                }
            }

            internal void SyncMaterial(SkinnedMeshRenderer changed)
            {
                if (renderer == changed && shadow != null)
                    shadow.sharedMaterials = renderer.sharedMaterials;
            }
        }

        private readonly struct HeadPart
        {
            private readonly Renderer renderer;
            private readonly ShadowCastingMode casting;
            private readonly bool hidden;

            internal HeadPart(Renderer renderer)
            {
                this.renderer = renderer;
                casting = renderer.shadowCastingMode;
                hidden = renderer.forceRenderingOff;
                if (casting == ShadowCastingMode.Off)
                    renderer.forceRenderingOff = true;
                else
                    renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }

            internal void Restore()
            {
                if (renderer == null)
                    return;
                renderer.shadowCastingMode = casting;
                renderer.forceRenderingOff = hidden;
            }
        }
    }
}
