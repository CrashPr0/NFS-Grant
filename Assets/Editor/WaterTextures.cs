using System.IO;
using UnityEditor;
using UnityEngine;

namespace NSFGrant.EditorTools
{
    /// <summary>
    /// Bakes the textures behind the hub waterfall's turbulence
    /// (NSFGrant/AnimatedWater): one tiling noise, and a flow map each for the
    /// falling sheets and the basin. Baked on the CPU and deterministic, so
    /// every participant sees the same water, and cheaper on the headset than
    /// the per-pixel procedural noise they replace.
    /// </summary>
    public static class WaterTextures
    {
        /// <summary>Footprint of the basin's water disc, in metres (x, z).</summary>
        public const float PoolWidth = 3.1f;
        public const float PoolDepth = 2.1f;

        // Noise cells per tile; NoiseCells in AnimatedWater.shader.
        private const int NoiseCells = 16;

        // Foot of the fall relative to the pool's center: the front water
        // sheet stands at this z and is this wide either side of x = 0.
        private const float FallZ = -0.56f;
        private const float FallHalfWidth = 0.75f;

        private static Texture2D _noise, _sheetFlow, _poolFlow;

        /// <summary>Drops cached assets; call at the start of every scene build.</summary>
        public static void Reset()
        {
            _noise = _sheetFlow = _poolFlow = null;
        }

        /// <summary>r: streaks, g: finer streaks, b: foam lace. Tiles both ways.</summary>
        public static Texture2D Noise()
        {
            if (_noise == null)
            {
                _noise = Save("DiscoveryHallWaterNoise", 256, 256, TextureWrapMode.Repeat, NoisePixel);
            }
            return _noise;
        }

        /// <summary>Falling sheet: strands that part and gather on the way down, churning at the foot.</summary>
        public static Texture2D SheetFlow()
        {
            if (_sheetFlow == null)
            {
                _sheetFlow = Save("DiscoveryHallWaterFlowSheet", 64, 128, TextureWrapMode.Clamp, SheetPixel);
            }
            return _sheetFlow;
        }

        /// <summary>Basin: water pushed outward from the foot of the fall, foaming there.</summary>
        public static Texture2D PoolFlow()
        {
            if (_poolFlow == null)
            {
                _poolFlow = Save("DiscoveryHallWaterFlowPool", 128, 128, TextureWrapMode.Clamp, PoolPixel);
            }
            return _poolFlow;
        }

        internal static Color NoisePixel(float u, float v)
        {
            const int fine = NoiseCells * 2 + 2;
            const int lace = NoiseCells * 4;
            return new Color(
                DiscoveryHallBuilder.PeriodicNoise(u * NoiseCells, v * NoiseCells, NoiseCells, NoiseCells, 61),
                DiscoveryHallBuilder.PeriodicNoise(u * fine, v * fine, fine, fine, 67),
                DiscoveryHallBuilder.PeriodicNoise(u * lace, v * lace, lace, lace, 71),
                1f);
        }

        internal static Color SheetPixel(float u, float v)
        {
            float fall = 1f - v;
            float side = Sideways(u, fall);
            // Where neighbors push toward each other, strands meet and break.
            const float step = 0.03f;
            float gather = Mathf.Clamp01((Sideways(u - step, fall) - Sideways(u + step, fall)) * 0.9f);
            float impact = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 1f, fall));
            float faster = DiscoveryHallBuilder.PeriodicNoise(u * 6f, fall * 3f, 64, 64, 79) - 0.5f;

            // Splayed outward by the water landing underneath it.
            side = Mathf.Lerp(side, (u - 0.5f) * 1.6f, impact * 0.7f);
            return Flow(side, faster * 0.8f, Mathf.Max(gather * 0.7f * fall, impact), 0f);
        }

        /// <summary>Sideways push in the sheet, about -1 to 1, growing down the fall.</summary>
        private static float Sideways(float u, float fall)
        {
            // + 1: noise cells must stay positive for u slightly below 0.
            float n = 0.65f * DiscoveryHallBuilder.PeriodicNoise(u * 4f + 1f, fall * 3f, 64, 64, 73) +
                      0.35f * DiscoveryHallBuilder.PeriodicNoise(u * 9f + 1f, fall * 7f, 64, 64, 83);
            return (n - 0.5f) * 2f * Mathf.Lerp(0.4f, 1.2f, fall);
        }

        internal static Color PoolPixel(float u, float v)
        {
            var p = new Vector2((u - 0.5f) * PoolWidth, (v - 0.5f) * PoolDepth - FallZ);
            var away = new Vector2(p.x - Mathf.Clamp(p.x, -FallHalfWidth, FallHalfWidth), p.y);
            float distance = Mathf.Sqrt(away.x * away.x + away.y * away.y);
            // Eases to zero on the impact line instead of flipping across it.
            Vector2 push = away / (distance + 0.12f) * Mathf.Exp(-distance / 1.1f);

            float swirlX = DiscoveryHallBuilder.PeriodicNoise(u * 5f, v * 4f, 64, 64, 89) - 0.5f;
            float swirlY = DiscoveryHallBuilder.PeriodicNoise(u * 5f, v * 4f, 64, 64, 97) - 0.5f;
            float foam = Mathf.Exp(-distance / 0.32f);
            return Flow(push.x + swirlX * 0.6f, push.y + swirlY * 0.6f, foam, distance / 2f);
        }

        /// <summary>Packs a push (each axis -1 to 1) and two 0-1 masks into a flow map texel.</summary>
        private static Color Flow(float x, float y, float churn, float distance)
        {
            return new Color(Mathf.Clamp01(x * 0.5f + 0.5f), Mathf.Clamp01(y * 0.5f + 0.5f),
                             Mathf.Clamp01(churn), Mathf.Clamp01(distance));
        }

        private static Texture2D Save(string name, int width, int height, TextureWrapMode wrap,
            System.Func<float, float, Color> pixel)
        {
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = pixel((x + 0.5f) / width, (y + 0.5f) / height);
                }
            }
            // Linear: these are directions and masks, not colors.
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, true)
            {
                name = name,
                wrapMode = wrap,
                filterMode = FilterMode.Trilinear
            };
            texture.SetPixels(pixels);
            texture.Apply();

            Directory.CreateDirectory("Assets/StudyContent");
            string path = $"Assets/StudyContent/{name}.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(texture, path);
            return texture;
        }
    }
}
