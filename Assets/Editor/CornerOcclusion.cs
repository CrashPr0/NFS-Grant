using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using NSFGrant.Core;

namespace NSFGrant.EditorTools
{
    /// <summary>
    /// Baked ambient occlusion for the Discovery Hall: soft dark gradients in
    /// the corners of the rooms, corridors and hub, on the floor under the
    /// exhibit panels, and on the wall behind the wall-mounted one. Drawn by
    /// NSFGrant/CornerOcclusion as quads lying 4 mm off those surfaces.
    ///
    /// The panels themselves are not touched. The patches under them belong
    /// to the room's four slots, not to the panels, so every information
    /// format stands on the same shading whichever slot it is given.
    ///
    /// All three rooms draw one shared mesh (they are built from the same
    /// dimensions), so no room can come out darker than another. Whole hall:
    /// four draw calls, one material, no textures, no colliders.
    ///
    /// Surfaces are read back from the walls DiscoveryHallBuilder has just
    /// placed, so moving a wall there moves its shading too.
    /// </summary>
    public static class CornerOcclusion
    {
        private const string AssetDir = "Assets/StudyContent";

        // Clearance above the surface, as for the contact shadows.
        private const float Lift = 0.004f;

        // How far the shading reaches (m) and how dark it starts (0..1).
        private const float FloorReach = 0.7f, FloorDark = 0.7f;
        private const float WallReach = 0.45f, WallDark = 0.6f;
        private const float CeilingReach = 0.6f, CeilingDark = 0.6f;
        private const float CornerReach = 0.5f, CornerDark = 0.55f;
        private const float TrimReach = 0.3f, TrimDark = 0.45f;
        private const float PanelReach = 0.38f, PanelDark = 0.5f;
        private const float PanelWallReach = 0.24f, PanelWallDark = 0.5f;

        private static Mesh _roomMesh;
        private static Material _material;

        /// <summary>Drops cached assets; call at the start of every scene build.</summary>
        public static void Reset()
        {
            _roomMesh = null;
            _material = null;
        }

        // ------------------------------------------------------------ room

        /// <summary>Shades one exhibit room and its corridor. Call once the room is complete.</summary>
        public static void AddToRoom(Transform station, string stationId)
        {
            if (_roomMesh == null)
            {
                var quads = new QuadMesh();
                if (!BuildRoom(quads, station, stationId))
                {
                    return;
                }
                _roomMesh = quads.Save("DiscoveryHallRoomOcclusion");
            }
            AddRenderer(station, _roomMesh);
        }

