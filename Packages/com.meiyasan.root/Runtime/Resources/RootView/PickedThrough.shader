// A picked part, where something is in front of it.
//
// Picking a part tints it — but a part inside the detector, or behind another, is not on screen to
// be tinted, and picking it by its name then shows nothing at all. This pass draws the part's shape
// wherever it is HIDDEN (the depth test passes only behind what is already drawn), as a flat
// translucent tint over whatever covers it: the part comes to the front without anything being
// moved or removed. Where the part is in plain view this draws nothing, and its ordinary highlight
// is what is seen.
//
// It is added as a second material on the renderers of what is picked, and taken off again.
Shader "RootView/PickedThrough"
{
    Properties
    {
        _Tint ("Tint", Color) = (1.0, 0.86, 0.35, 0.42)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+50" }

        Pass
        {
            Name "Through"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            Cull Back
            // Once per pixel: a part is many solids behind one another, and each would add its tint.
            Stencil
            {
                Ref 64
                ReadMask 64
                WriteMask 64
                Comp NotEqual
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ RV_SECTION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Cutaway.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
            #if defined(RV_SECTION)
                // What a cut has removed is not there to show through anything.
                if (RVRemoved(input.positionWS)) discard;
            #endif
                return _Tint;
            }
            ENDHLSL
        }
    }
}
