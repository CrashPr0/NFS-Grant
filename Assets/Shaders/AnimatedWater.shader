// GPU-animated translucent water for the hub waterfall and basin. Driven
// entirely by the built-in _Time uniform, so it animates with zero CPU /
// script cost - the right tool for an attention study that must hold 72+
// Hz on Quest and run in WebGL. Pipeline-independent CG pass, matching
// NSFGrant/TextOccluded and NSFGrant/UnlitTransparentColor.
//
// Two modes (uniform branch, so only one path runs per material):
//   _Streaks = 1  falling sheet: vertically stretched noise scrolling along
//                 _ScrollSpeed, gathered into strands by the flow map, white
//                 water at the lip, where strands meet and at the impact
//                 zone, ragged soft side edges.
//   _Streaks = 0  pool: water pushed outward from the foot of the fall, with
//                 fading rings and foam there, view-angle (Fresnel) sheen
//                 and small sparkles.
//
// Turbulence comes from two textures baked by WaterTextures.cs, three
// fetches per pixel in all (it used to hash procedural noise per pixel):
//   _NoiseTex  tiling noise: r streaks, g finer streaks, b foam lace.
//   _FlowMap   rg which way the water is pushed (0.5 = not at all),
//              b how much it churns, a distance from the fall (pool only).
//
// Pattern motion: the texture moves ALONG _ScrollSpeed (sample = uv -
// scroll * t). The previous version added scroll*t to the sample point,
// which moved the bands the opposite way - the "downward" sheets flowed up.
//
// Precision: the scroll offset is wrapped by a whole number of noise tiles,
// so sample coordinates stay small no matter how long a session runs (no
// drift/stepping on Quest's GPUs).
//
// Used for the namesake "waterfall" feature only; content panels stay
// static so motion does not confound the gaze/attention measures.
Shader "NSFGrant/AnimatedWater"
{
    Properties
    {
        _Color ("Color", Color) = (0.5, 0.75, 0.95, 0.5)
        _FoamColor ("Foam/Highlight Color", Color) = (1, 1, 1, 1)
        _ScrollSpeed ("Scroll Speed (xy, UV/s)", Vector) = (0, -0.6, 0, 0)
        _WaveScale ("Pattern Scale", Float) = 9
        _WaveSpeed ("Turbulence Speed", Float) = 2.2
        [NoScaleOffset] _NoiseTex ("Noise (WaterTextures)", 2D) = "gray" {}
        [NoScaleOffset] _FlowMap ("Flow Map (WaterTextures)", 2D) = "gray" {}
        _FlowStrength ("Flow Strength (cells)", Float) = 1.4
        _PoolRect ("Pool Center xz, Size xz (world)", Vector) = (0, 0, 1, 1)
        _FoamStrength ("Foam Strength", Range(0, 1)) = 0.35
        _Streaks ("Falling Sheet (1) / Still Pool (0)", Range(0, 1)) = 1
        _EdgeSoftness ("Sheet Side Edge Softness", Range(0.01, 0.5)) = 0.14
        _Seed ("Pattern Seed", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            fixed4 _Color;
            fixed4 _FoamColor;
            float4 _ScrollSpeed;
            float _WaveScale;
            float _WaveSpeed;
            float _FoamStrength;
            float _Streaks;
            float _EdgeSoftness;
            float _Seed;
            sampler2D _NoiseTex;
            sampler2D _FlowMap;
            float _FlowStrength;
            float4 _PoolRect;

            // Noise cells per tile of _NoiseTex (WaterTextures.NoiseCells).
            static const float NoiseCells = 16.0;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 viewDir : TEXCOORD2;
                UNITY_FOG_COORDS(3)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                // The pool's flow map is laid out in world space, so it lines
                // up with the fall whatever the mesh's own UVs are.
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.uv = _Streaks > 0.5
                    ? v.uv
                    : (worldPos.xz - _PoolRect.xy) / _PoolRect.zw + 0.5;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.viewDir = WorldSpaceViewDir(v.vertex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            // Offset (in cells) for a pattern moving along `velocityCells`,
            // wrapped to one noise tile so it never grows large.
            float2 ScrollOffset(float2 velocityCells, float t)
            {
                return NoiseCells * frac(velocityCells * t / NoiseCells);
            }

            // Noise at `p` (in cells), carried along `push` (in cells). The
            // standard two-phase flow map: each copy is pushed for one cycle
            // and snaps back while the other one covers for it.
            float3 FlowNoise(float2 p, float2 push, float t)
            {
                float phase = frac(t);
                float2 seed = float2(0.173, 0.317) * _Seed;
                float3 a = tex2D(_NoiseTex, (p - push * (phase - 0.5)) / NoiseCells + seed).rgb;
                float3 b = tex2D(_NoiseTex, (p - push * (frac(phase + 0.5) - 0.5)) / NoiseCells
                                            + seed + float2(0.37, 0.61)).rgb;
                float w = abs(1.0 - 2.0 * phase);
                // Averaging two noises flattens them; undo that, or the water
                // visibly pulses once per cycle.
                return saturate(0.5 + (lerp(a, b, w) - 0.5) / sqrt(w * w + (1.0 - w) * (1.0 - w)));
            }

            fixed4 FallingSheet(v2f i, float t)
            {
                float2 uv = i.uv;
                float3 flowMap = tex2D(_FlowMap, uv).rgb;
                float2 flow = (flowMap.rg * 2.0 - 1.0) * _FlowStrength;
                float churn = flowMap.b;

                // Streaks: narrow across, long down the fall. The constant
                // part of the push bends them into strands, the moving part
                // (FlowNoise) keeps the strands working against each other.
                float2 cellScale = float2(_WaveScale * 1.6, _WaveScale * 0.35);
                float2 p = uv * cellScale - flow;
                p -= ScrollOffset(_ScrollSpeed.xy * cellScale, t);
                float3 n = FlowNoise(p, flow, t * _WaveSpeed * 0.25);

                float streak = saturate(n.r * 0.65 + n.g * 0.45 - 0.05);

                // White water: crest highlights, the lip at the top of the
                // fall, and wherever the flow map churns (meeting strands,
                // and the froth where it hits the basin).
                float crest = smoothstep(0.62, 0.9, streak);
                float lip = 1.0 - smoothstep(0.0, 0.07, 1.0 - uv.y);
                float lace = smoothstep(0.25, 0.75, n.b * 0.6 + n.g * 0.4);
                float froth = lip * 0.7 * (0.45 + 0.55 * n.g) + churn * (0.25 + 0.75 * lace);
                float foam = saturate(crest * _FoamStrength + froth * _FoamStrength * 1.6);

                fixed3 body = _Color.rgb * lerp(0.8, 1.2, streak);
                fixed3 rgb = lerp(body, _FoamColor.rgb, foam);

                float alpha = _Color.a * (0.6 + 0.6 * streak);
                alpha = max(alpha, foam * _FoamColor.a * 0.85);

                // Ragged, soft side edges instead of a hard quad outline.
                float edge = min(uv.x, 1.0 - uv.x) + (n.r - 0.5) * 0.07;
                alpha *= smoothstep(0.0, _EdgeSoftness, edge);
                return fixed4(rgb, saturate(alpha));
            }

            fixed4 StillPool(v2f i, float t)
            {
                float2 uv = i.uv;
                float4 flowMap = tex2D(_FlowMap, uv);
                float2 flow = (flowMap.rg * 2.0 - 1.0) * _FlowStrength;
                float churn = flowMap.b;
                float away = flowMap.a;

                float2 cellScale = float2(_WaveScale, _WaveScale);
                float2 p = uv * cellScale - ScrollOffset(_ScrollSpeed.xy * cellScale, t);
                float3 n = FlowNoise(p, flow, t * _WaveSpeed * 0.3);
                float shimmer = n.r * 0.55 + n.g * 0.45;

                // Rings spreading from the foot of the fall and dying out;
                // the noise bends them so they don't read as drawn circles.
                float ring = sin((away * 7.0 + n.r * 0.35) * 6.2832 - t * _WaveSpeed * 2.4);
                float ringFade = (1.0 - away) * (1.0 - away);
                shimmer = saturate(shimmer + ring * ringFade * 0.4);

                // Brighter, more opaque at grazing angles, like real water.
                float3 normal = normalize(i.worldNormal);
                float3 v = normalize(i.viewDir);
                float fresnel = pow(1.0 - saturate(abs(dot(normal, v))), 3.0);

                fixed3 rgb = _Color.rgb * lerp(0.7, 1.25, shimmer);
                rgb = lerp(rgb, _FoamColor.rgb, fresnel * 0.45);

                // Small glints where the finest noise peaks on a crest.
                float sparkle = smoothstep(0.62, 0.85, n.b * (0.35 + 0.65 * shimmer));
                rgb = lerp(rgb, _FoamColor.rgb, sparkle * _FoamStrength);

                // Foam where the fall lands, breaking into lace as it drifts.
                float foam = churn * smoothstep(0.65 - 0.6 * churn, 0.95 - 0.35 * churn, n.b * 0.6 + n.g * 0.4);
                rgb = lerp(rgb, _FoamColor.rgb, foam * 0.8);

                float alpha = saturate(_Color.a * (0.8 + 0.2 * shimmer) + fresnel * 0.3);
                return fixed4(rgb, max(alpha, foam * 0.85));
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float t = _Time.y;
                fixed4 col;
                UNITY_BRANCH
                if (_Streaks > 0.5)
                {
                    col = FallingSheet(i, t);
                }
                else
                {
                    col = StillPool(i, t);
                }
                // Match the scene's linear fog so the water recedes with
                // everything else when seen from the far rooms.
                UNITY_APPLY_FOG(i.fogCoord, col);
                return col;
            }
            ENDCG
        }
    }
}
