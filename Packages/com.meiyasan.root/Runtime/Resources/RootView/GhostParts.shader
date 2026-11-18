// Where each subsystem of what the cuts removed lies on screen: what the outline of each subsystem
// inside the removed part is found from (GhostOutline.shader). Every removed fragment writes its
// subsystem's number (from 1) into the channel the renderer gave that subsystem — four images of
// four channels — keeping the largest number where two of one channel meet. Every fragment, not
// only the nearest: a subsystem deep inside, behind others that were removed, still marks where it is.
Shader "Hidden/RootView/GhostParts"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "GhostParts"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend 0 One One
            Blend 1 One One
            Blend 2 One One
            Blend 3 One One
            BlendOp Max

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Cutaway.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 part : TEXCOORD2; // x: subsystem, from 1; y: its channel
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                nointerpolation float2 part : TEXCOORD1;
            };
            struct Images
            {
                float4 a : SV_Target0;
                float4 b : SV_Target1;
                float4 c : SV_Target2;
                float4 d : SV_Target3;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = mul(_RVInsideViewProjection, float4(output.positionWS, 1));
                output.part = input.part;
                return output;
            }

            Images Frag(Varyings input)
            {
                if (input.part.x < 0.5 || !RVRemoved(input.positionWS)) discard;
                uint channel = (uint)(input.part.y + 0.5);
                uint k = channel & 3u;
                float4 mark = float4(k == 0u, k == 1u, k == 2u, k == 3u) * input.part.x;
                uint image = channel >> 2;
                Images output;
                output.a = image == 0u ? mark : 0;
                output.b = image == 1u ? mark : 0;
                output.c = image == 2u ? mark : 0;
                output.d = image == 3u ? mark : 0;
                return output;
            }
            ENDHLSL
        }
    }
}
