// How particle tracks are drawn: lines of a constant width in pixels, in ROOT's line styles, growing
// with the animation's clock.
//
// A track arrives as a ribbon with no width: two vertices at every point of the trajectory, one for
// each side. The vertex shader pushes them apart on screen, at right angles to the track as it runs
// there, by half the line's width in pixels — so a line is as wide from a hundred metres as from
// one, as TAttLine's width and Geant4's line width are.
//
// Dashes follow ROOT's line-style strings (RootLineStyles): lengths drawn and left out, in units of
// a quarter of the line's width. They are laid along the track's own length, turned into pixels by
// how big a pixel is at the tracks for this camera (_RVTrackPixel), so they sit still on the track
// while the view moves.
//
// Each vertex carries the time the particle was there; whatever is later than the clock is not
// drawn. Two passes: the track where it is in view, and — fainter — where the detector hides it, for
// a track inside a detector is what one came to see.
Shader "RootView/Track"
{
    Properties
    {
        _RVTrackTime ("Clock (ns)", Float) = 1000000000000
        _RVHiddenOpacity ("Opacity where hidden", Range(0, 1)) = 0.35
        _RVTrackGlow ("Glow instead of a dark rim", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+20" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _RVTrackPixel;       // how many world units one pixel covers at the tracks, for this camera
        float _RVPictureScale;     // a picture drawn larger than the view it is of: how many of its pixels make one of the view's (0 or 1: none)
        float4 _RVDashA[11];       // per line style: its first four lengths (drawn, gap, drawn, gap)
        float4 _RVDashB[11];       //                 and its next four
        float _RVDashPeriod[11];   //                 and their sum; 0 for a solid line

        float _RVGlassSolid; // the detector's Opacity above its half: 0 as see-through as the rest makes it, 1 solid (set for all by the detector)

        CBUFFER_START(UnityPerMaterial)
            float _RVTrackTime;
            float _RVHiddenOpacity;
            float _RVTrackTail; // ns of track kept behind the clock, fading; 0: all of it
            float _RVTrackGlow; // 1: a soft halo of the line's own colour instead of the dark rim (the outreach look)
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 tangentOS : NORMAL;   // the way the track runs here
            float2 side : TEXCOORD0;     // x: -1 or +1, which edge of the line; y: length along the track
            float2 when : TEXCOORD1;     // x: time, ns; y: width, pixels
            float2 style : TEXCOORD2;    // x: ROOT line style, 1 to 10
            half4 color : COLOR;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            half4 color : COLOR;
            float3 along : TEXCOORD0;    // x: length along the track; y: time; z: line style
            float2 across : TEXCOORD1;   // x: pixels from the line's middle, signed; y: half its width
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
            float3 tangentWS = TransformObjectToWorldDir(input.tangentOS);
            float4 here = TransformWorldToHClip(positionWS);
            float4 ahead = TransformWorldToHClip(positionWS + tangentWS * max(_RVTrackPixel, 1e-4));
            // The way the track runs on screen, in pixels, and the direction across it.
            float2 run = (ahead.xy / max(ahead.w, 1e-6) - here.xy / max(here.w, 1e-6)) * _ScreenParams.xy;
            float runLength = length(run);
            run = runLength > 1e-5 ? run / runLength : float2(1, 0);
            float2 acrossDirection = float2(-run.y, run.x);
            float halfWidth = 0.5 * max(input.when.y, 0.5);
            float reach = halfWidth + 2.5; // room for the dark rim round the line, and its soft edge
            // Widths are in the view's pixels: a larger picture of the view draws the line as wide across itself.
            here.xy += acrossDirection * (input.side.x * reach * max(_RVPictureScale, 1.0)) * 2.0 / _ScreenParams.xy * here.w;
            output.positionCS = here;
            output.color = input.color;
            output.along = float3(input.side.y, input.when.x, input.style.x);
            output.across = float2(input.side.x * reach, halfWidth);
            return output;
        }

        half4 Shade(Varyings input, float opacity)
        {
            if (input.along.y > _RVTrackTime) discard; // the particle has not got here yet
            // As solid as the detector is made (its Opacity): in the colour the line has seen over
            // black (its own opacity, and the hidden part's), and no halo, so the line ends at its soft
            // edge. Its tail still fades.
            float solid = saturate(_RVGlassSolid);
            float through = input.color.a * opacity;
            opacity = 1.0;
            // A tail: what the particle passed longer ago is fainter, and beyond the tail's length gone.
            if (_RVTrackTail > 0) opacity *= saturate(1.0 - (_RVTrackTime - input.along.y) / _RVTrackTail);
            int lineStyle = (int)round(input.along.z);
            float halfWidth = input.across.y;
            if (lineStyle > 1 && lineStyle <= 10 && _RVDashPeriod[lineStyle] > 0)
            {
                // ROOT's unit: a quarter of the line's width.
                float unit = max(_RVTrackPixel * max(_RVPictureScale, 1.0), 1e-9) * (2.0 * halfWidth) * 0.25;
                float at = fmod(input.along.x / unit, _RVDashPeriod[lineStyle]);
                float4 a = _RVDashA[lineStyle], b = _RVDashB[lineStyle];
                float lengths[8] = { a.x, a.y, a.z, a.w, b.x, b.y, b.z, b.w };
                float reached = 0;
                bool drawn = true;
                for (int k = 0; k < 8; k++)
                {
                    if (lengths[k] <= 0) break;
                    if (at < reached + lengths[k])
                    {
                        drawn = (k & 1) == 0;
                        break;
                    }
                    reached += lengths[k];
                }
                if (!drawn) discard;
            }
            // The line in its own colour, and round it a dark rim a pixel and a half wide: a pale line
            // on a pale detector was all but lost, and a rim keeps it legible on any ground. Both
            // edges are soft: the Scene view has no anti-aliasing of its own.
            float fromMiddle = abs(input.across.x);
            float picture = max(_RVPictureScale, 1.0); // edges stay a pixel soft, of the picture's own
            float inLine = saturate((halfWidth + 0.5 - fromMiddle) * picture);
            float cover = saturate((halfWidth + 2.0 - fromMiddle) * picture);
            half3 rim = lerp(input.color.rgb * 0.12, input.color.rgb, _RVTrackGlow);
            float halo = lerp(0.75, 0.28 * saturate((halfWidth + 2.0 - fromMiddle) / 2.0), _RVTrackGlow);
            halo = lerp(halo, lerp(halo, 0.0, _RVTrackGlow), solid); // (the dark rim stays: it is the line's own edge)
            return half4(lerp(rim, input.color.rgb, inLine) * lerp(1.0, through, solid), lerp(through, 1.0, solid) * lerp(halo, 1.0, inLine) * cover * opacity);
        }
        ENDHLSL

        Pass
        {
            Name "Track"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, 1.0); }
            ENDHLSL
        }

        Pass
        {
            Name "TrackHidden"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target { return Shade(input, _RVHiddenOpacity); }
            ENDHLSL
        }
    }
}
