using UnityEditor;
using UnityEngine;

namespace NSFGrant.EditorTools
{
    /// <summary>
    /// Bakes the small textures NSFGrant/AnimatedWater reads for the hub
    /// waterfall, on the CPU at scene-build time (works under -nographics,
    /// like the plaster and sky bakes):
    ///
    ///   DiscoveryHallWaterFlow   how the falling water departs from a
    ///                            straight drop. RG = velocity offset, B =
    ///                            white water.
    ///   DiscoveryHallBasinFlow   how the basin water moves away from where
    ///                            the sheets land. RG = velocity, B = foam,
    ///                            A = distance from the landing line.
    ///   DiscoveryHallWaterNoise  tiling pattern the flow carries. R = broad
    ///                            streaks, G = fine streaks, B = foam lace.
    ///
    /// The flow is water parting around a few ledges in the monolith
    /// (potential flow past an obstacle, softened at the core), gathering
    /// into strands that churn where they meet, and breaking up more the
    /// further it falls (curl noise, so nothing appears or vanishes
    /// mid-sheet). Everything is a fixed function of position: every build
    /// and every participant gets the same waterfall. The textures hold
    /// data, not color, so they are created linear.
    /// </summary>
    public static class WaterFlowBaker
    {
        /// <summary>Area the flow map covers, in meters: the outer sheet.</summary>
        public static readonly Vector2 SheetSize = new Vector2(1.9f, 3.7f);

        public const int FlowWidth = 128;
        public const int FlowHeight = 256;
        public const int NoiseSize = 256;
        public const int BasinMapSize = 128;

        /// <summary>Basin water disc diameters in meters (local x, z).</summary>
        public static readonly Vector2 BasinSize = new Vector2(3.1f, 2.1f);

        // Where the sheets meet the water: a line this far from the disc
        // center (local z, meters), this long to either side.
        private const float LandingZ = -0.58f;
        private const float LandingHalfWidth = 0.85f;

        /// <summary>Distance (meters) the basin map's alpha channel spans.</summary>
        public const float RippleRange = 2f;

        private const string AssetDir = "Assets/StudyContent";

        // Ledges the water parts around: center x, y (meters from the
        // sheet's bottom-left corner), half width, half height. Wide and
        // shallow, off-center on purpose; none sits in the lip or the
        // splash zone.
        private static readonly Vector4[] Ledges =
        {
            new Vector4(0.58f, 2.72f, 0.26f, 0.09f),
            new Vector4(1.38f, 2.02f, 0.30f, 0.10f),
            new Vector4(0.70f, 1.22f, 0.24f, 0.08f),
        };

        private static Texture2D _flow;
        private static Texture2D _noise;
        private static Texture2D _basin;

        /// <summary>Drops cached textures so the next build bakes fresh ones.</summary>
        public static void Reset()
        {
            _flow = null;
            _noise = null;
            _basin = null;
        }

        public static Texture2D FlowTexture()
        {
            if (_flow == null)
            {
                _flow = Save("DiscoveryHallWaterFlow", BakeFlow(),
                    FlowWidth, FlowHeight, TextureWrapMode.Clamp);
            }
            return _flow;
        }

        public static Texture2D BasinTexture()
        {
            if (_basin == null)
            {
                _basin = Save("DiscoveryHallBasinFlow", BakeBasin(),
                    BasinMapSize, BasinMapSize, TextureWrapMode.Clamp);
            }
            return _basin;
        }

        public static Texture2D NoiseTexture()
        {
            if (_noise == null)
            {
                _noise = Save("DiscoveryHallWaterNoise", BakeNoise(),
                    NoiseSize, NoiseSize, TextureWrapMode.Repeat);
            }
            return _noise;
        }

