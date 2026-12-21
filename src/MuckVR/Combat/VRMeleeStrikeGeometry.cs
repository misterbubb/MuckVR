using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    internal static class VRMeleeStrikeGeometry
    {
        // Bounds measured from the installed item meshes. The index count identifies
        // the mesh revision for items whose assets share generic names like "Cube".
        private static readonly Bounds AxeHead = FromMinMax(
            new Vector3(-0.1771f, -0.0755f, 0.5374f), new Vector3(0.4434f, 0.0755f, 0.9456f));
        private static readonly Bounds PickHead = FromMinMax(
            new Vector3(-0.7276f, -0.0710f, 0.6967f), new Vector3(0.7276f, 0.0710f, 0.9228f));
        private static readonly Bounds ShovelBlade = FromMinMax(
            new Vector3(-0.2706f, -0.0412f, 0.5404f), new Vector3(0.2706f, 0.0412f, 1.3110f));
        private static readonly Bounds SwordBlade = FromMinMax(
            new Vector3(-0.0408f, -0.1068f, 0.180f), new Vector3(0.0408f, 0.1068f, 1.7032f));

        internal static bool TryGetStrikeBounds(InventoryItem item, Mesh mesh, out Bounds bounds)
        {
            bounds = default;
            if (mesh == null || mesh.subMeshCount != 1)
                return false;

            uint indices = mesh.GetIndexCount(0);
            if (item.type == InventoryItem.ItemType.Axe && VRStockMesh.IsRock(mesh))
                bounds = mesh.bounds;
            else if (item.type == InventoryItem.ItemType.Axe && indices == 1404)
                bounds = AxeHead;
            else if (item.type == InventoryItem.ItemType.Pickaxe && indices == 438)
                bounds = PickHead;
            else if (item.type == InventoryItem.ItemType.Shovel && indices == 828)
                bounds = ShovelBlade;
            else if (item.type == InventoryItem.ItemType.Sword)
            {
                switch (item.name)
                {
                    case "Chiefs Spear" when indices == 2532:
                        bounds = FromMinMax(new Vector3(-0.6444f, -0.1467f, 3.7374f), new Vector3(0.6444f, 0.1467f, 6.9790f));
                        break;
                    case "Chunky Hammer" when indices == 720:
                        bounds = FromMinMax(new Vector3(-0.5710f, 0.2094f, -0.2827f), new Vector3(0.5710f, 0.9220f, 0.2827f));
                        break;
                    case "Gronks Sword" when indices == 1083:
                    case "Gronks Sword Projectile" when indices == 1083:
                        bounds = FromMinMax(new Vector3(-0.5351f, -0.0418f, 1.0739f), new Vector3(0.5268f, 0.0418f, 6.8157f));
                        break;
                    case "Night Blade" when indices == 3252:
                        bounds = FromMinMax(new Vector3(-0.1581f, -0.0250f, 0.4023f), new Vector3(0.1581f, 0.0250f, 3.5670f));
                        break;
                    case "Wyvern Dagger" when indices == 990:
                        bounds = FromMinMax(new Vector3(-0.0650f, 0.2029f, -0.1644f), new Vector3(0.0552f, 1.5250f, 0.2309f));
                        break;
                    default:
                        if (indices == 648)
                            bounds = SwordBlade;
                        break;
                }
            }
            return bounds.size.sqrMagnitude > 0f;
        }

        internal static Mesh CreateStrikeMesh(Mesh source, Bounds strikeBounds, string dataPath)
        {
            Vector3[] vertices;
            int[] sourceTriangles;
            if (source.isReadable)
            {
                vertices = source.vertices;
                sourceTriangles = source.GetTriangles(0);
            }
            else if (!VRStockMesh.TryRead(source, dataPath, out vertices, out sourceTriangles))
                return null;

            // Account for the precision of the recorded mesh bounds.
            strikeBounds.Expand(0.001f);
            var strikeVertices = new List<Vector3>();
            var strikeTriangles = new List<int>();
            var remap = new Dictionary<int, int>();
            for (int i = 0; i < sourceTriangles.Length; i += 3)
            {
                if (!strikeBounds.Contains(vertices[sourceTriangles[i]]) ||
                    !strikeBounds.Contains(vertices[sourceTriangles[i + 1]]) ||
                    !strikeBounds.Contains(vertices[sourceTriangles[i + 2]]))
                    continue;
                for (int corner = 0; corner < 3; corner++)
                {
                    int sourceIndex = sourceTriangles[i + corner];
                    if (!remap.TryGetValue(sourceIndex, out int strikeIndex))
                    {
                        strikeIndex = strikeVertices.Count;
                        remap.Add(sourceIndex, strikeIndex);
                        strikeVertices.Add(vertices[sourceIndex]);
                    }
                    strikeTriangles.Add(strikeIndex);
                }
            }
            if (strikeTriangles.Count == 0)
                return null;
            var mesh = new Mesh { name = "MuckVR Strike Surface" };
            mesh.SetVertices(strikeVertices);
            mesh.SetTriangles(strikeTriangles, 0);
            return mesh;
        }

        private static Bounds FromMinMax(Vector3 min, Vector3 max)
        {
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            return bounds;
        }
    }
}
