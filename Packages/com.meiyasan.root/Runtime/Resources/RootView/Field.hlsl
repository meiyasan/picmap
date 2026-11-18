// What the field's shaders share: the field itself, as the pictures it is handed over in, and its
// strength at a point of the DETECTOR's frame (cm). A map symmetric about the axis is an (r, z)
// picture with one texel per grid point; any other field is a box of samples.
#ifndef ROOTVIEW_FIELD_INCLUDED
#define ROOTVIEW_FIELD_INCLUDED

TEXTURE2D(_RVFieldMap);
TEXTURE3D(_RVFieldMap3D);
TEXTURE2D(_RVPalette);
SAMPLER(sampler_linear_clamp);
float4x4 _RVFieldWorldToDetector;
float4 _RVFieldMap_TexelSize; // zw: its size in texels
float4 _RVFieldGrid;   // (r, z) map: r of the first and last grid points, z of the first and last, cm
float4 _RVFieldBoxMin; // the box that is walked, detector frame, cm
float4 _RVFieldBoxMax;
float4 _RVFieldOrigin; // xyz: where the map's own origin is, cm; w: what multiplies the map
float4 _RVFieldLook;   // x: opacity   y: the fraction of full scale below which nothing is drawn   z: full scale, tesla


// The field's strength at a point of the detector's frame, tesla.
float Strength(float3 p)
{
#if defined(RV_FIELD_3D)
    float3 uvw = (p - _RVFieldBoxMin.xyz) / (_RVFieldBoxMax.xyz - _RVFieldBoxMin.xyz);
    if (any(uvw < 0) || any(uvw > 1)) return 0;
    return SAMPLE_TEXTURE3D_LOD(_RVFieldMap3D, sampler_linear_clamp, uvw, 0).r;
#else
    float3 q = p - _RVFieldOrigin.xyz;
    float r = length(q.xy);
    if (r > _RVFieldGrid.y || q.z < _RVFieldGrid.z || q.z > _RVFieldGrid.w) return 0;
    // A texel's centre is a grid point: the first at half a texel, the last half a texel from the end.
    float2 size = _RVFieldMap_TexelSize.zw;
    float2 along = float2((r - _RVFieldGrid.x) / max(_RVFieldGrid.y - _RVFieldGrid.x, 1e-6), (q.z - _RVFieldGrid.z) / max(_RVFieldGrid.w - _RVFieldGrid.z, 1e-6));
    float2 uv = (along * (size - 1) + 0.5) / size;
    return SAMPLE_TEXTURE2D_LOD(_RVFieldMap, sampler_linear_clamp, uv, 0).r * _RVFieldOrigin.w;
#endif
}

#endif
