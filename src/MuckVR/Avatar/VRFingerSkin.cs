using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Subdivides the local stock fingers at their bend joints.</summary>
    internal static class VRFingerSkin
    {
        internal sealed class Digit
        {
            public Vector3 Root, Middle, Tip;
            public float RootRadius, MiddleRadius, TipRadius;
            public int RootBone, MiddleBone;
            public bool IsThumb => MiddleBone < 0;
        }

        private const float FreeFingerStart = 2.56f;
        private const float TipRingStart = 2.77f;
        private const float ThumbStart = .315f;
        private const float ThumbTipStart = 2.58f;

        private sealed class Surface
        {
            internal readonly List<Vector3> Positions;
            internal readonly List<Vector3> Normals;
            internal readonly List<Vector4> Tangents;
            internal readonly List<Vector2> UV;
            internal readonly List<BoneWeight> Weights;
            internal readonly List<Matrix4x4> Bind;
            internal readonly List<Vector3> HandPoints = new List<Vector3>();

            internal Surface(Mesh source)
            {
                Positions = new List<Vector3>(source.vertices);
                Normals = new List<Vector3>(source.normals);
                Tangents = new List<Vector4>(source.tangents);
                UV = new List<Vector2>(source.uv);
                Weights = new List<BoneWeight>(source.boneWeights);
                Bind = new List<Matrix4x4>(source.bindposes);
            }

            internal int Interpolate(int a, int b, float fraction)
            {
                int index = Positions.Count;
                Positions.Add(Vector3.LerpUnclamped(Positions[a], Positions[b], fraction));
                Normals.Add(Vector3.LerpUnclamped(Normals[a], Normals[b], fraction));
                Tangents.Add(Vector4.LerpUnclamped(Tangents[a], Tangents[b], fraction));
                UV.Add(Vector2.LerpUnclamped(UV[a], UV[b], fraction));
                Weights.Add(Weights[a]);
                return index;
            }
        }

        internal static Mesh TryBuild(Mesh stock, int leftWrist, int rightWrist, out Digit[] left, out Digit[] right)
        {
            left = right = null;
            var surface = new Surface(stock);
            var submeshes = new List<int>[stock.subMeshCount];
            for (int i = 0; i < submeshes.Length; i++)
                submeshes[i] = new List<int>(stock.GetIndices(i));
            if (!BuildHand(surface, submeshes, leftWrist, -1, out left) ||
                !BuildHand(surface, submeshes, rightWrist, 1, out right))
                return null;

            var mesh = new Mesh { name = "MuckVR Local Body and Fingers" };
            mesh.SetVertices(surface.Positions);
            mesh.SetNormals(surface.Normals);
            mesh.SetTangents(surface.Tangents);
            mesh.SetUVs(0, surface.UV);
            mesh.bindposes = surface.Bind.ToArray();
            mesh.boneWeights = surface.Weights.ToArray();
            mesh.subMeshCount = submeshes.Length;
            for (int i = 0; i < submeshes.Length; i++)
                mesh.SetTriangles(submeshes[i], i, false);
            mesh.bounds = stock.bounds;
            return mesh;
        }

        private static bool BuildHand(Surface surface, List<int>[] submeshes, int wrist, int side, out Digit[] digits)
        {
            digits = null;
            Matrix4x4 bind = surface.Bind[wrist];
            // These cuts are in the stock forearm bind frame. Recover the wrist
            // translation from the corresponding original forearm bind matrix.
            int forearm = side < 0 ? 5 : 7;
            Matrix4x4 forearmBind = surface.Bind[forearm];
            Vector3 wristOffset = (forearmBind * bind.inverse).MultiplyPoint3x4(Vector3.zero);
            surface.HandPoints.Clear();
            foreach (Vector3 position in surface.Positions)
                surface.HandPoints.Add(forearmBind.MultiplyPoint3x4(position));

            var groups = new Dictionary<Vector3, HashSet<Vector3>>();
            foreach (List<int> triangles in submeshes)
            {
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int a = triangles[i + corner];
                        if (!IsTip(surface, wrist, a))
                            continue;
                        Vector3 point = surface.Positions[a];
                        if (!groups.TryGetValue(point, out HashSet<Vector3> neighbors))
                            groups.Add(point, neighbors = new HashSet<Vector3>());
                        for (int other = 0; other < 3; other++)
                        {
                            int b = triangles[i + other];
                            if (IsTip(surface, wrist, b))
                                neighbors.Add(surface.Positions[b]);
                        }
                    }
                }
            }

            var islands = new List<HashSet<Vector3>>();
            var visited = new HashSet<Vector3>();
            foreach (Vector3 start in groups.Keys)
            {
                if (!visited.Add(start))
                    continue;
                var island = new HashSet<Vector3> { start };
                var stack = new Stack<Vector3>();
                stack.Push(start);
                while (stack.Count > 0)
                {
                    foreach (Vector3 next in groups[stack.Pop()])
                    {
                        if (!visited.Add(next))
                            continue;
                        island.Add(next);
                        stack.Push(next);
                    }
                }
                if (island.Count != 12)
                    return false;
                islands.Add(island);
            }
            if (islands.Count != 4)
                return false;
            islands.Sort((a, b) => (side * forearmBind.MultiplyPoint3x4(Center(a)).x)
                .CompareTo(side * forearmBind.MultiplyPoint3x4(Center(b)).x));
            var parts = new Dictionary<Vector3, int>();
            for (int i = 0; i < islands.Count; i++)
                foreach (Vector3 point in islands[i])
                    parts.Add(point, i);

            int sourceCount = surface.Positions.Count;
            var tags = new int[sourceCount];
            for (int i = 0; i < sourceCount; i++)
            {
                tags[i] = -1;
                if (surface.Weights[i].boneIndex0 != wrist || surface.Weights[i].weight0 != 1f)
                    continue;
                if (parts.TryGetValue(surface.Positions[i], out int finger))
                    tags[i] = finger;
                else if (surface.HandPoints[i].x * side > ThumbStart)
                    tags[i] = 4;
            }

            digits = new Digit[5];
            var cuts = new Cut[5];
            var tips = new HashSet<Vector3>[5];
            for (int i = 0; i < cuts.Length; i++)
            {
                bool thumb = i == 4;
                Vector3 axis = thumb ? Vector3.right * side : Vector3.up;
                float start = thumb ? ThumbStart : FreeFingerStart;
                tips[i] = new HashSet<Vector3>();
                for (int v = 0; v < sourceCount; v++)
                    if (tags[v] == i && (!thumb || surface.HandPoints[v].y > ThumbTipStart))
                        tips[i].Add(surface.HandPoints[v]);
                if (tips[i].Count < (thumb ? 6 : 12))
                    return false;
                float firstTip = float.PositiveInfinity;
                foreach (Vector3 tip in tips[i])
                    firstTip = Mathf.Min(firstTip, Vector3.Dot(tip, axis));
                cuts[i] = new Cut(axis, start, (start + firstTip) * .5f, thumb);
            }

            for (int sub = 0; sub < submeshes.Length; sub++)
            {
                List<int> source = submeshes[sub];
                var result = new List<int>(source.Count);
                for (int i = 0; i < source.Count; i += 3)
                {
                    int a = source[i], b = source[i + 1], c = source[i + 2];
                    int finger = Mathf.Max(tags[a], Mathf.Max(tags[b], tags[c]));
                    if (finger < 0)
                    {
                        result.Add(a);
                        result.Add(b);
                        result.Add(c);
                        continue;
                    }
                    if ((tags[a] >= 0 && tags[a] != finger) || (tags[b] >= 0 && tags[b] != finger) ||
                        (tags[c] >= 0 && tags[c] != finger))
                        return false;
                    cuts[finger].SplitTriangle(surface, result, a, b, c);
                }
                submeshes[sub] = result;
            }

            for (int i = 0; i < digits.Length; i++)
            {
                Digit digit = cuts[i].Finish(surface, wrist, wristOffset, tips[i]);
                if (digit == null)
                    return false;
                digits[i] = digit;
            }
            return true;
        }

        private static bool IsTip(Surface surface, int wrist, int index) =>
            surface.Weights[index].boneIndex0 == wrist && surface.Weights[index].weight0 == 1f &&
            surface.HandPoints[index].y > TipRingStart;

        private static Vector3 Center(HashSet<Vector3> points)
        {
            Vector3 sum = Vector3.zero;
            foreach (Vector3 point in points)
                sum += point;
            return sum / points.Count;
        }

        private sealed class Cut
        {
            private readonly Vector3 axis;
            private readonly float start, middle;
            private readonly bool thumb;
            private readonly Dictionary<ulong, int> rootEdges = new Dictionary<ulong, int>();
            private readonly Dictionary<ulong, int> middleEdges = new Dictionary<ulong, int>();
            private readonly HashSet<int> curled = new HashSet<int>();

            internal Cut(Vector3 axis, float start, float middle, bool thumb)
            {
                this.axis = axis;
                this.start = start;
                this.middle = middle;
                this.thumb = thumb;
            }

            internal void SplitTriangle(Surface surface, List<int> output, int a, int b, int c)
            {
                Split(surface, new List<int> { a, b, c }, start, rootEdges, out List<int> palm, out List<int> fingers);
                Triangulate(palm, output);
                foreach (int index in fingers)
                    curled.Add(index);
                if (thumb)
                {
                    Triangulate(fingers, output);
                    return;
                }
                Split(surface, fingers, middle, middleEdges, out List<int> first, out List<int> last);
                foreach (int index in last)
                    curled.Add(index);
                Triangulate(first, output);
                Triangulate(last, output);
            }

            private void Split(Surface surface, List<int> polygon, float plane, Dictionary<ulong, int> edges,
                out List<int> below, out List<int> above)
            {
                below = new List<int>(4);
                above = new List<int>(4);
                for (int i = 0; i < polygon.Count; i++)
                {
                    int a = polygon[i], b = polygon[(i + 1) % polygon.Count];
                    float aDistance = Vector3.Dot(surface.HandPoints[a], axis) - plane;
                    float bDistance = Vector3.Dot(surface.HandPoints[b], axis) - plane;
                    (aDistance > 0f ? above : below).Add(a);
                    if ((aDistance > 0f) == (bDistance > 0f))
                        continue;
                    ulong edge = ((ulong)(uint)Mathf.Min(a, b) << 32) | (uint)Mathf.Max(a, b);
                    if (!edges.TryGetValue(edge, out int cut))
                    {
                        float fraction = aDistance / (aDistance - bDistance);
                        cut = surface.Interpolate(a, b, fraction);
                        surface.HandPoints.Add(Vector3.LerpUnclamped(surface.HandPoints[a], surface.HandPoints[b], fraction));
                        edges.Add(edge, cut);
                    }
                    below.Add(cut);
                    above.Add(cut);
                }
            }

            private static void Triangulate(List<int> polygon, List<int> output)
            {
                for (int i = 1; i + 1 < polygon.Count; i++)
                {
                    output.Add(polygon[0]);
                    output.Add(polygon[i]);
                    output.Add(polygon[i + 1]);
                }
            }

            internal Digit Finish(Surface surface, int wrist, Vector3 offset, HashSet<Vector3> tips)
            {
                if (rootEdges.Count == 0 || (!thumb && middleEdges.Count == 0))
                    return null;
                Bounds root = BoundsOf(surface, rootEdges);
                Bounds mid = thumb ? root : BoundsOf(surface, middleEdges);
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                foreach (Vector3 point in tips)
                {
                    low = Mathf.Min(low, point.z);
                    high = Mathf.Max(high, point.z);
                }

                var digit = new Digit
                {
                    Root = root.center - offset, Middle = mid.center - offset, Tip = Center(tips) - offset,
                    RootRadius = root.extents.z, MiddleRadius = mid.extents.z, TipRadius = (high - low) * .5f,
                    RootBone = surface.Bind.Count, MiddleBone = thumb ? -1 : surface.Bind.Count + 1
                };
                Matrix4x4 wristBind = surface.Bind[wrist];
                surface.Bind.Add(Matrix4x4.Translate(-digit.Root) * wristBind);
                if (!thumb)
                    surface.Bind.Add(Matrix4x4.Translate(-digit.Middle) * wristBind);
                foreach (int index in curled)
                {
                    float p = Vector3.Dot(surface.HandPoints[index], axis);
                    var weight = new BoneWeight { weight0 = 1f, boneIndex0 = !thumb && p > middle ? digit.MiddleBone : digit.RootBone };
                    if (Mathf.Abs(p - start) < .00001f)
                        weight = Blend(wrist, digit.RootBone);
                    else if (!thumb && Mathf.Abs(p - middle) < .00001f)
                        weight = Blend(digit.RootBone, digit.MiddleBone);
                    surface.Weights[index] = weight;
                }
                return digit;
            }

            private static Bounds BoundsOf(Surface surface, Dictionary<ulong, int> edges)
            {
                Bounds result = default;
                bool hasPoint = false;
                foreach (int index in edges.Values)
                {
                    Vector3 point = surface.HandPoints[index];
                    if (hasPoint)
                        result.Encapsulate(point);
                    else
                    {
                        result = new Bounds(point, Vector3.zero);
                        hasPoint = true;
                    }
                }
                return result;
            }

            private static BoneWeight Blend(int a, int b) =>
                new BoneWeight { weight0 = .5f, weight1 = .5f, boneIndex0 = a, boneIndex1 = b };
        }
    }
}
