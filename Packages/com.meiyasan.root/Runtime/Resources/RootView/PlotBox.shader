// A histogram as a thing in the scene: the bars of a LEGO, the sheet of a SURF, the boxes of a TH3
// (PlotObject). Each vertex carries its colour — one colour, or the palette by content (LEGO2,
// SURF2, BOX2) — and a normal, lit as the solid detector is: a key light from the viewer's side,
// flat faces told apart. Drawn in the detector's frame it obeys the detector's cuts, so a histogram
// of hit positions is opened with the detector it lies in; beside the detector, nothing cuts it.
Shader "RootView/PlotBox"
{
    Properties
    {
        _RVPlotCut ("Cut with the detector", Float) = 0
        _RVPlotOpacity ("Opacity", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry+10" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Cutaway.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _RVPlotCut;
            float _RVPlotOpacity;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            half4 color : COLOR;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            half4 color : COLOR;
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.color = input.color;
            return output;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            if (_RVPlotCut > 0.5 && RVRemoved(input.positionWS)) discard;
            float3 n = normalize(input.normalWS);
            float3 toEye = normalize(_WorldSpaceCameraPos - input.positionWS);
            // The viewer's light and a key from above and to the side, as the detector's own shading.
            float3 key = normalize(float3(0.4, 0.8, -0.3));
            float light = 0.45 + 0.35 * saturate(dot(n, toEye)) + 0.3 * saturate(dot(n, key));
            return half4(input.color.rgb * light, input.color.a * _RVPlotOpacity);
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
    }
}