        /// <summary>
        /// Points a sheet's material at the shared flow map. Sheets of
        /// different sizes sample the part of the map they cover, so the
        /// layers part around the same ledges. offsetMeters is the sheet's
        /// bottom-left corner relative to the outer sheet's; topSoftness
        /// fades in a sheet that starts partway down the fall.
        /// </summary>
        public static void Apply(Material material, Vector2 size, Vector2 offsetMeters,
            float topSoftness)
        {
            if (!material.HasProperty("_FlowMap"))
            {
                return; // Static fallback water: nothing to bend.
            }
            material.SetFloat("_TopSoftness", topSoftness);
            material.SetTexture("_FlowMap", FlowTexture());
            material.SetTextureScale("_FlowMap",
                new Vector2(size.x / SheetSize.x, size.y / SheetSize.y));
            material.SetTextureOffset("_FlowMap",
                new Vector2(offsetMeters.x / SheetSize.x, offsetMeters.y / SheetSize.y));
        }

        /// <summary>Points the basin's material at its flow map.</summary>
        public static void ApplyBasin(Material material)
        {
            if (material.HasProperty("_FlowMap"))
            {
                material.SetTexture("_FlowMap", BasinTexture());
                // Far gentler than the fall: the basin should stay calm.
                material.SetFloat("_FlowStrength", 0.05f);
            }
        }

        public static Color32[] BakeFlow()
        {
            var pixels = new Color32[FlowWidth * FlowHeight];
            for (int y = 0; y < FlowHeight; y++)
            {
                for (int x = 0; x < FlowWidth; x++)
                {
                    var p = new Vector2((x + 0.5f) / FlowWidth * SheetSize.x,
                                        (y + 0.5f) / FlowHeight * SheetSize.y);
                    // 0 at the lip, 1 at the basin.
                    float fall = 1f - p.y / SheetSize.y;

                    Vector2 velocity = Vector2.zero;
                    float foam = 0f;
                    float wake = 0f;
                    // Jitter the lookup so the ledges come out as broken
                    // rock edges, not clean ellipses.
                    float jx = 0.10f * (TileNoise(p.x / 4f, p.y / 4f, 32, 32, 151) - 0.5f);
                    float jy = 0.12f * (TileNoise(p.x / 4f, p.y / 4f, 40, 32, 157) - 0.5f);
                    foreach (var ledge in Ledges)
                    {
                        // Ledge space: the ledge is the unit circle.
                        float across = (p.x + jx - ledge.x) / ledge.z;
                        float down = (ledge.y - p.y - jy) / ledge.w;
                        float r2 = across * across + down * down;

                        // Uniform flow past a cylinder, minus the uniform
                        // part. The softened denominator keeps the core
                        // finite: water slides over the ledge, slowed.
                        float denom = (r2 + 0.6f) * (r2 + 0.6f);
                        velocity.x += -1.6f * down * across / denom;
                        velocity.y += 0.7f * (down * down - across * across) / denom;

                        // White water breaks along the ledge...
                        float crest = down + 0.2f - 0.4f * across * across;
                        float span = 1f - Smooth(0.2f, 1.2f, Mathf.Abs(across));
                        foam = Mathf.Max(foam, 0.6f * span
                            * Mathf.Exp(-crest * crest / (crest < 0f ? 0.5f : 5f)));

                        // ...and trails off in a widening wake below it.
                        if (down > 0f)
                        {
                            float width = 0.8f + 0.05f * down;
                            float inWake = Mathf.Exp(-across * across / (width * width))
                                * Mathf.Exp(-down / 7f);
                            wake = Mathf.Max(wake, inWake);
                            foam = Mathf.Max(foam, 0.42f * inWake * Smooth(0f, 1.5f, down));
                        }
                    }

                    velocity += CurlNoise(p) * (0.10f + 0.35f * fall + 0.55f * wake);

                    // Strands that part and gather on the way down, then
                    // splay where the water lands. Added on top of the
                    // ledge flow so both motions stay visible.
                    float u = p.x / SheetSize.x;
                    float side = StrandSideways(u, fall);
                    const float strandStep = 0.03f;
                    float gather = Mathf.Clamp01(
                        (StrandSideways(u - strandStep, fall) -
                         StrandSideways(u + strandStep, fall)) * 0.9f);
                    float impact = Smooth(0.8f, 1f, fall);
                    side = Mathf.Lerp(side, (u - 0.5f) * 1.6f, impact * 0.7f);
                    velocity.x += side * 0.28f;
                    foam = Mathf.Max(foam, Mathf.Max(gather * 0.7f * fall, impact * 0.55f));

                    // The banks hold the water in.
                    float bank = Mathf.Min(p.x, SheetSize.x - p.x);
                    velocity.x *= Smooth(0f, 0.25f, bank);

                    // Broken water: more white the further it has fallen.
                    foam = Mathf.Max(foam, 0.25f * fall * fall);

                    pixels[y * FlowWidth + x] = new Color32(
                        EncodeSigned(velocity.x), EncodeSigned(velocity.y),
                        Encode01(foam), 255);
                }
            }
            return pixels;
        }

