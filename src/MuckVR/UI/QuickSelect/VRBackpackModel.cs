using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    // Unity Y-up in metres, with the carry loop centred at the origin
    // and the item mounts facing +Z.
    internal static class VRBackpackModel
    {
        internal const float HandleRadius = .011f;
        internal const float BuckleRadius = .0038f;
        internal const float ItemClipWidth = .036f, ItemClipHeight = .027f;
        internal const int Iron = 4;
        private const int Canvas = 0, Gusset = 1, Leather = 2, Rope = 3, Thread = 5;

        internal static Mesh Build(int count, out Vector3[] mounts, out (int start, int count)[] clipTriangles)
        {
            int columns = Mathf.Max(3, Mathf.CeilToInt(count / 3f));
            int middle = Mathf.Min(count, columns);
            int top = (count - middle + 1) / 2;
            var mesh = new Geometry();
            mesh.Shell(Canvas, new[]
            {
                Ring(-.468f, .116f, -.071f, .082f, .032f), Ring(-.446f, .143f, -.087f, .102f, .036f),
                Ring(-.416f, .150f, -.089f, .108f, .034f),
                Ring(-.354f, .158f, -.091f, .108f, .034f), Ring(-.257f, .154f, -.087f, .105f, .033f),
                Ring(-.162f, .143f, -.077f, .080f, .031f), Ring(-.113f, .120f, -.065f, .060f, .028f),
                Ring(-.094f, .105f, -.054f, .041f, .025f)
            }, Gusset, firstBand: 1, lastBand: 2);
            mesh.Shell(Gusset, new[]
            {
                Ring(-.084f, .118f, -.073f, .052f, .025f), Ring(-.107f, .137f, -.080f, .065f, .022f),
                Ring(-.121f, .132f, -.079f, .063f, .018f), Ring(-.139f, .123f, -.070f, .052f, .025f)
            });
            mesh.Tube(Canvas, new[] { P(-.129f, -.089f, -.012f), P(-.104f, -.087f, -.012f),
                P(.101f, -.088f, -.012f), P(.131f, -.093f, -.012f) }, .028f, Vector3.up, 8);

            // The pocket and folded lip share one shell. The dark rim is a
            // material band so the fabric has no open gap behind its edge.
            mesh.Shell(Canvas, new[]
            {
                Ring(-.413f, .093f, .078f, .119f, .014f), Ring(-.393f, .119f, .077f, .148f, .026f),
                Ring(-.298f, .116f, .077f, .151f, .024f), Ring(-.282f, .112f, .077f, .153f, .015f),
                Ring(-.267f, .117f, .081f, .157f, .018f), Ring(-.248f, .102f, .084f, .137f, .016f)
            }, Leather, firstBand: 4, lastBand: 5);
            mesh.Shell(Gusset, new[]
            {
                Ring(-.412f, .067f, -.092f, -.068f, .009f), Ring(-.391f, .082f, -.115f, -.073f, .013f),
                Ring(-.205f, .080f, -.116f, -.073f, .013f), Ring(-.182f, .061f, -.093f, -.069f, .009f)
            });

            // Sample the finished canvas and pocket before adding hardware.
            // Leather and stitches now follow the same triangles that render.
            int skin = mesh.VertexCount;
            Vector3 Front(float x, float y, float offset = 0f) => mesh.Project(P(x, y, 0f), 2, 1, skin, offset);
            Vector3 Back(float x, float y, float offset = 0f) => mesh.Project(P(x, y, 0f), 2, -1, skin, offset);

            // A centre slot needs a shorter keeper to leave its tab clear.
            bool centerMount = top % 2 != 0;
            float keeperY = centerMount ? -.133f : -.153f;
            Vector3 keeper = Front(0f, keeperY, .004f);
            mesh.Ribbon(Leather, new[] { Back(0f, -.111f, -.005f),
                P(0f, -.068f, -.031f), P(0f, -.059f, -.012f), Front(0f, -.069f, .004f),
                Front(0f, -.088f, .005f), Front(0f, -.107f, .005f), Front(0f, -.122f, .005f),
                keeper, Front(0f, keeperY - .017f, .004f), Front(0f, centerMount ? -.153f : -.187f, -.003f) },
                .033f, .007f, Vector3.right);
            mesh.Buckle(keeper + Vector3.forward * .005f, .046f, .036f);
            mesh.Stitches(P(-.092f, -.287f, 0f), P(.092f, -.287f, 0f), 14, 2, 1, skin);
            mesh.Stitches(P(-.089f, -.404f, 0f), P(.089f, -.404f, 0f), 13, 2, 1, skin);

            foreach (int sign in new[] { -1, 1 })
            {
                float x = sign * .088f;
                float footX = sign * .111f;
                Vector3 adjuster = P(sign * .099f, -.322f, -.152f);
                mesh.ShoulderStrap(new[] { Back(x, -.124f, -.009f), P(x, -.145f, -.116f),
                    P(x, -.175f, -.155f), P(x, -.221f, -.173f), P(x, -.278f, -.173f), adjuster,
                    P(sign * .105f, -.365f, -.126f), Back(footX, -.397f, .008f),
                    Back(footX, -.425f, -.007f) });
                mesh.Buckle(adjuster + Vector3.back * .008f, .043f, .030f);

                // The widened lower tab covers the join. The end of the
                // shoulder strap continues into the shell under the tab.
                mesh.Ribbon(Leather, new[] { Back(footX, -.394f, -.003f), Back(footX, -.410f, .003f),
                    Back(footX, -.428f, -.003f) }, .056f, .008f, Vector3.right);
                mesh.Stitches(P(sign * .060f, -.218f, 0f), P(sign * .060f, -.377f, 0f), 11, 2, -1, skin);

                // Wrap the side webbing around the panel instead of placing
                // a flat ribbon and separate hardware out in space.
                mesh.SideWebbing(sign, skin);
                mesh.Stud(mesh.Project(P(0f, -.366f, .078f), 0, sign, skin, .005f), Vector3.right * sign);
                mesh.Stitches(P(sign * .139f, -.292f, 0f), P(sign * .139f, -.344f, 0f), 6, 2, 1, skin);
            }

            mounts = new Vector3[count];
            clipTriangles = new (int, int)[count];
            float spacing = Mathf.Min(.100f, .218f / (columns - 1));
            int index = 0;
            MountRow(mounts, clipTriangles, top, -.190f, spacing, ref index);
            MountRow(mounts, clipTriangles, middle, -.289f, spacing, ref index);
            MountRow(mounts, clipTriangles, count - top - middle, -.380f, spacing, ref index);

            mesh.Tube(Rope, new[] { P(-.092f, -.091f, -.030f), P(-.085f, -.035f, -.012f),
                P(-.063f, 0f, 0f), P(.063f, 0f, 0f), P(.085f, -.034f, -.012f),
                P(.091f, -.091f, -.030f) }, HandleRadius, Vector3.forward, 8);
            return mesh.Finish();

            void MountRow(Vector3[] points, (int start, int count)[] triangles, int size, float y, float step, ref int slot)
            {
                for (int i = 0; i < size; i++)
                {
                    float x = (i - (size - 1) * .5f) * step;
                    float face = Mathf.Max(Front(x, y).z, Mathf.Max(Front(x, y + .017f).z, Front(x, y - .018f).z));
                    Vector3 iron = P(x, y, face + .009f);
                    mesh.Ribbon(Leather, new[] { Front(x, y + .033f, -.003f), Front(x, y + .023f, .002f),
                        P(x, y + .009f, iron.z - .004f), P(x, y - .010f, iron.z - .004f),
                        Front(x, y - .023f, -.003f) }, .038f, .008f, Vector3.right);
                    mesh.Stud(Front(x, y + .023f, .005f), Vector3.forward);
                    int start = mesh.IronIndexCount;
                    mesh.Buckle(iron, ItemClipWidth, ItemClipHeight);
                    triangles[slot] = (start, mesh.IronIndexCount - start);
                    points[slot++] = iron + Vector3.forward * BuckleRadius;
                }
            }
        }

        private static Vector3 P(float x, float y, float z) => new Vector3(x, y, z);

        private static Vector3[] Ring(float y, float x, float back, float front, float cut) => new[]
        {
            P(-x + cut,y,back), P(-x,y,back + cut), P(-x,y,front - cut), P(-x + cut,y,front),
            P(x - cut,y,front), P(x,y,front - cut), P(x,y,back + cut), P(x - cut,y,back)
        };

        private sealed class Geometry
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Vector2> uvs = new List<Vector2>();
            private readonly List<int>[] parts =
                { new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>() };
            internal int VertexCount => vertices.Count;
            internal int IronIndexCount => parts[Iron].Count;

            internal void Shell(int material, Vector3[][] rings, int band = -1, int firstBand = 0, int lastBand = 0)
            {
                for (int i = 1; i < rings.Length; i++)
                {
                    int segmentMaterial = MaterialAt(i);
                    for (int j = 0; j < 8; j++)
                    {
                        int k = (j + 1) % 8;
                        Vector3 a = rings[i - 1][j], b = rings[i - 1][k], c = rings[i][k], d = rings[i][j];
                        Quad(segmentMaterial, a, b, c, d, new Vector2(j * .24f, a.y * 3.1f), new Vector2((j + 1) * .24f, b.y * 3.1f),
                            new Vector2((j + 1) * .24f, c.y * 3.1f), new Vector2(j * .24f, d.y * 3.1f));
                    }
                }
                Cap(MaterialAt(1), rings[0], Vector3.down);
                Cap(MaterialAt(rings.Length - 1), rings[rings.Length - 1], Vector3.up);

                int MaterialAt(int segment) => segment >= firstBand && segment <= lastBand ? band : material;
            }

            internal void Ribbon(int material, Vector3[] path, float width, float depth, Vector3 across)
            {
                Sweep(material, path, across, Rectangle(width, depth), 5f);
            }

            private static Vector2[] Rectangle(float width, float depth)
            {
                float x = width * .5f, y = depth * .5f;
                return new[] { new Vector2(x, y), new Vector2(-x, y), new Vector2(-x, -y), new Vector2(x, -y) };
            }

            internal void ShoulderStrap(Vector3[] path) => Sweep(Leather, path, Vector3.right, Rectangle(.039f, .012f), 5f,
                padding: new[] { 0f, 0f, .65f, 1f, 1f, .45f, 0f, 0f, 0f });

            internal void SideWebbing(int side, int skin)
            {
                const int sections = 32;
                const float bottom = -.377f, top = -.355f;
                var previous = new Vector3[4];
                var current = new Vector3[4];
                for (int i = 0; i <= sections; i++)
                {
                    float t = (float)i / sections;
                    float z = Mathf.Lerp(-.082f, .098f, t);
                    Vector3 lower = Project(P(0f, bottom, z), 0, side, skin, 0f);
                    Vector3 upper = Project(P(0f, top, z), 0, side, skin, 0f);
                    Vector3 outwards = Vector3.right * side;
                    float depth = i == 0 || i == sections ? .001f : .004f;
                    current[0] = lower + outwards * depth;
                    current[1] = upper + outwards * depth;
                    current[2] = upper - outwards * .002f;
                    current[3] = lower - outwards * .002f;
                    if (side < 0)
                        (current[1], current[3]) = (current[3], current[1]);

                    if (i == 0)
                        Cap(Leather, current, Vector3.back);
                    else
                    {
                        float previousT = (float)(i - 1) / sections;
                        for (int j = 0; j < current.Length; j++)
                        {
                            int k = (j + 1) % current.Length;
                            Quad(Leather, previous[j], previous[k], current[k], current[j],
                                new Vector2(j * .25f, previousT), new Vector2((j + 1) * .25f, previousT),
                                new Vector2((j + 1) * .25f, t), new Vector2(j * .25f, t));
                        }
                    }
                    if (i == sections)
                        Cap(Leather, current, Vector3.forward);
                    (previous, current) = (current, previous);
                }
            }

            internal void Tube(int material, Vector3[] path, float radius, Vector3 across, int sides, bool closed = false)
            {
                var section = new Vector2[sides];
                for (int i = 0; i < sides; i++)
                {
                    float a = i * (2f * Mathf.PI / sides);
                    section[i] = radius * new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                }
                Sweep(material, path, across, section, 1f / (2f * Mathf.PI * radius), closed);
            }

            internal void Buckle(Vector3 center, float width, float height)
            {
                float x = width * .5f, y = height * .5f;
                const float cut = .004f;
                Tube(Iron, new[] { center + P(-x + cut, -y, 0f), center + P(-x, -y + cut, 0f),
                    center + P(-x, y - cut, 0f), center + P(-x + cut, y, 0f), center + P(x - cut, y, 0f),
                    center + P(x, y - cut, 0f), center + P(x, -y + cut, 0f), center + P(x - cut, -y, 0f) },
                    BuckleRadius, Vector3.forward, 6, closed: true);
                Tube(Iron, new[] { center + P(-x, 0f, 0f), center + P(x, 0f, 0f) }, .0028f, Vector3.forward, 6);
            }

            internal void Stud(Vector3 at, Vector3 outward) =>
                Tube(Iron, new[] { at - outward * .004f, at + outward * .001f }, .004f, Vector3.up, 6);

            internal void Stitches(Vector3 from, Vector3 to, int count, int axis, int side, int skin)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector3 a = Project(Vector3.Lerp(from, to, (i + .14f) / count), axis, side, skin, .00045f);
                    Vector3 b = Project(Vector3.Lerp(from, to, (i + .70f) / count), axis, side, skin, .00045f);
                    Tube(Thread, new[] { a, b }, .0009f, Vector3.forward, 4);
                }
            }

            internal Vector3 Project(Vector3 point, int axis, int side, int skin, float offset)
            {
                int across = axis == 2 ? 0 : 2;
                float surface = float.NegativeInfinity;
                foreach (List<int> part in parts)
                {
                    for (int i = 0; i < part.Count && part[i] < skin; i += 3)
                    {
                        Vector3 a = vertices[part[i]], ab = vertices[part[i + 1]] - a, ac = vertices[part[i + 2]] - a;
                        float area = ab[across] * ac.y - ab.y * ac[across];
                        if (Mathf.Abs(area) < 1e-8f)
                            continue;
                        Vector3 sample = point - a;
                        float u = (sample[across] * ac.y - sample.y * ac[across]) / area;
                        float v = (ab[across] * sample.y - ab.y * sample[across]) / area;
                        if (u >= -.0001f && v >= -.0001f && u + v <= 1.0001f)
                            surface = Mathf.Max(surface, side * (a[axis] + u * ab[axis] + v * ac[axis]));
                    }
                }
                if (float.IsNegativeInfinity(surface))
                    throw new System.InvalidOperationException($"Backpack attachment misses the canvas at {point:F4}.");
                point[axis] = side * (surface + offset);
                return point;
            }

            private void Sweep(int material, Vector3[] path, Vector3 across, Vector2[] profile, float repeat,
                bool closed = false, float[] padding = null)
            {
                var previous = new Vector3[profile.Length];
                var current = new Vector3[profile.Length];
                float v = 0f;
                int length = path.Length, rings = closed ? length + 1 : length;
                for (int i = 0; i < rings; i++)
                {
                    int index = i % length;
                    int before = closed ? (index + length - 1) % length : Mathf.Max(index - 1, 0);
                    int after = closed ? (index + 1) % length : Mathf.Min(index + 1, length - 1);
                    Vector3 tangent = (path[after] - path[before]).normalized;
                    Vector3 x = Vector3.ProjectOnPlane(across, tangent).normalized;
                    Vector3 y = Vector3.Cross(tangent, x);
                    float pad = padding?[index] ?? 0f;
                    for (int k = 0; k < profile.Length; k++)
                        current[k] = path[index] + x * (profile[k].x * (1f + .18f * pad)) +
                            y * (profile[k].y * (1f + .8f * pad));
                    if (i == 0)
                    {
                        if (!closed)
                            Cap(material, current, -tangent);
                    }
                    else
                    {
                        int segmentMaterial = padding != null && pad > 0f && padding[before] > 0f ? Gusset : material;
                        float nextV = v + Vector3.Distance(path[index], path[before]) * repeat;
                        for (int k = 0; k < profile.Length; k++)
                        {
                            int next = (k + 1) % profile.Length;
                            float u = (float)k / profile.Length, nextU = (float)(k + 1) / profile.Length;
                            Quad(segmentMaterial, previous[k], previous[next], current[next], current[k],
                                new Vector2(u,v), new Vector2(nextU,v), new Vector2(nextU,nextV), new Vector2(u,nextV));
                        }
                        v = nextV;
                    }
                    if (!closed && i == length - 1)
                        Cap(material, current, tangent);
                    (previous, current) = (current, previous);
                }
            }

            private void Cap(int material, Vector3[] ring, Vector3 direction)
            {
                Vector3 center = Vector3.zero;
                foreach (Vector3 p in ring)
                    center += p / ring.Length;
                for (int i = 0; i < ring.Length; i++)
                {
                    Vector3 a = ring[i], b = ring[(i + 1) % ring.Length];
                    if (Vector3.Dot(Vector3.Cross(a - center, b - center), direction) < 0f)
                        (a, b) = (b, a);
                    int start = vertices.Count;
                    Vertex(center, new Vector2(.5f, .5f));
                    Vertex(a, new Vector2(a.x * 4f, (a.y + a.z) * 4f));
                    Vertex(b, new Vector2(b.x * 4f, (b.y + b.z) * 4f));
                    Triangle(material, start, start + 1, start + 2);
                }
            }

            private void Quad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 u, Vector2 v, Vector2 w, Vector2 x)
            {
                int start = vertices.Count;
                Vertex(a, u); Vertex(b, v); Vertex(c, w); Vertex(d, x);
                Triangle(material, start, start + 1, start + 2);
                Triangle(material, start, start + 2, start + 3);
            }

            private void Vertex(Vector3 point, Vector2 uv) { vertices.Add(point); uvs.Add(uv); }
            private void Triangle(int material, int a, int b, int c)
            {
                // Small mitres can meet at a single vertex. They add no face.
                Vector3 cross = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                if (cross.sqrMagnitude <= 1e-16f)
                    return;
                parts[material].Add(a);
                parts[material].Add(b);
                parts[material].Add(c);
            }

            internal Mesh Finish()
            {
                var mesh = new Mesh { name = "MuckVR Rolltop Backpack", subMeshCount = parts.Length };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uvs);
                for (int i = 0; i < parts.Length; i++)
                    mesh.SetTriangles(parts[i], i, false);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
