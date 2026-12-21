using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRBackpackView
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        private readonly Mesh mesh;
        private readonly Material[] materials;
        private readonly Preview[] slots;
        private readonly Vector3[] clips;
        private readonly float[] returnRadii;
        private readonly (int start, int count)[] clipTriangles;
        private readonly int[] ironTriangles;
        private readonly List<int> unlitIron, litClip = new List<int>();
        private readonly int returnMaterial;
        private readonly Color ironColor;
        private static readonly Color ReturnGold = new Color(1f, .85f, .48f);
        private static readonly Color ReadyEmission = new Color(.38f, .22f, .07f);
        private readonly MaterialPropertyBlock highlight = new MaterialPropertyBlock();
        private int highlighted = -1;
        private int returnClip = -1;
        private bool returnLit = true;
        internal Transform Root { get; }
        internal bool HasItems { get; private set; }
        internal int SlotCount => slots.Length;
        internal float HalfWidth { get; }

        internal VRBackpackView(Material flax, Material rope, Material iron, int count)
        {
            var pack = new GameObject("MuckVR Rolltop Backpack");
            Root = pack.transform;
            slots = new Preview[count];
            mesh = VRBackpackModel.Build(count, out clips, out clipTriangles);
            ironTriangles = mesh.GetTriangles(VRBackpackModel.Iron);
            unlitIron = new List<int>(ironTriangles.Length);
            returnRadii = new float[count];
            HalfWidth = mesh.bounds.extents.x;
            pack.AddComponent<MeshFilter>().sharedMesh = mesh;
            Material[] stock = MakeMaterials(flax, rope, iron);
            ironColor = iron.color;
            returnMaterial = stock.Length;
            materials = new Material[stock.Length + 1];
            Array.Copy(stock, materials, stock.Length);
            var clip = Dye(iron, "Backpack return clip", ReturnGold);
            if (clip.HasProperty(EmissionId))
            {
                clip.EnableKeyword("_EMISSION");
                clip.SetColor(EmissionId, ReadyEmission);
            }
            materials[returnMaterial] = clip;
            mesh.subMeshCount = materials.Length;
            MeshRenderer renderer = pack.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new Preview(Root, i);
                float nearest = float.PositiveInfinity;
                for (int j = 0; j < clips.Length; j++)
                    if (j != i)
                        nearest = Mathf.Min(nearest, Vector2.Distance(clips[i], clips[j]));
                returnRadii[i] = nearest * .5f;
            }
            pack.SetActive(false);
        }

        internal static Material[] MakeMaterials(Material flax, Material rope, Material iron) => new[]
        {
            Dye(flax, "Flax canvas", new Color(.85f, .79f, .58f)),
            Dye(flax, "Reinforced canvas", new Color(.60f, .56f, .37f)),
            Dye(flax, "Brown cloth webbing", new Color(.4433962f, .2487104f, .1777768f)),
            Dye(rope, "Rope carry loop", rope.color),
            Dye(iron, "Forged hardware", iron.color),
            Dye(flax, "Sewn flax thread", new Color(.98f, .91f, .73f))
        };

        private static Material Dye(Material stock, string name, Color color) => new Material(stock) { name = name, color = color };

        internal static Pose FitPreview(Bounds bounds, Vector3 clip, out float fit)
        {
            Vector3 source = bounds.size;
            int tall = source.y >= source.x && source.y >= source.z ? 1 : source.z >= source.x ? 2 : 0;
            int thin = source.x <= source.y && source.x <= source.z ? 0 : source.y <= source.z ? 1 : 2;
            Quaternion orientation = Quaternion.identity;
            if (source[thin] < .4f * source[tall])
            {
                // A flat tool must show its broad silhouette. Place the
                // thinnest mesh axis along depth and the longest upright.
                Vector3 normal = Vector3.zero, up = Vector3.zero;
                normal[thin] = 1f;
                up[tall] = 1f;
                orientation = Quaternion.Inverse(Quaternion.LookRotation(normal, up));
            }
            else if (tall == 2 && source.z > 1.35f * Mathf.Max(source.x, source.y))
                orientation = Quaternion.AngleAxis(-90f, Vector3.right);

            Bounds rotated = VRMeshSurfaceContact.TransformBounds(bounds, Matrix4x4.Rotate(orientation));
            Vector3 size = rotated.size;
            fit = Mathf.Min(.084f / size.x, Mathf.Min(.087f / size.y, .084f / size.z));
            return new Pose(clip + Vector3.forward * rotated.extents.z * fit - rotated.center * fit, orientation);
        }

        internal void SetPose(Vector3 center, Quaternion yaw, float scale)
        {
            Root.localScale = Vector3.one * scale;
            Root.SetPositionAndRotation(center, yaw);
            if (!Root.gameObject.activeSelf)
                Root.gameObject.SetActive(true);
        }

        internal void Refresh(Hotbar hotbar, int takenSlot)
        {
            HasItems = false;
            for (int i = 0; i < slots.Length; i++)
            {
                InventoryItem item = i == takenSlot ? null : VRHotbarSlots.Cell(hotbar, i)?.currentItem;
                slots[i].Display(item != null && item.amount > 0 && item.mesh != null ? item : null, clips[i]);
                HasItems |= slots[i].Item != null;
            }
        }

        internal int Touch(VRPickupPalm hand)
        {
            int chosen = -1;
            float reach = hand.Reach * .55f;
            float nearest = reach * reach;
            for (int i = 0; i < slots.Length; i++)
            {
                float distance = slots[i].Distance(hand.Surface, hand.Fingertips, reach);
                if (distance < nearest)
                {
                    chosen = i;
                    nearest = distance;
                }
            }
            return chosen;
        }

        internal InventoryItem ItemAt(int slot) => slot >= 0 && slot < slots.Length ? slots[slot].Item : null;
        internal MeshFilter MeshAt(int slot) => slots[slot].Filter;

        internal bool CanReachReturnClip(int index, VRPickupPalm hand, bool retained)
        {
            if (index < 0 || index >= clips.Length || !Root.gameObject.activeInHierarchy)
                return false;
            float scale = Root.lossyScale.x;
            if (scale <= 0f)
                return false;

            float reach = hand.Reach / scale;
            float wire = VRBackpackModel.BuckleRadius;
            float radius = Mathf.Max(VRBackpackModel.ItemClipWidth, VRBackpackModel.ItemClipHeight) * .5f +
                wire + reach * .55f;
            if (retained)
                radius += wire;
            radius = Mathf.Min(radius, returnRadii[index]);
            return IsNear(hand.Surface) || IsNear(hand.Fingertips);

            bool IsNear(Vector3 point)
            {
                Vector3 relative = Root.InverseTransformPoint(point) - clips[index];
                float depth = reach + (retained ? 2f : 1f) * wire;
                return relative.z >= -wire && relative.z <= depth &&
                    relative.x * relative.x + relative.y * relative.y <= radius * radius;
            }
        }

        internal Pose GetReturnPose(int index, Bounds bounds, out float fit) => FitPreview(bounds, clips[index], out fit);

        internal bool HighlightReturn(int index) => ShowReturnClip(index, ready: true);

        internal bool ShowReturnClip(int index, bool ready)
        {
            if (index >= 0 && ready != returnLit)
            {
                returnLit = ready;
                Material clip = materials[returnMaterial];
                clip.color = ready ? ReturnGold : Color.Lerp(ironColor, ReturnGold, .55f);
                if (clip.HasProperty(EmissionId))
                    clip.SetColor(EmissionId, ready ? ReadyEmission : ReadyEmission * .35f);
            }
            if (index == returnClip)
                return false;
            returnClip = index;
            litClip.Clear();
            unlitIron.Clear();
            var range = index >= 0 ? clipTriangles[index] : (start: 0, count: 0);
            int end = range.start + range.count;
            for (int i = 0; i < ironTriangles.Length; i++)
            {
                if (i >= range.start && i < end)
                    litClip.Add(ironTriangles[i]);
                else
                    unlitIron.Add(ironTriangles[i]);
            }
            // Recolor the original buckle triangles. Geometry, UVs and the
            // attachment point are identical in the resting and lit states.
            mesh.SetTriangles(unlitIron, VRBackpackModel.Iron, false);
            mesh.SetTriangles(litClip, returnMaterial, false);
            return true;
        }

        internal bool Highlight(int index)
        {
            if (index == highlighted)
                return false;
            if (highlighted >= 0)
                slots[highlighted].Renderer.SetPropertyBlock(null);
            highlighted = index;
            Material material = index >= 0 ? slots[index].Renderer.sharedMaterial : null;
            if (material != null && material.HasProperty(ColorId))
            {
                highlight.SetColor(ColorId, Color.Lerp(material.color, new Color(1f, .89f, .60f), .52f));
                slots[index].Renderer.SetPropertyBlock(highlight);
            }
            return true;
        }

        internal void Hide()
        {
            if (Root == null)
                return;
            Highlight(-1);
            HighlightReturn(-1);
            Root.gameObject.SetActive(false);
        }

        internal void Dispose()
        {
            if (Root != null)
                Object.Destroy(Root.gameObject);
            Object.Destroy(mesh);
            foreach (Material material in materials)
                Object.Destroy(material);
        }

        private sealed class Preview
        {
            internal MeshFilter Filter { get; }
            internal MeshRenderer Renderer { get; }
            internal InventoryItem Item { get; private set; }

            internal Preview(Transform parent, int slot)
            {
                var preview = new GameObject($"Quick item {slot + 1}");
                preview.transform.SetParent(parent, false);
                Filter = preview.AddComponent<MeshFilter>();
                Renderer = preview.AddComponent<MeshRenderer>();
                Renderer.shadowCastingMode = ShadowCastingMode.Off;
                Renderer.enabled = false;
            }

            internal void Display(InventoryItem item, Vector3 clip)
            {
                if (Item == item)
                    return;
                Item = item;
                Renderer.enabled = item != null;
                Filter.sharedMesh = item?.mesh;
                Renderer.sharedMaterial = item?.material;
                if (item == null)
                    return;

                Pose pose = FitPreview(item.mesh.bounds, clip, out float fit);
                Transform prop = Filter.transform;
                prop.localRotation = pose.rotation;
                prop.localScale = Vector3.one * fit;
                prop.localPosition = pose.position;
            }

            internal float Distance(Vector3 palm, Vector3 fingertips, float allowed)
            {
                if (Item == null || Filter.sharedMesh == null)
                    return float.PositiveInfinity;
                Transform prop = Filter.transform;
                float scale = prop.lossyScale.x;
                if (scale <= 0f)
                    return float.PositiveInfinity;
                float local = allowed / scale;
                float maximum = local * local;
                Vector3 a = prop.InverseTransformPoint(palm), b = prop.InverseTransformPoint(fingertips);
                Bounds bounds = Filter.sharedMesh.bounds;
                if (bounds.SqrDistance(a) > maximum && bounds.SqrDistance(b) > maximum)
                    return float.PositiveInfinity;
                VRHeldMeshShape shape = VRHeldMeshShape.For(Filter.sharedMesh, Application.dataPath);
                float palmDistance = shape != null ? shape.DistanceToSurfaceSquared(a, maximum) : bounds.SqrDistance(a);
                float fingertipDistance = shape != null ? shape.DistanceToSurfaceSquared(b, maximum) : bounds.SqrDistance(b);
                // The fingers can reach a preview first, but a prop at the
                // palm wins when the fingers also cross a neighboring slot.
                return Mathf.Min(palmDistance, fingertipDistance + maximum * .09f) * scale * scale;
            }
        }
    }
}
