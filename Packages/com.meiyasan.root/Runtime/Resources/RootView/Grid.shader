// A grid on one fixed plane (DetectorGrid), spaced as Unity's own grid is: a line every cell (the
// Scene view's grid size, 1 m unless set otherwise), every tenth line stronger, lines that would
// crowd closer than a few pixels fading out. Anti-aliased by their width on screen. Behind the
// detector it is hidden where the detector is solid, and faint where it is glass. Faint where the plane is seen nearly edge-on, but never gone, and
// fading out toward the grid's edge. Writes no depth.
Shader "RootView/Grid"
{
    Properties
    {
        _RVGridAxis ("Axis across the plane (0 x, 1 y, 2 z)", Float) = 1
        _RVGridLook ("x: opacity  y: half the width, m  z: cell, m", Vector) = (0.45, 200, 1, 0)
        _RVGridCentre ("Where the grid is centred, world", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-100" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Grid"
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

            // The detector as glass writes no depth; where the grid lies behind it, the glass's nearest
            // surface (DetectorView draws it before each camera) says so, and the grid is seen through it, faint.
            float4 _RVGlass;
            float _RVGlassClear; // the detector's Opacity below its half: 1 none of the detector shown
            float _RVGlassSolid; // the detector's Opacity above its half: 1 solid, nothing seen through it
            TEXTURE2D(_RVGlassNearest);
            #define RV_GRID_BEHIND_GLASS 0.1
            // And behind what the cuts removed, while its outline is drawn (DetectorView's image of it).
            float4 _RVGhost;
            TEXTURE2D(_RVGhostImage);
            #define RV_GRID_BEHIND_REMOVED 0.4

            CBUFFER_START(UnityPerMaterial)
                float _RVGridAxis;
                float4 _RVGridLook;
                float4 _RVGridCentre;
            CBUFFER_END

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

            // How much of a line of the grid of this spacing covers the pixel.
            float Lines(float2 p, float2 perPixel, float spacing)
            {
                float2 width = max(perPixel / spacing, 1e-6);
                float2 off = abs(frac(p / spacing - 0.5) - 0.5) / width; // pixels from the nearest line
                float2 cover = saturate(1.0 - off);
                return max(cover.x, cover.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                int axis = (int)(_RVGridAxis + 0.5);
                float3 local = input.positionWS - _RVGridCentre.xyz;
                float2 p = axis == 0 ? local.zy : axis == 1 ? local.xz : local.xy;
                float2 perPixel = fwidth(p);
                float pixel = max(max(perPixel.x, perPixel.y), 1e-6);
                float cell = max(_RVGridLook.z, 1e-4);
                // Lines closer than 8 pixels fade away, gone at 4 — measured where the plane is most
                // foreshortened. Nearer than that, one-pixel lines beat against the pixel rows and a
                // second, false grid appears over the real one (moiré). Three sets, each ten times
                // the last, so that something is left however far out the view is.
                float minorSeen = saturate((cell / pixel - 4.0) / 4.0);
                float majorSeen = saturate((10.0 * cell / pixel - 4.0) / 4.0);
                float grandSeen = saturate((100.0 * cell / pixel - 4.0) / 4.0);
                float lines = Lines(p, perPixel, cell) * 0.45 * minorSeen;
                lines = max(lines, Lines(p, perPixel, cell * 10.0) * lerp(0.45, 1.0, minorSeen) * majorSeen);
                lines = max(lines, Lines(p, perPixel, cell * 100.0) * grandSeen);
                // Seen nearly edge-on the lines crowd into a smear: faint there, but still drawn.
                float3 normal = axis == 0 ? float3(1, 0, 0) : axis == 1 ? float3(0, 1, 0) : float3(0, 0, 1);
                float3 toEye = unity_OrthoParams.w > 0.5 ? -UNITY_MATRIX_V[2].xyz : normalize(_WorldSpaceCameraPos - input.positionWS);
                float facing = abs(dot(normal, toEye));
                float slant = saturate(0.15 + 3.0 * facing);
                float edge = 1.0 - smoothstep(0.6, 1.0, max(abs(p.x), abs(p.y)) / max(_RVGridLook.y, 1e-3));
                float alpha = lines * slant * edge * _RVGridLook.x;
                if (_RVGlass.x > 0.5)
                {
                    float nearest = LOAD_TEXTURE2D(_RVGlassNearest, RVInsidePixel(input.positionWS)).r;
                    float mine = dot(input.positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz);
                    // (Not at all through a detector made solid: its Opacity at full.)
                    if (mine > nearest + 4e-6 * abs(nearest) + 5e-4) alpha *= lerp(RV_GRID_BEHIND_GLASS, 1.0, saturate(_RVGlassClear)) * (1.0 - saturate(_RVGlassSolid)); // and plain behind one not shown
                }
                // Behind what the cuts removed, where its outline is drawn: fainter, so that the dashed
                // outline is told from the grid's lines and the place of what was removed reads as one.
                if (_RVGhost.x > 0.5)
                {
                    float3 removed = LOAD_TEXTURE2D(_RVGhostImage, RVInsidePixel(input.positionWS)).rgb;
                    if (removed.y > 0.5 && RVRayTo(input.positionWS).t > removed.x) alpha *= RV_GRID_BEHIND_REMOVED;
                }
                if (alpha < 0.002) discard;
                return half4(0.62, 0.66, 0.72, alpha);
            }
            ENDHLSL
        }
    }
}
