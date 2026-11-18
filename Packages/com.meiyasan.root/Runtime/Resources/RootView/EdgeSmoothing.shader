// Edges smoothed after the picture is made (FXAA, after Lottes): the Scene view has no
// anti-aliasing of its own — URP switches it off for that camera — and multisampling does not
// suit the detector's cut faces, whose images are made one sample to a pixel. This works on the
// finished colours alone, so it cannot disturb what the cuts decided.
Shader "Hidden/RootView/EdgeSmoothing"
{
    Properties { _MainTex ("Picture", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off
        Pass
        {
            Name "EdgeSmoothing"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            float3 At(float2 uv) { return SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).rgb; }
            float Luma(float3 c) { return dot(c, float3(0.299, 0.587, 0.114)); }

            half4 Frag(Varyings input) : SV_Target
            {
                const float reduceMul = 1.0 / 8.0, reduceMin = 1.0 / 128.0, spanMax = 8.0;
                float2 px = _MainTex_TexelSize.xy, uv = input.uv;
                float4 centre = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0);
                float nw = Luma(At(uv + float2(-1, -1) * px)), ne = Luma(At(uv + float2(1, -1) * px));
                float sw = Luma(At(uv + float2(-1, 1) * px)), se = Luma(At(uv + float2(1, 1) * px));
                float m = Luma(centre.rgb);
                float lumaMin = min(m, min(min(nw, ne), min(sw, se)));
                float lumaMax = max(m, max(max(nw, ne), max(sw, se)));
                float2 dir = float2(-((nw + ne) - (sw + se)), (nw + sw) - (ne + se));
                float reduce = max((nw + ne + sw + se) * 0.25 * reduceMul, reduceMin);
                float rcpMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + reduce);
                dir = clamp(dir * rcpMin, -spanMax, spanMax) * px;
                float3 a = 0.5 * (At(uv + dir * (1.0 / 3.0 - 0.5)) + At(uv + dir * (2.0 / 3.0 - 0.5)));
                float3 b = a * 0.5 + 0.25 * (At(uv - dir * 0.5) + At(uv + dir * 0.5));
                float lb = Luma(b);
                return half4((lb < lumaMin || lb > lumaMax) ? a : b, centre.a);
            }
            ENDHLSL
        }
    }
}
