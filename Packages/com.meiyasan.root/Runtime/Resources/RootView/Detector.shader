// How detector solids are drawn.
//
// Lighting is a viewer's, not a scene's: most of the light comes from where the camera is, so the
// side being looked at is always lit and turning the detector never puts it in shadow, with a
// little from the scene's main light to keep faces at different angles apart.
//
// The cuts (the sectional view and the camera's cut) are in Cutaway.hlsl and is used by all three passes: the colour pass, and the
// depth and depth-normals passes the pipeline renders first for effects that need scene depth. A
// solid the section cuts must be cut in all of them, and its cut face must be at the same depth in
// all of them, or what is behind it is occluded by geometry that is not there.
//
// With no section the RV_SECTION variant is off: back faces are culled and no depth is written
// from the fragment shader, so the common case pays nothing for the feature.
Shader "RootView/Detector"
{
    Properties
    {
        [MainColor] _BaseColor ("Colour", Color) = (0.7, 0.7, 0.7, 1)
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _Cull ("Cull", Float) = 2
        [HideInInspector] _RVHighlight ("Highlight", Float) = 0
        [HideInInspector] _ColorMask ("Colour mask", Float) = 15
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        HLSLINCLUDE
        #pragma multi_compile _ RV_SECTION
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Cutaway.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _SrcBlend;
            float _DstBlend;
            float _ZWrite;
            float _Cull;
            float _RVHighlight; // 1 on the part that is picked out; set per renderer
            float _ColorMask;
        CBUFFER_END

        // The outreach look: the detector as tinted glass. x: on; y: opacity; set for every material at once.
        float4 _RVGlass;
        half4 _RVGlassTint; // rgb: the glass' colour; a: how much of each part's own colour it replaces
        float _RVGlassFace; // how much of a face turned toward the viewer shows, 0 to 1 (the outreach look's Face opacity)
        float4 _RVGlassGrade; // the detector lighter and more coloured (its Luminosity and Saturation): x how much lighter than as made (0 as made, -1 black), y how much more coloured (0 as made, -1 grey)
        float _RVGlassClear; // the detector's Opacity below its half: 0 the glass as it is made, 1 none of it
        float _RVGlassSolid; // how solid the glass is, all of it: 0 as see-through as the rest makes it, 1 nothing shows through (the detector's Opacity)
        // The glass: how far in front of the eye the nearest surface of the detector is at each pixel,
        // as the RVGlassNearest pass drew it before the camera rendered (DetectorView). Only that
        // surface of the glass is drawn, so nested parts do not pile up — without the glass writing
        // depth, so that what is drawn after it (the Scene view's grid) still shows through it.
        TEXTURE2D(_RVGlassNearest);

        // A scored map (dose, fluence …) painted on the detector: ScoredMaps sets these. Each fragment —
        // outer surface or cut face — looks its own place up in the map, in the detector's frame, nearest
        // cell, and takes its value's colour through ROOT's palette; below the colour bar, or outside the
        // map, the solid keeps its own colour.
        float4 _RVScored;      // x: 1 while painted; y: 1 logarithmic; z, w: the colour bar's ends (stored units)
        float4 _RVScoredGrid;  // x: 1 cylindrical (r, φ, z) else Cartesian; y: opacity of the paint; z: contour levels per decade (log) or across the bar (linear), 0 none
        float4 _RVScoredMin;   // the grid's low corner: x y z (cm), or r (cm), φ (rad), z (cm)
        float4 _RVScoredMax;
        float4 _RVScoredSize;  // texels along each axis
        float4 _RVScoredAxis;  // a cylindrical grid's axis: through (x, y), along z (cm)
        TEXTURE3D(_RVScoredValues);
        TEXTURE2D(_RVPalette);
        SAMPLER(sampler_RVPalette); // the palette strip's own filtering: bilinear, clamped

        bool RVScoredPaint(float3 positionWS, out half3 paint)
        {
            paint = 0;
            if (_RVScored.x < 0.5) return false;
            float3 p = mul(_RVWorldToDetector, float4(positionWS, 1)).xyz;
            float3 q = p;
            if (_RVScoredGrid.x > 0.5)
            {
                float2 d = p.xy - _RVScoredAxis.xy;
                float phi = atan2(d.y, d.x);
                if (phi < _RVScoredMin.y) phi += 6.28318530718;
                else if (phi >= _RVScoredMax.y) phi -= 6.28318530718;
                q = float3(length(d), phi, p.z);
            }
            float3 t = (q - _RVScoredMin.xyz) / max(_RVScoredMax.xyz - _RVScoredMin.xyz, 1e-6);
            // one φ bin all the way round: an r–z map, the same at every φ
            if (_RVScoredGrid.x > 0.5 && _RVScoredSize.y < 1.5 && _RVScoredMax.y - _RVScoredMin.y > 6.28) t.y = 0.5;
            // looked up whether inside or not, so that the contour's derivatives below are taken in step
            // across neighbouring pixels (they are undefined in branches some pixels skip)
            int3 cell = clamp(int3(t * _RVScoredSize.xyz), int3(0, 0, 0), int3(_RVScoredSize.xyz) - 1);
            float v = LOAD_TEXTURE3D(_RVScoredValues, cell).r;
            float u = _RVScored.y > 0.5 ? (log10(max(v, 1e-30)) - log10(_RVScored.z)) / max(log10(_RVScored.w) - log10(_RVScored.z), 1e-6)
                                        : (v - _RVScored.z) / max(_RVScored.w - _RVScored.z, 1e-30);
            // contours: z levels per decade (logarithmic) or across the bar (linear); a line one pixel wide
            // where the level changes from one pixel to the next — cell edges where the value crosses a level
            float level = _RVScored.y > 0.5 ? floor(log10(max(v, 1e-30)) * _RVScoredGrid.z) : floor(saturate(u) * _RVScoredGrid.z);
            bool onContour = _RVScoredGrid.z > 0 && fwidth(level) > 0.5;
            if (any(t < 0) || any(t >= 1)) return false;
            if (!(v > _RVScored.z)) return false;
            paint = SAMPLE_TEXTURE2D_LOD(_RVPalette, sampler_RVPalette, float2(saturate(u), 0.5), 0).rgb;
            if (onContour) paint *= 0.15;
            return true;
        }

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
        };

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

        // The view matrix's third row is the direction the camera looks away from.
        float3 RVCameraForward() { return -UNITY_MATRIX_V[2].xyz; }
        bool RVOrthographic() { return unity_OrthoParams.w > 0.5; }

        // Everything the passes share: the fragment after the section has been applied.
        void RVSurface(Varyings input, bool frontFace, out float3 positionWS, out float3 normalWS, out float depth, out bool cutFace)
        {
            positionWS = input.positionWS;
            normalWS = normalize(input.normalWS);
            depth = input.positionCS.z;
            cutFace = false;
        #if defined(RV_SECTION)
            RVApplySection(positionWS, normalWS, frontFace, depth, cutFace);
        #endif
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Cull [_Cull]
            ColorMask [_ColorMask]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC
        #if defined(RV_SECTION)
                , out float outDepth : SV_Depth
        #endif
                ) : SV_Target
            {
                bool frontFace = IS_FRONT_VFACE(face, true, false);
                float3 positionWS, normalWS;
                float depth;
                bool cutFace;
                RVSurface(input, frontFace, positionWS, normalWS, depth, cutFace);
        #if defined(RV_SECTION)
                outDepth = depth;
        #endif
        #if defined(RV_SECTION)
                // Measurement, not drawing: the comparison with ROOT reads back how far along its
                // ray each pixel's surface is, and whether it is a cut face or a face seen from behind.
                if (_RVProbe > 0.5) return half4(RVRayTo(positionWS).t, cutFace ? 1 : 0, frontFace ? 1 : 0, 1);
        #endif
                float3 toViewer = RVOrthographic() ? -RVCameraForward() : normalize(GetCameraPositionWS() - positionWS);
                float headlight = saturate(dot(normalWS, toViewer));
                float key = saturate(dot(normalWS, _MainLightPosition.xyz));
                float light = 0.30 + 0.52 * headlight + 0.22 * key;
                // A cut face is a section through material, not a surface of the part: evenly lit
                // and a little darker, so the eye separates the two. An inner surface seen some
                // other way is darker still.
                if (cutFace) light = 0.58 + 0.22 * headlight;
                else if (!frontFace) light *= 0.78;
                if (_RVGlass.x > 0.5)
                {
                    // Only the nearest surface at this pixel (see _RVGlassNearest).
                    float nearest = LOAD_TEXTURE2D(_RVGlassNearest, RVInsidePixel(positionWS)).r;
                    float mine = dot(positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz);
                    if (mine > nearest + 4e-6 * abs(nearest) + 5e-4) discard;
                    // Glass, as event displays draw a detector: see-through, brighter at the
                    // silhouette, so what happens inside stays in front — and lit as the solid
                    // detector is (from the viewer, a little from the main light), so that faces
                    // turned differently are told apart. Lit by its edges alone, every large face
                    // came out the same flat navy and the shapes did not read.
                    float edge = 1 - saturate(abs(dot(normalWS, toViewer)));
                    half3 tint = lerp(_BaseColor.rgb, _RVGlassTint.rgb, _RVGlassTint.a);
                    half3 glassPaint;
                    if (RVScoredPaint(positionWS, glassPaint)) tint = lerp(tint, glassPaint, _RVScoredGrid.y);
                    float alpha;
                    half3 glass;
                    if (_RVGlass.z > 0.5)
                    {
                        // Lit (the default): faces turned differently are told apart.
                        float lit = light; // already the cut face's and the inner face's own, as the solid detector has them
                        // The edge glow's strength (w): a thin wall seen edge-on glows, and walls finer than
                        // a pixel — crystal gaps, sector plates — break up into dots and streaks; less glow, less of that.
                        float glow = _RVGlass.w * edge * edge;
                        // The look Marco prefers (2026-10-08: "much much better before"): dark glass, bright at
                        // the outline. A brighter, more even glass was tried and found washed out.
                        // A face turned toward the viewer shows by Face opacity; one seen edge-on, fully.
                        // (Marco's reference picture, 2026-10-08: faces dark and see-through, the
                        // outlines carrying the shapes — face 37 of 255 where 0.16 gave 54.)
                        float face = 0.16 * _RVGlassFace;
                        alpha = cutFace ? 0.7 * _RVGlass.y : _RVGlass.y * (face + (1.0 - face) * lerp(0.35, 1.0, _RVGlass.w) * edge * edge);
                        glass = tint * (0.15 + 1.1 * lit * lit) + tint * 0.5 * glow;
                    }
                    else
                    {
                        // Flat: by the silhouette alone, the first look.
                        alpha = cutFace ? 0.6 * _RVGlass.y : _RVGlass.y * (0.10 + 0.90 * lerp(0.35, 1.0, _RVGlass.w) * edge * edge * edge);
                        glass = tint * (0.45 + 0.85 * _RVGlass.w * edge);
                    }
                    // The whole glass more solid: less of what is behind it through it, and its colour the one
                    // it has seen over black, where it is made to be seen. (The glass' own colour is bright
                    // past white at its outlines, to be seen thin: all of it solid was a pale, washed sheet,
                    // and a solid part in the tint's own colour an electric blue.) Solid, the picture is the
                    // one the glass gives on black, and stays it on any ground put behind.
                    // The glass lighter or darker, greyer or more coloured (the detector's Luminosity and Saturation).
                    float grey = dot(glass, half3(0.2126, 0.7152, 0.0722));
                    glass = max(lerp(grey.xxx, glass, 1.0 + _RVGlassGrade.y), 0.0) * (1.0 + _RVGlassGrade.x);
                    // (Below the half of the detector's Opacity, less of the glass itself, down to none.)
                    alpha *= 1.0 - saturate(_RVGlassClear);
                    float solid = saturate(_RVGlassSolid);
                    glass = lerp(glass, glass * alpha, solid);
                    alpha = lerp(alpha, 1.0, solid);
                    if (_RVHighlight > 0.5) { glass = lerp(glass, half3(1.0, 0.86, 0.35), 0.6); alpha = max(alpha, 0.5); }
                    return half4(glass, alpha);
                }
                half3 colour = _BaseColor.rgb * light;
                half3 paint;
                // painted, still lit, a little less steeply, so the shapes read under the colours
                if (RVScoredPaint(positionWS, paint)) colour = lerp(colour, paint * (0.45 + 0.55 * light), _RVScoredGrid.y);
                // Lighter or darker, greyer or more coloured (the detector's Luminosity and Saturation).
                float plainGrey = dot(colour, half3(0.2126, 0.7152, 0.0722));
                colour = max(lerp(plainGrey.xxx, colour, 1.0 + _RVGlassGrade.y), 0.0) * (1.0 + _RVGlassGrade.x);
                if (_RVHighlight > 0.5)
                {
                    // Picked out: warmed toward a light gold, most at the outline, so the part stands
                    // out from its neighbours whatever its own colour.
                    float rim = 1 - saturate(abs(dot(normalWS, toViewer)));
                    colour = lerp(colour, half3(1.0, 0.86, 0.35), 0.30 + 0.55 * rim * rim);
                }
                return half4(colour, _BaseColor.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC
        #if defined(RV_SECTION)
                , out float outDepth : SV_Depth
        #endif
                ) : SV_Target
            {
                bool frontFace = IS_FRONT_VFACE(face, true, false);
                float3 positionWS, normalWS;
                float depth;
                bool cutFace;
                RVSurface(input, frontFace, positionWS, normalWS, depth, cutFace);
        #if defined(RV_SECTION)
                outDepth = depth;
        #endif
                return depth;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC
        #if defined(RV_SECTION)
                , out float outDepth : SV_Depth
        #endif
                ) : SV_Target
            {
                bool frontFace = IS_FRONT_VFACE(face, true, false);
                float3 positionWS, normalWS;
                float depth;
                bool cutFace;
                RVSurface(input, frontFace, positionWS, normalWS, depth, cutFace);
        #if defined(RV_SECTION)
                outDepth = depth;
        #endif
                return half4(normalWS, 0);
            }
            ENDHLSL
        }

        // Not drawn by the pipeline (it knows no such light mode): DetectorView draws it itself,
        // before each camera renders, to make the two images cut faces are decided from; see
        // Cutaway.hlsl. Every face is drawn, facing either way and cut away or not, with no depth
        // test: the first image sums, the second keeps the nearest. It takes its camera from
        // RootView's own uniforms because the pipeline has not set this camera up yet when it runs.
        Pass
        {
            Name "RVInside"
            Tags { "LightMode" = "RVInside" }
            ZWrite Off
            ZTest Always
            Cull Off
            Blend 0 One One
            Blend 1 One One
            BlendOp 1 Min

            HLSLPROGRAM
            #pragma vertex VertInside
            #pragma fragment FragInside

            Varyings VertInside(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = mul(_RVInsideViewProjection, float4(output.positionWS, 1));
                output.normalWS = 0;
                return output;
            }

            struct InsideOutput
            {
                float4 count : SV_Target0;
                float4 nearestBack : SV_Target1;
            };

            InsideOutput FragInside(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC)
            {
                InsideOutput output;
                RVCountFace(input.positionWS, IS_FRONT_VFACE(face, true, false), output.count, output.nearestBack);
                return output;
            }
            ENDHLSL
        }

        // The glass's nearest surface at each pixel: how far in front of the eye it is, the least of
        // all the detector's surfaces there once the cuts are applied (cut faces included). Drawn
        // before the camera renders, with the eye DetectorView describes; see _RVGlassNearest.
        Pass
        {
            Name "RVGlassNearest"
            Tags { "LightMode" = "RVGlassNearest" }
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Min
            Blend One One

            HLSLPROGRAM
            #pragma vertex VertNearest
            #pragma fragment FragNearest

            Varyings VertNearest(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = mul(_RVInsideViewProjection, float4(output.positionWS, 1));
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            float4 FragNearest(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                bool frontFace = IS_FRONT_VFACE(face, true, false); // as the RVInside pass, drawn the same way, has it
                float3 positionWS, normalWS;
                float depth;
                bool cutFace;
                RVSurface(input, frontFace, positionWS, normalWS, depth, cutFace);
                return dot(positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz);
            }
            ENDHLSL
        }

        // Not drawn by the pipeline either: DetectorView draws it, when the outline of what was cut
        // away is asked for, into an image of its own with its own depth. Only what the cuts have
        // REMOVED is kept, and of that the nearest surface at each pixel: how far along the eye's
        // ray it is, and a number that differs from one colour of solid to the next. The outline is
        // drawn from that image's edges; see GhostOutline.shader.
        Pass
        {
            Name "RVGhost"
            Tags { "LightMode" = "RVGhost" }
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex VertGhost
            #pragma fragment FragGhost

            Varyings VertGhost(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = mul(_RVInsideViewProjection, float4(output.positionWS, 1));
                output.normalWS = 0;
                return output;
            }

            float4 FragGhost(Varyings input) : SV_Target
            {
                if (!RVRemoved(input.positionWS)) discard;
                // Third: what changes linearly across the screen on any flat face, at any angle — the
                // reciprocal of the depth in front of the eye (the depth itself without perspective).
                // The distance along the ray does not: seen obliquely it curves, and the outline,
                // testing for a straight line, called a whole flat face an edge.
                float depth = dot(input.positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz);
                float flat = _RVCameraForward.w > 0.5 ? depth : 1.0 / max(depth, 1e-4);
                return float4(RVRayTo(input.positionWS).t, 1.0 + dot(_BaseColor.rgb, float3(1.0, 7.0, 49.0)), flat, 0);
            }
            ENDHLSL
        }
    }
}
