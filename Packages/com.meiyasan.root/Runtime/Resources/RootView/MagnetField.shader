// The field of each magnet of the detector description (MagnetFieldDrawing): planes through the
// magnet's axis and its two ends, each vertex coloured by |B| there through the field's palette —
// the colour bar the solenoid's field is drawn with. Like the field's isolines, stronger where nothing
// of the detector is in front, fainter where something is: a magnet sits inside its own yoke.
// With a step set, lines of equal |B| every step (as the solenoid's isolines), from |B| carried by
// each vertex: none in a dipole's even field, rings in a quadrupole's.
Shader "RootView/MagnetField"
{
    Properties
    {
        _RVMagnetOpacity ("Opacity", Range(0, 1)) = 0.6
        _RVMagnetHidden ("Opacity behind the detector", Range(0, 1)) = 0.3
        _RVMagnetIsoStep ("Tesla between isolines (0: none)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+11" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _RVMagnetOpacity;
            float _RVMagnetHidden;
            float _RVMagnetIsoStep;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            half4 color : COLOR;
            float2 strength : TEXCOORD0; // x: |B|, tesla
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            half4 color : COLOR;
            float strength : TEXCOORD0;
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.color = input.color;
            output.strength = input.strength.x;
            return output;
        }

        // How much of an isoline covers the pixel: 1 on a multiple of the step, anti-aliased to about 1.5 pixels.
        float Isoline(float strength)
        {
            if (_RVMagnetIsoStep <= 0) return 0;
            float v = strength / _RVMagnetIsoStep;
            if (v < 0.5) return 0; // no line at |B| = 0, on a quadrupole's axis
            float off = abs(frac(v - 0.5) - 0.5) / max(fwidth(v), 1e-5);
            return saturate(1.5 - off);
        }

        half4 Colour(Varyings input, float alpha)
        {
            float onLine = Isoline(input.strength);
            half3 rgb = lerp(input.color.rgb, half3(1, 1, 1), 0.55 * onLine); // the line lighter than the wash
            return half4(rgb, max(alpha, onLine * min(1.0, alpha * 2.5)));
        }

        half4 Shown(Varyings input) : SV_Target { return Colour(input, input.color.a * _RVMagnetOpacity); }
        half4 Behind(Varyings input) : SV_Target { return Colour(input, input.color.a * _RVMagnetOpacity * _RVMagnetHidden); }
        ENDHLSL

        Pass
        {
            Name "MagnetField"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Shown
            ENDHLSL
        }
        Pass
        {
            Name "MagnetFieldHidden"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Behind
            ENDHLSL
        }
    }
}