        private static bool BuildRoom(QuadMesh quads, Transform station, string stationId)
        {
            if (!TryBox(station, $"{stationId}_BackWall", out Bounds back) ||
                !TryBox(station, "SideWall_R", out Bounds side) ||
                !TryBox(station, "FrontWall_R", out Bounds front) ||
                !TryBox(station, "Ceiling", out Bounds ceiling) ||
                !TryBox(station, "Baseboard_Back", out Bounds baseBack) ||
                !TryBox(station, "Baseboard_R", out Bounds baseSide) ||
                !TryBox(station, "Crown_Back", out Bounds crown) ||
                !TryBox(station, "Corridor_R", out Bounds corridor) ||
                !TryBox(station, "CorridorCeiling", out Bounds corridorCeiling) ||
                !TryBox(station, "CarpetRunner", out Bounds runner))
            {
                return false;
            }

            float floorY = FloorTop(station, $"{stationId}_Platform") + Lift;
            float wallX = side.min.x - Lift;
            float backZ = back.max.z + Lift;
            float frontZ = front.min.z - Lift;
            float ceilingY = ceiling.min.y - Lift;
            float baseX = baseSide.min.x - Lift;      // baseboards stand proud of the walls
            float baseZ = baseBack.max.z + Lift;
            float baseTop = baseBack.max.y;
            float crownBottom = crown.min.y;
            float doorX = corridor.min.x;             // corridor walls continue the door opening
            float hallX = doorX - Lift;
            float hallCeilingY = corridorCeiling.min.y - Lift;
            float hallEndZ = corridor.max.z;          // the hub wall's inner face
            float hallReach = doorX - runner.max.x;   // up to the carpet, no further

            Vector3 up = Vector3.up, down = Vector3.down;
            Vector3 toFront = Vector3.forward, toBack = Vector3.back;

            // --- Back wall.
            quads.Strip(new Vector3(-baseX, floorY, baseZ), new Vector3(baseX, floorY, baseZ),
                        toFront, FloorReach, FloorDark);
            quads.Strip(new Vector3(-baseX, floorY, baseZ), new Vector3(baseX, floorY, baseZ),
                        up, TrimReach, TrimDark);
            quads.Strip(new Vector3(-wallX, crownBottom, backZ), new Vector3(wallX, crownBottom, backZ),
                        down, WallReach, WallDark);
            quads.Strip(new Vector3(-wallX, ceilingY, backZ), new Vector3(wallX, ceilingY, backZ),
                        toFront, CeilingReach, CeilingDark);

            foreach (float s in new[] { -1f, 1f })
            {
                Vector3 inward = new Vector3(-s, 0f, 0f);

                // --- Side wall.
                quads.Strip(new Vector3(s * baseX, floorY, baseZ), new Vector3(s * baseX, floorY, frontZ),
                            inward, FloorReach, FloorDark);
                quads.Strip(new Vector3(s * baseX, floorY, baseZ), new Vector3(s * baseX, floorY, frontZ),
                            up, TrimReach, TrimDark);
                quads.Strip(new Vector3(s * wallX, crownBottom, backZ), new Vector3(s * wallX, crownBottom, frontZ),
                            down, WallReach, WallDark);
                quads.Strip(new Vector3(s * wallX, ceilingY, backZ), new Vector3(s * wallX, ceilingY, frontZ),
                            inward, CeilingReach, CeilingDark);

                // --- Front wall (no trim), either side of the door.
                quads.Strip(new Vector3(s * doorX, floorY, frontZ), new Vector3(s * wallX, floorY, frontZ),
                            toBack, FloorReach, FloorDark);
                quads.Strip(new Vector3(s * doorX, floorY, frontZ), new Vector3(s * wallX, floorY, frontZ),
                            up, WallReach, WallDark);

                // --- Corridor. Its floor shading runs on from the front
                // wall's around the door corner, and stops at the carpet.
                quads.Corner(new Vector3(s * doorX, floorY, frontZ), inward * hallReach,
                             toBack * FloorReach, FloorDark);
                quads.Strip(new Vector3(s * doorX, floorY, frontZ), new Vector3(s * doorX, floorY, hallEndZ),
                            inward, hallReach, FloorDark);
                quads.Strip(new Vector3(s * hallX, floorY, front.center.z), new Vector3(s * hallX, floorY, hallEndZ),
                            up, WallReach, WallDark);
                quads.Strip(new Vector3(s * hallX, hallCeilingY, front.center.z), new Vector3(s * hallX, hallCeilingY, hallEndZ),
                            down, WallReach, WallDark);
                quads.Strip(new Vector3(s * hallX, hallCeilingY, front.center.z), new Vector3(s * hallX, hallCeilingY, hallEndZ),
                            inward, CeilingReach, CeilingDark);
            }
            // Ceiling and wall top over the door, one run from side to side.
            quads.Strip(new Vector3(-wallX, ceilingY, frontZ), new Vector3(wallX, ceilingY, frontZ),
                        toBack, CeilingReach, CeilingDark);
            quads.Strip(new Vector3(-wallX, ceilingY, frontZ), new Vector3(wallX, ceilingY, frontZ),
                        down, WallReach, WallDark);

            foreach (Transform child in station)
            {
                if (child.name == "Pilaster")
                {
                    // The room's vertical corners, which the pilasters stand
                    // in: shade each wall outward from the pilaster's edge.
                    Vector3 p = child.localPosition;
                    if (!TryBox(child, "Shaft", out Bounds shaft))
                    {
                        continue;
                    }
                    float sx = Mathf.Sign(p.x);
                    bool atBack = p.z < side.center.z;
                    float edgeX = p.x - sx * shaft.extents.x;
                    float edgeZ = p.z + (atBack ? shaft.extents.z : -shaft.extents.z);
                    float faceZ = atBack ? backZ : frontZ;
                    Vector3 rise = up * (crownBottom - baseTop);
                    quads.Strip(new Vector3(sx * wallX, baseTop, edgeZ), new Vector3(sx * wallX, baseTop, edgeZ) + rise,
                                atBack ? toFront : toBack, CornerReach, CornerDark);
                    float bottom = atBack ? baseTop : floorY, top = atBack ? crownBottom : ceilingY;
                    quads.Strip(new Vector3(edgeX, bottom, faceZ), new Vector3(edgeX, top, faceZ),
                                new Vector3(-sx, 0f, 0f), CornerReach, CornerDark);
                    // ...and evenly dark in the slit behind the pilaster.
                    quads.Fill(new Vector3(sx * wallX, baseTop, faceZ), new Vector3(0f, 0f, edgeZ - faceZ), rise, CornerDark);
                    quads.Fill(new Vector3(sx * wallX, bottom, faceZ), new Vector3(edgeX - sx * wallX, 0f, 0f),
                               up * (top - bottom), CornerDark);
                }
                else if (child.TryGetComponent(out CounterbalancedZone _) && TryBox(child, "Frame", out Bounds frame))
                {
                    // Floor under one of the four exhibit slots.
                    Vector3 p = child.localPosition;
                    quads.Skirt(new Vector3(p.x, floorY, p.z), Vector3.right * (frame.extents.x - 0.1f),
                                Vector3.forward * 0.05f, PanelReach, PanelDark, filled: true);
                }
                else if (child.name == $"{stationId}_Action" &&
                         TryBox(child, "Frame", out Bounds body) && TryBox(child, "Header", out Bounds header))
                {
                    // The wall-mounted panel: its floor line is the side
                    // wall's, so only the wall behind it needs shading.
                    Vector3 p = child.localPosition;
                    body.Encapsulate(header);
                    quads.Skirt(new Vector3(Mathf.Sign(p.x) * wallX, p.y + body.center.y, p.z),
                                Vector3.forward * body.extents.x, Vector3.up * body.extents.y,
                                PanelWallReach, PanelWallDark, filled: false);
                }
            }
            return true;
        }

