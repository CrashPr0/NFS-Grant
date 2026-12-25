// Baked ambient occlusion for the hall's architecture: soft dark gradients
// where floor, walls and ceilings meet and around the feet and backs of the
// exhibit panels, multiplied into whatever is already drawn there. The
// gradients are modelled once per scene build as a few dozen quads lying on
// those surfaces (Assets/Editor/CornerOcclusion.cs), so this needs no
// screen-space pass, no depth texture and no lightmap - the same idea as
// NSFGrant/ContactShadow, for edges instead of round footprints.
//   TEXCOORD0.xy  distance from the occluding edge, 0 at it, 1 = clear. Both
//                 axes run at outside corners, so length() rounds them.
//   TEXCOORD0.z   strength at the edge.
//   TEXCOORD0.w   0: steep at the edge (surfaces that touch, where the
//                 crease hides the peak). 1: flat-topped (patches in the open,
//                 where a peak would show as a line).
// Stereo-instancing macros and GPU instancing like the other NSFGrant
// shaders; fades out with the scene fog.
Shader "NSFGrant/CornerOcclusion"
{
    Properties
    {
        _Color ("Occluded Color", Color) = (0.3, 0.31, 0.35, 1)
        _Strength ("Overall Strength", Range(0, 1)) = 1
    }
    SubShader
    {
        // After opaque geometry, before other transparents (text, water).
        // Cull Off: every quad lies against an opaque surface, so its back is
        // never on screen, and the mesh needn't care which way quads wind.
        Tags { "Queue"="Transparent-100" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend DstColor Zero
        ZWrite Off
        Cull Off
        Offset -1, -1

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Strength;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 edge : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 edge : TEXCOORD0;
                UNITY_FOG_COORDS(1)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.edge = v.edge;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float a = saturate(1.0 - length(i.edge.xy));
                // a^2, or smoothstep(a) for the flat-topped patches.
                a = a * a * (1.0 + i.edge.w * (2.0 - 2.0 * a));
                fixed4 col = fixed4(lerp(float3(1, 1, 1), _Color.rgb, a * i.edge.z * _Strength), 1.0);
                UNITY_APPLY_FOG_COLOR(i.fogCoord, col, fixed4(1, 1, 1, 1));
                return col;
            }
            ENDCG
        }
    }
}
