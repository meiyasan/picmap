// The outline of what the cuts removed: a dashed line round the outside of the cut-away part of the
// detector, so that one still sees where it was.
//
// A second material on the detector's meshes, drawn after everything solid. Each fragment that lies
// in what was removed looks at the image DetectorView made of the removed part (the nearest removed
// surface at each pixel): if it is that nearest surface, and a pixel one or two away has nothing
// removed behind it, it is on the outside of the removed part, and is drawn. Inside it, if asked
// for, each subsystem's own outline, darker, from where each removed subsystem lies on screen
// (GhostParts.shader) — whether or not something else removed is in front of it.
// The dashes run along the edge. What is still there hides the lines behind it, as it would the part.
Shader "RootView/GhostOutline"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Geometry+450" }
        Pass
        {
            Name "GhostOutline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Cutaway.hlsl"

            TEXTURE2D(_RVGhostImage);
            TEXTURE2D(_RVParts0);
            TEXTURE2D(_RVParts1);
            TEXTURE2D(_RVParts2);
            TEXTURE2D(_RVParts3);
            float4 _RVGhost; // x: 1 while the outline is drawn   y: dash and gap together, pixels   z: opacity   w: 1 for each subsystem's own outline too
            float4 _RVGhostColour;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 part : TEXCOORD2; // x: subsystem, from 1; y: its channel (DetectorRenderer.LabelParts)
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                nointerpolation float2 part : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.part = input.part;
                return output;
            }

            // Which subsystem of one channel is removed behind a pixel (its number from 1; 0: none).
            float PartAt(int2 pixel, uint channel)
            {
                pixel = clamp(pixel, int2(0, 0), int2(_RVInsideSize.xy) - 1);
                uint image = channel >> 2;
                float4 marks = image == 0 ? LOAD_TEXTURE2D(_RVParts0, pixel)
                             : image == 1 ? LOAD_TEXTURE2D(_RVParts1, pixel)
                             : image == 2 ? LOAD_TEXTURE2D(_RVParts2, pixel)
                             : LOAD_TEXTURE2D(_RVParts3, pixel);
                uint k = channel & 3u;
                return k == 0 ? marks.x : k == 1 ? marks.y : k == 2 ? marks.z : marks.w;
            }

            float3 Ghost(int2 pixel)
            {
                int2 last = int2(_RVInsideSize.xy) - 1;
                return LOAD_TEXTURE2D(_RVGhostImage, clamp(pixel, int2(0, 0), last)).rgb;
            }

            // 1 if something was removed behind this pixel: the removed part covers it.
            float Covered(int2 pixel) { return Ghost(pixel).y > 0.5 ? 1.0 : 0.0; }

            half4 Frag(Varyings input) : SV_Target
            {
                if (_RVGhost.x < 0.5 || !RVRemoved(input.positionWS)) discard;
                RVRay ray = RVRayTo(input.positionWS);
                int2 pixel = RVInsidePixel(input.positionWS);
                float3 here = LOAD_TEXTURE2D(_RVGhostImage, pixel).rgb;
                // The outside of what was removed: a pixel it covers with a pixel it does not, one or
                // two away; drawn on the nearest removed surface only. (Edges between removed solids,
                // drawn too, crowded the picture and, on parts finer than a pixel — crystals, sector
                // plates — filled whole faces with dashes.)
                float left = Covered(pixel + int2(-1, 0)), right = Covered(pixel + int2(1, 0));
                float down = Covered(pixel + int2(0, -1)), up = Covered(pixel + int2(0, 1));
                float left2 = Covered(pixel + int2(-2, 0)), right2 = Covered(pixel + int2(2, 0));
                float down2 = Covered(pixel + int2(0, -2)), up2 = Covered(pixel + int2(0, 2));
                // (Three pixels wide: at two, over the grid's own pale lines, it was lost.)
                float third = Covered(pixel + int2(-3, 0)) + Covered(pixel + int2(3, 0)) + Covered(pixel + int2(0, -3)) + Covered(pixel + int2(0, 3));
                bool outside = left + right + down + up + left2 + right2 + down2 + up2 + third <= 11.5;
                float shade = 1.0;
                if (outside)
                {
                    if (here.y < 0.5 || ray.t > here.x + 3e-5 * here.x + 2e-5) discard; // not the nearest removed surface
                }
                else
                {
                    // Inside it: each subsystem's own outline, darker, if asked for — on any of its
                    // fragments, nearest or not, so that one deep inside shows behind those removed
                    // in front of it. Where its subsystem stops being behind a neighbouring pixel.
                    if (_RVGhost.w < 0.5 || input.part.x < 0.5) discard;
                    uint channel = (uint)(input.part.y + 0.5);
                    float mine = input.part.x;
                    if (abs(PartAt(pixel, channel) - mine) > 0.5) discard; // another of its channel is here: its outline is lost, not filled
                    left = abs(PartAt(pixel + int2(-1, 0), channel) - mine) < 0.5; right = abs(PartAt(pixel + int2(1, 0), channel) - mine) < 0.5;
                    down = abs(PartAt(pixel + int2(0, -1), channel) - mine) < 0.5; up = abs(PartAt(pixel + int2(0, 1), channel) - mine) < 0.5;
                    left2 = abs(PartAt(pixel + int2(-2, 0), channel) - mine) < 0.5; right2 = abs(PartAt(pixel + int2(2, 0), channel) - mine) < 0.5;
                    down2 = abs(PartAt(pixel + int2(0, -2), channel) - mine) < 0.5; up2 = abs(PartAt(pixel + int2(0, 2), channel) - mine) < 0.5;
                    if (left + right + down + up + left2 + right2 + down2 + up2 > 7.5) discard; // inside its subsystem
                    shade = 0.55;
                }
                // Which way the edge runs — as one of four directions, not as the angle itself. The dashes
                // are laid along a fixed direction of the screen, so that every pixel of an edge agrees
                // where they fall: laid along each pixel's own estimate of the edge, the least change in
                // that estimate (half a degree, a thousand pixels from the corner) moved the dashes by
                // their whole length, and they came out as crumbs whatever length was asked.
                float2 across = float2(right + right2 - left - left2, up + up2 - down - down2);
                float2 steep = abs(across);
                float2 along;
                if (steep.y > 2.414 * steep.x) along = float2(1, 0);            // the surface falls away up or down: a level edge
                else if (steep.x > 2.414 * steep.y) along = float2(0, 1);       // an upright edge
                else along = across.x * across.y < 0 ? float2(0.7071, 0.7071) : float2(0.7071, -0.7071);
                float period = max(_RVGhost.y, 2.0);
                if (frac(dot(float2(pixel), along) / period) > 0.58) discard; // the gap of a dash
                return half4(_RVGhostColour.rgb * shade, _RVGhostColour.a * _RVGhost.z);
            }
            ENDHLSL
        }
    }
}