        public static Color32[] BakeBasin()
        {
            var pixels = new Color32[BasinMapSize * BasinMapSize];
            for (int y = 0; y < BasinMapSize; y++)
            {
                for (int x = 0; x < BasinMapSize; x++)
                {
                    // The map covers the disc's bounding square; -1..1 here.
                    var unit = new Vector2((x + 0.5f) / BasinMapSize * 2f - 1f,
                                           (y + 0.5f) / BasinMapSize * 2f - 1f);
                    var p = new Vector2(unit.x * BasinSize.x * 0.5f, unit.y * BasinSize.y * 0.5f);

                    // Away from the nearest point of the landing line,
                    // slowing as it spreads.
                    var nearest = new Vector2(
                        Mathf.Clamp(p.x, -LandingHalfWidth, LandingHalfWidth), LandingZ);
                    Vector2 away = p - nearest;
                    float dist = away.magnitude;
                    Vector2 velocity = away / (dist + 0.08f) * (0.15f + 0.85f * Mathf.Exp(-dist / 0.6f));

                    // The rim turns the outflow sideways instead of letting
                    // it run into the stone.
                    float r = unit.magnitude;
                    if (r > 0.001f)
                    {
                        var normal = new Vector2(unit.x / BasinSize.x, unit.y / BasinSize.y);
                        normal = normal / normal.magnitude;
                        float outward = velocity.x * normal.x + velocity.y * normal.y;
                        velocity -= normal * (Mathf.Max(outward, 0f) * Smooth(0.55f, 1f, r));
                    }
                    velocity += CurlNoise(p + new Vector2(2f, 2f)) * 0.35f;

                    // Foam piles up along the landing line, with loose
                    // patches carried a little way out.
                    float patches = TileNoise(p.x / 4f + 0.5f, p.y / 4f + 0.5f, 24, 24, 163);
                    float foam = Mathf.Exp(-dist * dist / 0.02f)
                        + 0.55f * patches * Mathf.Exp(-dist / 0.3f);
                    // Extra foam piled at the foot of the fall, matching
                    // the strand turbulence on the sheets above.
                    foam = Mathf.Max(foam, Mathf.Exp(-dist / 0.32f));

                    pixels[y * BasinMapSize + x] = new Color32(
                        EncodeSigned(velocity.x), EncodeSigned(velocity.y),
                        Encode01(foam), Encode01(dist / RippleRange));
                }
            }
            return pixels;
        }

        public static Color32[] BakeNoise()
        {
            var broad = new float[NoiseSize * NoiseSize];
            var fine = new float[NoiseSize * NoiseSize];
            for (int y = 0; y < NoiseSize; y++)
            {
                for (int x = 0; x < NoiseSize; x++)
                {
                    float u = (x + 0.5f) / NoiseSize;
                    float v = (y + 0.5f) / NoiseSize;
                    int i = y * NoiseSize + x;
                    broad[i] = 0.74f * TileNoise(u, v, 16, 16, 101)
                             + 0.18f * TileNoise(u, v, 32, 32, 103)
                             + 0.08f * TileNoise(u, v, 64, 64, 107);
                    // Ridges read as threads of water rather than blobs.
                    float ridge = 1f - Mathf.Abs(2f * TileNoise(u, v, 16, 16, 109) - 1f);
                    fine[i] = 0.55f * ridge * ridge
                            + 0.30f * TileNoise(u, v, 32, 32, 113)
                            + 0.15f * TileNoise(u, v, 64, 64, 127);
                }
            }
            Stretch(broad);
            Stretch(fine);

            var pixels = new Color32[NoiseSize * NoiseSize];
            for (int y = 0; y < NoiseSize; y++)
            {
                for (int x = 0; x < NoiseSize; x++)
                {
                    float u = (x + 0.5f) / NoiseSize;
                    float v = (y + 0.5f) / NoiseSize;
                    int i = y * NoiseSize + x;
                    float lace = TileNoise(u, v, 64, 64, 71);
                    pixels[i] = new Color32(Encode01(broad[i]), Encode01(fine[i]),
                                            Encode01(lace), 255);
                }
            }
            return pixels;
        }