        // ------------------------------------------------------------- hub

        /// <summary>
        /// Shades the hexagonal hub: where its six walls meet the floor and
        /// each other. The ceiling is glass, so it gets none.
        /// </summary>
        public static void AddToHub(Transform hub)
        {
            var quads = new QuadMesh();
            float floorY = FloorTop(hub, "HubFloor") + Lift;
            float tan30 = Mathf.Tan(Mathf.PI / 6f);

            foreach (Transform holder in hub)
            {
                bool doorway = holder.name.StartsWith("HubDoorway_");
                if (!doorway && !holder.name.StartsWith("HubWall_"))
                {
                    continue;
                }
                // Holder frame: the wall runs along X, the hub is on -Z.
                if (!TryBox(holder, doorway ? "Side" : "Wall", out Bounds wall))
                {
                    return;
                }
                quads.Frame = Matrix4x4.TRS(holder.localPosition, holder.localRotation, Vector3.one);
                float faceZ = wall.min.z - Lift;
                float halfWidth = (holder.localPosition.magnitude + wall.min.z) * tan30;
                float ceilingY = wall.max.y;
                if (TryBox(hub, "HubCeiling", out Bounds glass))
                {
                    ceilingY = Mathf.Min(ceilingY, glass.center.y);
                }
                // The neighbouring walls lean away at 60 degrees, so floor
                // shading widens as it comes in and still ends against them.
                Vector3 flare = Vector3.right * (FloorReach * tan30);

                foreach (float s in new[] { -1f, 1f })
                {
                    float inner = 0f;
                    if (doorway)
                    {
                        inner = Mathf.Min(Mathf.Abs(wall.min.x), Mathf.Abs(wall.max.x));
                        // Round the opening's corner into the corridor's
                        // shading, which stops at the carpet (BuildRoom).
                        quads.Corner(new Vector3(s * inner, floorY, faceZ),
                                     new Vector3(-s * CorridorFloorReach, 0f, 0f), Vector3.back * FloorReach, FloorDark);
                    }
                    Vector3 from = new Vector3(s * inner, floorY, faceZ), to = new Vector3(s * halfWidth, floorY, faceZ);
                    quads.Strip(from, to, Vector3.back, FloorReach, FloorDark, endShift: s * flare);
                    quads.Strip(from, to, Vector3.up, WallReach, WallDark);
                    quads.Strip(to, new Vector3(to.x, ceilingY, faceZ),
                                new Vector3(-s, 0f, 0f), CornerReach, CornerDark);
                }
            }
            AddRenderer(hub, quads.Save("DiscoveryHallHubOcclusion"));
        }

        // Corridor half-width minus the carpet's: what BuildRoom measures.
        private const float CorridorFloorReach = 0.3f;

        // --------------------------------------------------------- helpers

        /// <summary>An unrotated box child's bounds in its parent's space.</summary>
        private static bool TryBox(Transform parent, string name, out Bounds box)
        {
            Transform child = parent.Find(name);
            if (child == null)
            {
                Debug.LogWarning($"[CornerOcclusion] {parent.name} has no \"{name}\"; no corner shading there.");
                box = default;
                return false;
            }
            box = new Bounds(child.localPosition, child.localScale);
            return true;
        }

