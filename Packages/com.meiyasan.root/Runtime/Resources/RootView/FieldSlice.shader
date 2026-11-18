// A magnetic field as isolines: on a flat slice through the field's axis, a line wherever the
// field's strength passes a round value — every so many tesla — in the palette's colour for that
// value, over a faint wash of the same colours. By default the slice turns about the axis to face
// whoever looks, which puts it on the faces a section through the axis cuts.
//
// The slice has no mesh of its own to speak of: four corners that the vertex shader places in the
// DETECTOR's frame, from the box the field is in and from where the eye is.
Shader "RootView/FieldSlice"
{
    Properties
    {
        [HideInInspector] _RVFieldMap ("Field (r, z)", 2D) = "black" {}
        [HideInInspector] _RVFieldMap3D ("Field (x, y, z)", 3D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+12" }

        HLSLINCLUDE
        #pragma multi_compile_local _ RV_FIELD_3D
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Field.hlsl"

        float4x4 _RVFieldDetectorToWorld;
        float4 _RVFieldIso;   // x: tesla between lines   y: a line's width, pixels   z: how strong the wash is   w: opacity where the detector is in front
        float4 _RVFieldSlice; // x: 0 facing the viewer, 1 the horizontal plane (x, z), 2 the vertical one (y, z), 3 the section's cut faces
        // The section, as DetectorView sets it for the camera drawing (Cutaway.hlsl says what each number is):
        // the cut faces are the wedge's two edges, half-planes through its axis.
        float4 _RVSection;
        float4 _RVSectionOrigin;

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 corner : TEXCOORD0; // x: -1 or +1 across the axis; y: 0 or 1 along it
            float2 face : TEXCOORD1;   // x: 0 the first quad, 1 the second (used only on the cut faces)
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionDS : TEXCOORD0; // detector frame, cm
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            float3 low = _RVFieldBoxMin.xyz, high = _RVFieldBoxMax.xyz;
            float3 middle = 0.5 * (low + high);
            float reach = 0.5 * (high.x - low.x);
            float3 across = float3(1, 0, 0);
            if (_RVFieldSlice.x > 1.5) across = float3(0, 1, 0);
            else if (_RVFieldSlice.x < 0.5)
            {
                // Turned about the axis to face the eye.
                float3 middleWS = mul(_RVFieldDetectorToWorld, float4(middle, 1)).xyz;
                float3 lookWS = unity_OrthoParams.w > 0.5 ? normalize(mul((float3x3)UNITY_MATRIX_I_V, float3(0, 0, -1))) : normalize(middleWS - _WorldSpaceCameraPos);
                float3 look = mul((float3x3)_RVFieldWorldToDetector, lookWS);
                float3 sideways = cross(float3(0, 0, 1), look);
                across = dot(sideways, sideways) > 1e-8 * dot(look, look) ? normalize(sideways) : float3(1, 0, 0);
            }
            float3 p = float3(middle.xy, lerp(low.z, high.z, input.corner.y)) + across * (input.corner.x * reach);
            bool wedge = _RVSection.x > 0.5 && _RVSection.x < 1.5 && abs(_RVSection.y - 2) < 0.5;
            if (_RVFieldSlice.x > 2.5 && wedge)
            {
                // each quad one cut face: from the wedge's axis outward, at one edge's azimuth
                float azimuth = input.face.x < 0.5 ? _RVSection.z - _RVSection.w : _RVSection.z + _RVSection.w;
                float r = (0.5 * input.corner.x + 0.5) * (reach + length(_RVSectionOrigin.xy - middle.xy));
                p = float3(_RVSectionOrigin.xy + float2(cos(azimuth), sin(azimuth)) * r, lerp(low.z, high.z, input.corner.y));
            }
            else if (_RVFieldSlice.x > 2.5) p = float3(middle.xy, lerp(low.z, high.z, input.corner.y)) + float3(1, 0, 0) * (input.corner.x * reach);
            // the second quad is the second cut face only; otherwise it has no area
            if (input.face.x > 0.5 && !(_RVFieldSlice.x > 2.5 && wedge)) p = middle;
            output.positionDS = p;
            output.positionCS = TransformWorldToHClip(mul(_RVFieldDetectorToWorld, float4(p, 1)).xyz);
            return output;
        }

        half4 Shade(Varyings input, float opacity)
        {
            float strength = Strength(input.positionDS);
            float top = max(_RVFieldLook.z, 1e-9);
            if (strength < _RVFieldLook.y * top) discard;
            float spacing = max(_RVFieldIso.x, 1e-6);
            float levels = strength / spacing;
            // How many pixels this fragment is from the nearest round value.
            float nearest = round(levels);
            float pixels = abs(levels - nearest) / max(fwidth(levels), 1e-9);
            float onLine = nearest > 0.5 ? saturate(0.5 * _RVFieldIso.y + 0.5 - pixels) : 0;
            half3 wash = SAMPLE_TEXTURE2D_LOD(_RVPalette, sampler_linear_clamp, float2(saturate(strength / top), 0.5), 0).rgb;
            half3 lineColour = SAMPLE_TEXTURE2D_LOD(_RVPalette, sampler_linear_clamp, float2(saturate(nearest * spacing / top), 0.5), 0).rgb;
            lineColour = lerp(lineColour, half3(1, 1, 1), 0.35);
            float washAlpha = _RVFieldIso.z * _RVFieldLook.x;
            float alpha = max(onLine, washAlpha);
            half3 colour = lerp(wash, lineColour, onLine);
            return half4(colour, alpha * opacity);
        }
        ENDHLSL

        Pass
        {
            Name "FieldSlice"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            // Just in front of a cut face it lies on, so that the two do not fight.
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, 1.0); }
            ENDHLSL
        }

        Pass
        {
            Name "FieldSliceHidden"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, _RVFieldIso.w); }
            ENDHLSL
        }
    }
}
