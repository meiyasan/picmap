// The items of a Picmap map: a texture times the mesh's colour, with the blending chosen by the viewer
// (plain, glow: light adds up where items pile up, lighten: of two pictures the brighter pixel shows).
// One unlit pass, so it draws in the built-in and in the scriptable render pipelines alike.
Shader "Hidden/Picmap/Points"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Src ("Source factor", Float) = 5
        _Dst ("Destination factor", Float) = 10
        _Op ("Blend operation", Float) = 0
        _Cull ("Cull", Float) = 0
        _ZWrite ("Write depth", Float) = 0
        _Gain ("Gain per colour", Vector) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend [_Src] [_Dst]
            BlendOp [_Op]
            ZWrite [_ZWrite]
            Cull [_Cull]

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Gain;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 col : COLOR;
            };

            v2f vert(appdata_full v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.col = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                c.rgb = saturate(c.rgb * _Gain.rgb);
                return c * i.col;
            }
            ENDCG
        }
    }
}
