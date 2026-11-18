// The figure beside the detector, for scale: a plain lit solid. While the detector is drawn as glass
// — which writes no depth, so that the grid and the event show through it — a figure standing behind
// the detector would show through it too, as if it stood in front. Where it lies behind the glass's
// nearest surface (the image DetectorView draws before each camera) it is not drawn: a person behind
// the detector is behind it. With the detector solid, depth hides it as it hides anything.
Shader "RootView/Figure"
{
    Properties
    {
        _BaseColor ("Colour", Color) = (0.86, 0.84, 0.8, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Cutaway.hlsl"

        float4 _RVGlass;
        TEXTURE2D(_RVGlassNearest);

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            return output;
        }

        // Behind the glass's nearest surface at this pixel: not drawn.
        void BehindGlass(float3 positionWS)
        {
            if (_RVGlass.x < 0.5) return;
            float nearest = LOAD_TEXTURE2D(_RVGlassNearest, RVInsidePixel(positionWS)).r;
            float mine = dot(positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz);
            if (mine > nearest + 4e-6 * abs(nearest) + 5e-4) discard;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input) : SV_Target
            {
                BehindGlass(input.positionWS);
                float3 normal = normalize(input.normalWS);
                Light sun = GetMainLight();
                float3 toViewer = unity_OrthoParams.w > 0.5 ? -UNITY_MATRIX_V[2].xyz : normalize(GetCameraPositionWS() - input.positionWS);
                // The scene's main light, and a light from the viewer so that no side is black.
                float lit = 0.38 + 0.42 * saturate(dot(normal, sun.direction)) + 0.26 * saturate(dot(normal, toViewer));
                return half4(_BaseColor.rgb * lit, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDepth
            half4 FragDepth(Varyings input) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragNormals
            half4 FragNormals(Varyings input) : SV_Target { return half4(normalize(input.normalWS), 0); }
            ENDHLSL
        }
    }
}
