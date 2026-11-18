// Writes, for each pixel, how far the nearest surface is from a plane, and whether that surface's
// normal faces the viewer. Used only to compare what RootView draws with a reference ray cast made
// by ROOT; never part of a picture.
//
// The view and projection come in as material properties, not from Unity's camera state. That
// state belongs to whichever camera rendered last: with the Scene view open, the built-in matrices
// are the Scene view's the moment it repaints, and a probe that trusted them silently rendered the
// Scene view's perspective instead of the reference camera. Nothing implicit is read here.
//
// Culling is off on purpose: the nearest surface wins by depth test alone, so the image does not
// depend on triangle winding. Winding is checked separately, through the normal (blue channel):
// on a closed solid the nearest surface must face the viewer.
Shader "Hidden/RootView/DepthProbe"
{
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _ProbeOrigin;            // a point on the plane distances are measured from, world space
            float4 _ProbeForward;           // unit viewing direction, world space
            float4x4 _ProbeObjectToWorld;   // the detector object's transform
            float4x4 _ProbeViewProjection;  // world to clip, already adjusted for this graphics API

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 normal : TEXCOORD1;
            };

            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL)
            {
                v2f o;
                float4 world = mul(_ProbeObjectToWorld, float4(vertex.xyz, 1));
                o.pos = mul(_ProbeViewProjection, world);
                o.world = world.xyz;
                // The detector object is placed, never sheared, so its matrix serves for normals too.
                o.normal = mul((float3x3)_ProbeObjectToWorld, normal);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float distance = dot(i.world - _ProbeOrigin.xyz, _ProbeForward.xyz);
                // Smooth-shaded normals lean up to half a facet past edge-on at a cylinder's limb, so
                // a grazing normal is not evidence of anything. An inside-out triangle faces fully
                // away (a dot product near +1); 0.25 is about 14 degrees past edge-on.
                float facing = dot(normalize(i.normal), _ProbeForward.xyz) < 0.25 ? 1 : 0;
                return float4(distance, 1, facing, 1);
            }
            ENDCG
        }
    }
}
