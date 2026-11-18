// A magnetic field as a faint volume: the eye ray through each pixel is walked across the box the
// field is in, and at each step the field's strength there adds a little colour (through the
// palette) and a little opacity (more where it is stronger). The walk ends at whatever of the scene
// is in front, so the detector hides the field behind it and a cut shows the field inside.
//
// The field is read in the DETECTOR's frame (cm), reached through _RVFieldWorldToDetector: a map
// symmetric about the axis from an (r, z) picture with one texel per grid point, any other field
// from a box of samples.
Shader "RootView/FieldVolume"
{
    Properties
    {
        [HideInInspector] _RVFieldMap ("Field (r, z)", 2D) = "black" {}
        [HideInInspector] _RVFieldMap3D ("Field (x, y, z)", 3D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" }
        Pass
        {
            Name "Field"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            // The box's far faces, always: the walk works out for itself what is in front.
            Cull Front
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ RV_FIELD_3D
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #include "Field.hlsl"

            #define RV_FIELD_STEPS 56

            struct Attributes { float4 positionOS : POSITION; };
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
                bool orthographic = unity_OrthoParams.w > 0.5;
                float3 forward = normalize(mul((float3x3)UNITY_MATRIX_I_V, float3(0, 0, -1)));
                float3 dirWS = orthographic ? forward : normalize(input.positionWS - _WorldSpaceCameraPos);
                // t is measured from the eye; without perspective, from the eye's plane.
                float3 originWS = orthographic ? input.positionWS - forward * dot(input.positionWS - _WorldSpaceCameraPos, forward) : _WorldSpaceCameraPos;

                float3 o = mul(_RVFieldWorldToDetector, float4(originWS, 1)).xyz;
                float3 d = mul((float3x3)_RVFieldWorldToDetector, dirWS); // cm per world unit along the ray
                // Where the ray is inside the box.
                float3 inverse = 1.0 / (abs(d) > 1e-9 ? d : 1e-9);
                float3 t0 = (_RVFieldBoxMin.xyz - o) * inverse, t1 = (_RVFieldBoxMax.xyz - o) * inverse;
                float3 nearer = min(t0, t1), farther = max(t0, t1);
                float enter = max(max(nearer.x, nearer.y), nearer.z), leave = min(min(farther.x, farther.y), farther.z);

                // No further than what is drawn in front.
                float2 screenUV = input.positionCS.xy / _ScaledScreenParams.xy;
                float raw = SampleSceneDepth(screenUV);
                float sceneT;
                if (orthographic)
                {
                #if UNITY_REVERSED_Z
                    raw = 1.0 - raw;
                #endif
                    sceneT = lerp(_ProjectionParams.y, _ProjectionParams.z, raw);
                    enter = max(enter, _ProjectionParams.y);
                }
                else
                {
                    sceneT = LinearEyeDepth(raw, _ZBufferParams) / max(dot(dirWS, forward), 1e-4);
                    enter = max(enter, _ProjectionParams.y);
                }
                leave = min(leave, sceneT);
                if (leave <= enter) discard;

                float stepLength = (leave - enter) / RV_FIELD_STEPS; // world units: metres
                // Each pixel starts a different fraction of a step in, which turns bands into fine grain.
                float start = InterleavedGradientNoise(input.positionCS.xy, 0);
                float3 colour = 0;
                float through = 1; // how much of what is behind still shows
                for (int i = 0; i < RV_FIELD_STEPS; i++)
                {
                    float t = enter + (i + start) * stepLength;
                    float level = saturate(Strength(o + d * t) / max(_RVFieldLook.z, 1e-9));
                    if (level < _RVFieldLook.y) continue;
                    // Denser where stronger; an opacity of 1 hides what is 2 m behind full field.
                    float density = _RVFieldLook.x * 1.5 * level * sqrt(level);
                    float covers = 1.0 - exp(-density * stepLength);
                    colour += through * covers * SAMPLE_TEXTURE2D_LOD(_RVPalette, sampler_linear_clamp, float2(level, 0.5), 0).rgb;
                    through *= 1.0 - covers;
                }
                return half4(colour, 1.0 - through);
            }
            ENDHLSL
        }
    }
}
