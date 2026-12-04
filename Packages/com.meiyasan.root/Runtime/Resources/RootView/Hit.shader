// Hits: where the detector scored a particle. Each is a round mark of a fixed size on screen, at
// the place of the hit, that appears when the clock reaches the hit's time — with a brief flare, so
// that a shower is seen arriving — and stays. Fainter where the detector is in front of it.
Shader "RootView/Hit"
{
    Properties
    {
        _RVHitTime ("Clock (ns)", Float) = 1000000000000
        _RVHitFlare ("Flare lasts (ns)", Float) = 1
        _RVHiddenOpacity ("Opacity behind the detector", Range(0, 1)) = 0.35
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+25" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _RVPictureScale; // a picture drawn larger than the view it is of: how many of its pixels make one of the view's (0 or 1: none)

        float _RVGlassSolid; // the detector's Opacity above its half: 0 as see-through as the rest makes it, 1 solid (set for all by the detector)

        CBUFFER_START(UnityPerMaterial)
            float _RVHitTime;
            float _RVHitFlare;
            float _RVHiddenOpacity;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 corner : TEXCOORD0;   // which corner of the mark: -1 or +1 each way
            float2 when : TEXCOORD1;     // x: time, ns; y: diameter, pixels
            half4 color : COLOR;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            half4 color : COLOR;
            float3 mark : TEXCOORD0;     // xy: pixels from the mark's middle; z: its radius, pixels
            float2 when : TEXCOORD1;     // x: time, ns; y: how much it flares now, 0 to 1
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            float4 here = TransformWorldToHClip(TransformObjectToWorld(input.positionOS.xyz));
            // Just arrived: larger and brighter, settling in the time the flare lasts.
            float since = _RVHitTime - input.when.x;
            float flare = since >= 0 ? exp(-since / max(_RVHitFlare, 1e-6)) : 0;
            float radius = 0.5 * max(input.when.y, 1.0) * (1.0 + 1.5 * flare);
            float reach = radius + 1.0; // a pixel more, for the soft edge
            here.xy += input.corner * reach * max(_RVPictureScale, 1.0) * 2.0 / _ScreenParams.xy * here.w; // sizes are in the view's pixels
            output.positionCS = here;
            output.color = input.color;
            output.mark = float3(input.corner * reach, radius);
            output.when = float2(input.when.x, flare);
            return output;
        }

        half4 Shade(Varyings input, float opacity)
        {
            if (input.when.x > _RVHitTime) discard; // not yet
            float cover = saturate((input.mark.z + 0.5 - length(input.mark.xy)) * max(_RVPictureScale, 1.0));
            half3 colour = lerp(input.color.rgb, half3(1, 1, 1), 0.6 * input.when.y);
            // As solid as the detector is made (its Opacity); its round edge stays soft.
            // (In the colour it has seen over black: the same picture, nothing through it.)
            float solid = saturate(_RVGlassSolid), through = input.color.a * opacity;
            return half4(colour * lerp(1.0, through, solid), lerp(through, 1.0, solid) * cover);
        }
        ENDHLSL

        Pass
        {
            Name "Hit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, 1.0); }
            ENDHLSL
        }

        Pass
        {
            Name "HitHidden"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, _RVHiddenOpacity); }
            ENDHLSL
        }
    }
}