        /// <summary>Sideways push that gathers the fall into strands, about -1 to 1.</summary>
        private static float StrandSideways(float u, float fall)
        {
            float n = 0.65f * TileNoise((u * 4f + 1f) / 64f, (fall * 3f) / 64f, 64, 64, 73) +
                      0.35f * TileNoise((u * 9f + 1f) / 64f, (fall * 7f) / 64f, 64, 64, 83);
            return (n - 0.5f) * 2f * Mathf.Lerp(0.4f, 1.2f, fall);
        }

        /// <summary>Curl of a smooth noise field: swirls with no sources or sinks.</summary>
        private static Vector2 CurlNoise(Vector2 p)
        {
            const float e = 0.02f;
            float dx = Stream(p.x + e, p.y) - Stream(p.x - e, p.y);
            float dy = Stream(p.x, p.y + e) - Stream(p.x, p.y - e);
            return new Vector2(dy, -dx) / (2f * e) * 0.22f;
        }

        private static float Stream(float x, float y)
        {
            // Taller than wide: the fall stretches its own eddies.
            return TileNoise(x / 4f, y / 4f, 12, 7, 131)
                 + 0.45f * TileNoise(x / 4f, y / 4f, 25, 15, 137);
        }

        /// <summary>Smooth value noise over [0,1)^2 that tiles, in [0, 1].</summary>
        private static float TileNoise(float u, float v, int cellsX, int cellsY, int seed)
        {
            float fx = u * cellsX;
            float fy = v * cellsY;
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            float tx = Smooth(0f, 1f, fx - x0);
            float ty = Smooth(0f, 1f, fy - y0);
            int x1 = Wrap(x0 + 1, cellsX);
            int y1 = Wrap(y0 + 1, cellsY);
            x0 = Wrap(x0, cellsX);
            y0 = Wrap(y0, cellsY);
            return Mathf.Lerp(
                Mathf.Lerp(Hash01(x0, y0, seed), Hash01(x1, y0, seed), tx),
                Mathf.Lerp(Hash01(x0, y1, seed), Hash01(x1, y1, seed), tx), ty);
        }

        private static int Wrap(int i, int period)
        {
            int m = i % period;
            return m < 0 ? m + period : m;
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFF) / 65535f;
            }
        }

        private static float Smooth(float from, float to, float x)
        {
            float t = Mathf.Clamp01((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Rescales to the full 0..1 range so 8 bits aren't wasted.</summary>
        private static void Stretch(float[] values)
        {
            float min = float.MaxValue;
            float max = float.MinValue;
            foreach (float v in values)
            {
                min = Mathf.Min(min, v);
                max = Mathf.Max(max, v);
            }
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = (values[i] - min) / (max - min);
            }
        }

        // 128 is exactly zero, so still water doesn't creep (0.5 has no
        // 8-bit value). Matches DecodeFlow in AnimatedWater.shader.
        private static byte EncodeSigned(float v)
        {
            return (byte)(128 + Mathf.RoundToInt(Mathf.Clamp(v, -1f, 1f) * 127f));
        }

        private static byte Encode01(float v)
        {
            return (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
        }

        private static Texture2D Save(string name, Color32[] pixels, int width, int height,
            TextureWrapMode wrap)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, true, true)
            {
                name = name,
                wrapMode = wrap,
                filterMode = FilterMode.Bilinear
            };
            tex.SetPixels32(pixels);
            tex.Apply();

            System.IO.Directory.CreateDirectory(AssetDir);
            string path = $"{AssetDir}/{name}.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(tex, path);
            return tex;
        }
    }
}