        /// <summary>Top of a floor disc (a cylinder primitive: 2 units tall before scaling).</summary>
        private static float FloorTop(Transform parent, string name)
        {
            Transform disc = parent.Find(name);
            return disc == null ? 0f : disc.localPosition.y + disc.localScale.y;
        }

        private static void AddRenderer(Transform parent, Mesh mesh)
        {
            if (_material == null)
            {
                var shader = Shader.Find("NSFGrant/CornerOcclusion");
                if (shader == null)
                {
                    Debug.LogWarning("[CornerOcclusion] NSFGrant/CornerOcclusion not found; no corner shading.");
                    return;
                }
                _material = new Material(shader) { name = "CornerOcclusion", enableInstancing = true };
            }
            var go = new GameObject("CornerOcclusion");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        /// <summary>
        /// Collects gradient quads. Every piece fades to nothing on each side
        /// that isn't against another surface, so pieces can overlap (corners
        /// where two meet come out darker) without showing an edge.
        /// </summary>
        private sealed class QuadMesh
        {
            private readonly List<Vector3> _vertices = new List<Vector3>();
            private readonly List<Vector4> _edges = new List<Vector4>();
            private readonly List<int> _triangles = new List<int>();

            /// <summary>Transform applied to everything added from now on.</summary>
            public Matrix4x4 Frame = Matrix4x4.identity;

            /// <summary>
            /// Gradient along the line a-b, dark there and clear
            /// <paramref name="reach"/> away in <paramref name="direction"/>.
            /// <paramref name="endShift"/> slides the clear side's b end.
            /// </summary>
            public void Strip(Vector3 a, Vector3 b, Vector3 direction, float reach, float strength,
                Vector3 endShift = default)
            {
                Vector3 across = direction * reach;
                Quad(a, b, b + across + endShift, a + across,
                     new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 1f), strength, 0f);
            }

            /// <summary>Evenly dark parallelogram, for the hidden side of a strip's dark edge.</summary>
            public void Fill(Vector3 corner, Vector3 x, Vector3 y, float strength)
            {
                Vector2 dark = Vector2.zero;
                Quad(corner, corner + x, corner + x + y, corner + y, dark, dark, dark, dark, strength, 0f);
            }

            /// <summary>Quarter-round gradient off an outside corner, joining the strips on both its sides.</summary>
            public void Corner(Vector3 corner, Vector3 u, Vector3 v, float strength, float flat = 0f)
            {
                Quad(corner, corner + u, corner + u + v, corner + v,
                     new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f), strength, flat);
            }

            /// <summary>
            /// Gradient all around a rectangle (center +/- x +/- y).
            /// <paramref name="filled"/> darkens the rectangle too, for a
            /// patch in plain view, and softens its edge so none shows.
            /// </summary>
            public void Skirt(Vector3 center, Vector3 x, Vector3 y, float reach, float strength, bool filled)
            {
                float profile = filled ? 1f : 0f;
                Vector3 u = x.normalized * reach, v = y.normalized * reach;
                Vector2 dark = new Vector2(0f, 0f), clear = new Vector2(1f, 0f);
                foreach (float s in new[] { -1f, 1f })
                {
                    Quad(center + s * x - y, center + s * x + y, center + s * (x + u) + y, center + s * (x + u) - y,
                         dark, dark, clear, clear, strength, profile);
                    Quad(center + s * y - x, center + s * y + x, center + s * (y + v) + x, center + s * (y + v) - x,
                         dark, dark, clear, clear, strength, profile);
                    foreach (float t in new[] { -1f, 1f })
                    {
                        Corner(center + s * x + t * y, s * u, t * v, strength, profile);
                    }
                }
                if (filled)
                {
                    Quad(center - x - y, center + x - y, center + x + y, center - x + y,
                         dark, dark, dark, dark, strength, profile);
                }
            }

            private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector2 ea, Vector2 eb, Vector2 ec, Vector2 ed, float strength, float flat)
            {
                int i = _vertices.Count;
                foreach (Vector3 p in new[] { a, b, c, d })
                {
                    _vertices.Add(Frame.MultiplyPoint3x4(p));
                }
                foreach (Vector2 e in new[] { ea, eb, ec, ed })
                {
                    _edges.Add(new Vector4(e.x, e.y, strength, flat));
                }
                _triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }

            public Mesh Save(string name)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(_vertices);
                mesh.SetUVs(0, _edges);
                mesh.SetTriangles(_triangles, 0);
                mesh.RecalculateBounds();
                Directory.CreateDirectory(AssetDir);
                string path = $"{AssetDir}/{name}.asset";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(mesh, path);
                return mesh;
            }
        }
    }
}
