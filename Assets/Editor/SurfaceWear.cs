using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace NSFGrant.EditorTools
{
    /// <summary>
    /// Baked edge wear for the hall's stone trim (baseboards, doorway jambs
    /// and plinths) and the hub benches: softened edges, rubbed to a lighter
    /// stone in irregular patches, with a little grime just inside them.
    ///
    /// Done the trim-sheet way, so it costs nothing extra at runtime: the
    /// pieces stay on the ordinary Lit material with one texture fetch, and
    /// swap the primitive cube for a box with a real bevel whose UVs run
    /// along each edge (u) and in from it (v). A cube's own 0-1 UVs can't do
    /// this - they stretch with the piece, so a 12 m baseboard and a bench
    /// leg could never share an edge texture.
    ///
    /// The pattern depends only on a piece's size, never on which room it is
    /// in, so the three exhibit rooms stay identical, left matches right, and
    /// the exhibit panels are not touched (docs/AESTHETICS_PLAN.md, Part A).
    /// Transforms, bounds and colliders are unchanged.
    /// </summary>
    public static class SurfaceWear
    {
        // Metres covered by the texture: along the edge, and in from it. The
        // second must exceed half the shortest side of every worn piece, so
        // it never repeats toward the middle of a face.
        private const float TileLength = 2f;
        private const float TileDepth = 0.25f;
        private const int TextureWidth = 512;
        private const int TextureHeight = 128;

        // Bevel width, and the depth past which the texture has no wear left.
        private const float BevelWidth = 0.008f;
        private const float WornDepth = 0.06f;

        // Texture level (sRGB) of unworn stone. Below white, so rubbed edges
        // have room to be lighter; Apply raises the material color to match.
        private const float BodyLevel = 0.74f;
        // Average (linear) of the plaster texture these pieces had before, so
        // the unworn stone keeps the brightness it was authored with.
        private const float PlasterAverage = 0.92f;

        private static readonly Dictionary<Vector3, Mesh> _meshes = new Dictionary<Vector3, Mesh>();
        private static readonly Dictionary<Color, Material> _materials = new Dictionary<Color, Material>();
        private static Texture2D _texture;

        /// <summary>Drops cached assets; call at the start of every scene build.</summary>
        public static void Reset()
        {
            _meshes.Clear();
            _materials.Clear();
            _texture = null;
        }

        /// <summary>
        /// Gives a scaled primitive cube worn edges. Its material must already
        /// carry <paramref name="color"/> (DiscoveryHallBuilder.ApplyColor).
        /// </summary>
        public static void Apply(GameObject box, Color color)
        {
            Vector3 size = box.transform.localScale;
            if (!_meshes.TryGetValue(size, out Mesh mesh))
            {
                mesh = BuildBox(size).ToMesh($"WornBox_{size.x:0.##}x{size.y:0.##}x{size.z:0.##}");
                _meshes.Add(size, mesh);
            }
            box.GetComponent<MeshFilter>().sharedMesh = mesh;

            var renderer = box.GetComponent<Renderer>();
            if (!_materials.TryGetValue(color, out Material material))
            {
                Color body = color.linear * (PlasterAverage / Mathf.GammaToLinearSpace(BodyLevel));
                body.a = 1f;
                material = new Material(renderer.sharedMaterial)
                {
                    name = "WornStone",
                    color = body.gamma,
                    mainTexture = Texture(),
                    mainTextureScale = Vector2.one
                };
                _materials.Add(color, material);
            }
            renderer.sharedMaterial = material;
        }

        // ------------------------------------------------------------ texture

        private static Texture2D Texture()
        {
            if (_texture == null)
            {
                _texture = new Texture2D(TextureWidth, TextureHeight, TextureFormat.RGBA32, true)
                {
                    wrapModeU = TextureWrapMode.Repeat,
                    wrapModeV = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear
                };
                _texture.SetPixels32(BakePixels());
                _texture.Apply();
                Directory.CreateDirectory("Assets/StudyContent");
                const string path = "Assets/StudyContent/DiscoveryHallEdgeWear.asset";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(_texture, path);
            }
            return _texture;
        }

        /// <summary>
        /// The wear sheet: u runs along an edge (tiles), v = 0 is the edge
        /// itself. Baked on the CPU, deterministic.
        /// </summary>
        internal static Color32[] BakePixels()
        {
            var pixels = new Color32[TextureWidth * TextureHeight];
            for (int y = 0; y < TextureHeight; y++)
            {
                float depth = (y + 0.5f) / TextureHeight * TileDepth;
                for (int x = 0; x < TextureWidth; x++)
                {
                    float along = (float)x / TextureWidth;
                    // Handled stretches wear through, the rest barely does:
                    // without that contrast it reads as a painted outline.
                    float handled = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(0.35f, 0.75f, 0.6f * Noise(along * 9f, 0f, 9, 41) +
                                                        0.4f * Noise(along * 37f, 0f, 37, 43)));
                    float width = Mathf.Lerp(0.004f, 0.018f, handled);
                    // Two sizes of noise fray the rubbed band's inner edge.
                    float fray = Noise(along * 71f, depth * 35f, 71, 47) +
                                 0.6f * Noise(along * 233f, depth * 110f, 233, 59) - 0.8f;
                    float worn = Mathf.Lerp(0.12f, 0.85f, handled) * (1f - Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(width * 0.3f, width * 1.5f, depth + fray * 0.012f)));

                    // Dirt collects just inside the edge and fades out by
                    // WornDepth. Past that is plain mottled stone, faint
                    // enough that the seams where strips meet don't show.
                    float fade = Mathf.Clamp01(1f - depth / WornDepth);
                    float grime = fade * Mathf.Lerp(0.03f, 0.12f, Noise(along * 23f, depth * 40f, 23, 53));
                    float grain = 0.03f * (DiscoveryHallBuilder.Hash01(x, y, 11) - 0.5f) +
                                  0.05f * (Noise(along * 80f, depth * 40f, 80, 23) - 0.5f);

                    float level = BodyLevel * (1f - grime * (1f - worn)) * (1f + 0.29f * worn) * (1f + grain);
                    byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(level) * 255f);
                    pixels[y * TextureWidth + x] = new Color32(b, b, b, 255);
                }
            }
            return pixels;
        }

        /// <summary>Smooth value noise in [0, 1], repeating every <paramref name="periodX"/> cells in x.</summary>
        private static float Noise(float x, float y, int periodX, int seed)
        {
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float tx = Mathf.SmoothStep(0f, 1f, x - x0);
            float ty = Mathf.SmoothStep(0f, 1f, y - y0);
            int x1 = (x0 + 1) % periodX;
            x0 %= periodX;
            return Mathf.Lerp(
                Mathf.Lerp(DiscoveryHallBuilder.Hash01(x0, y0, seed), DiscoveryHallBuilder.Hash01(x1, y0, seed), tx),
                Mathf.Lerp(DiscoveryHallBuilder.Hash01(x0, y0 + 1, seed), DiscoveryHallBuilder.Hash01(x1, y0 + 1, seed), tx),
                ty);
        }

        // --------------------------------------------------------------- mesh

        /// <summary>
        /// Beveled box filling the unit cube, for a transform scaled to
        /// <paramref name="size"/> (so bevel and UVs are right in metres once
        /// scaled). Each face is split like a hip roof into four strips, one
        /// per edge, so every edge gets its own run of the wear texture.
        /// </summary>
        internal static BoxGeometry BuildBox(Vector3 size)
        {
            var box = new BoxGeometry(size);
            Vector3 half = size * 0.5f;
            float bevel = Mathf.Min(BevelWidth, 0.2f * Mathf.Min(size.x, Mathf.Min(size.y, size.z)));

            for (int axis = 0; axis < 3; axis++)
            {
                int b = (axis + 1) % 3;
                int c = (axis + 2) % 3;
                float extentB = half[b] - bevel;
                float extentC = half[c] - bevel;
                // Depth of the strips = where the four of them meet.
                float inner = Mathf.Min(extentB, extentC);

                foreach (int sign in Signs)
                {
                    Vector3 normal = Axis(axis, sign);
                    foreach (int side in Signs)
                    {
                        // Strip along b, at the +/-c edge; then the reverse.
                        AddStrip(box, axis, sign, b, extentB, c, side, extentC, inner, half[axis], bevel);
                        AddStrip(box, axis, sign, c, extentC, b, side, extentB, inner, half[axis], bevel);

                        // Bevel along c, joining this face to the +/-b face.
                        // Each side keeps its face's normal, so the bevel
                        // shades as a rounded edge.
                        Vector3 other = Axis(b, side);
                        Vector3 onFace = normal * half[axis] + other * extentB;
                        Vector3 onOther = normal * (half[axis] - bevel) + other * half[b];
                        Vector3 run = Axis(c, 1) * extentC;
                        int i = box.Count;
                        box.Add(onFace - run, normal, EdgeUv(axis, sign, b, side, -extentC, bevel * 0.5f));
                        box.Add(onFace + run, normal, EdgeUv(axis, sign, b, side, extentC, bevel * 0.5f));
                        box.Add(onOther + run, other, EdgeUv(axis, sign, b, side, extentC, bevel * 0.5f));
                        box.Add(onOther - run, other, EdgeUv(axis, sign, b, side, -extentC, bevel * 0.5f));
                        box.AddTriangle(i, i + 1, i + 2);
                        box.AddTriangle(i, i + 2, i + 3);
                    }
                }
            }

            // Corner triangles closing the three bevels that meet there.
            foreach (int sx in Signs)
            {
                foreach (int sy in Signs)
                {
                    foreach (int sz in Signs)
                    {
                        var corner = new Vector3(sx * (half.x - bevel), sy * (half.y - bevel), sz * (half.z - bevel));
                        Vector2 uv = EdgeUv(0, sx, 1, sy, sz * (half.z - bevel), bevel * 0.5f);
                        int i = box.Count;
                        box.Add(corner + Axis(0, sx) * bevel, Axis(0, sx), uv);
                        box.Add(corner + Axis(1, sy) * bevel, Axis(1, sy), uv);
                        box.Add(corner + Axis(2, sz) * bevel, Axis(2, sz), uv);
                        box.AddTriangle(i, i + 1, i + 2);
                    }
                }
            }
            return box;
        }

        private static readonly int[] Signs = { -1, 1 };

        private static Vector3 Axis(int axis, float value)
        {
            Vector3 v = Vector3.zero;
            v[axis] = value;
            return v;
        }

        /// <summary>One face's strip along one edge: a trapezoid, or a triangle on the short sides.</summary>
        private static void AddStrip(BoxGeometry box, int axis, int sign, int run, float runExtent,
            int cross, int side, float crossExtent, float inner, float faceDistance, float bevel)
        {
            Vector3 normal = Axis(axis, sign);
            Vector3 edge = normal * faceDistance + Axis(cross, side * crossExtent);
            Vector3 middle = normal * faceDistance + Axis(cross, side * (crossExtent - inner));
            float ridge = runExtent - inner;

            int i = box.Count;
            box.Add(edge + Axis(run, -runExtent), normal, EdgeUv(axis, sign, cross, side, -runExtent, bevel));
            box.Add(edge + Axis(run, runExtent), normal, EdgeUv(axis, sign, cross, side, runExtent, bevel));
            box.Add(middle + Axis(run, ridge), normal, EdgeUv(axis, sign, cross, side, ridge, bevel + inner));
            box.AddTriangle(i, i + 1, i + 2);
            if (ridge > 1e-5f)
            {
                box.Add(middle + Axis(run, -ridge), normal, EdgeUv(axis, sign, cross, side, -ridge, bevel + inner));
                box.AddTriangle(i, i + 2, i + 3);
            }
        }

        /// <summary>
        /// Texture coordinate at <paramref name="along"/> metres along the
        /// edge between two faces and <paramref name="depth"/> metres in from
        /// it. Both faces get the same run, so wear wraps around the edge.
        /// </summary>
        private static Vector2 EdgeUv(int axisA, int signA, int axisB, int signB, float along, float depth)
        {
            if (axisA > axisB)
            {
                (axisA, axisB) = (axisB, axisA);
                (signA, signB) = (signB, signA);
            }
            // Underside edges sit on the floor or out of reach: no wear.
            bool underside = axisA == 1 && signA < 0 || axisB == 1 && signB < 0;
            // Golden-ratio steps start each of the 12 edges elsewhere.
            int edge = (axisA + axisB - 1) * 4 + (signA > 0 ? 2 : 0) + (signB > 0 ? 1 : 0);
            return new Vector2(along / TileLength + edge * 0.618f,
                               (depth + (underside ? WornDepth : 0f)) / TileDepth);
        }

        /// <summary>Vertex lists in metres, converted to the unit cube on the way into the mesh.</summary>
        internal sealed class BoxGeometry
        {
            public readonly Vector3 Size;
            public readonly List<Vector3> Positions = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<Vector2> Uvs = new List<Vector2>();
            public readonly List<int> Triangles = new List<int>();

            public BoxGeometry(Vector3 size)
            {
                Size = size;
            }

            public int Count => Positions.Count;

            public void Add(Vector3 position, Vector3 normal, Vector2 uv)
            {
                Positions.Add(position);
                Normals.Add(normal);
                Uvs.Add(uv);
            }

            /// <summary>Triangle wound so it faces along its vertices' normals.</summary>
            public void AddTriangle(int a, int b, int c)
            {
                Vector3 face = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
                if (Vector3.Dot(face, Normals[a] + Normals[b] + Normals[c]) < 0f)
                {
                    (b, c) = (c, b);
                }
                Triangles.Add(a);
                Triangles.Add(b);
                Triangles.Add(c);
            }

            public Mesh ToMesh(string name)
            {
                var inverse = new Vector3(1f / Size.x, 1f / Size.y, 1f / Size.z);
                var mesh = new Mesh { name = name };
                mesh.SetVertices(Positions.ConvertAll(p => Vector3.Scale(p, inverse)));
                // Scaling the object divides normals by the scale; undo it.
                mesh.SetNormals(Normals.ConvertAll(n => Vector3.Scale(n, Size).normalized));
                mesh.SetUVs(0, Uvs);
                mesh.SetTriangles(Triangles, 0);
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
