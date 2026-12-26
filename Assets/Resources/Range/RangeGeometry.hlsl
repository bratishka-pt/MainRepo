#ifndef RANGE_GEOMETRY
#define RANGE_GEOMETRY
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

struct SurfacePoint
{
    float3 pos;
    float3 normal;
    float3 uv;
    float4 tint;
};

#if defined(RANGE_RUBBLE)
struct Shape
{
    float3 offset; int group;
    float3 sizeOrNormal; int material;
    float4 color;
    float2 uv; float2 padding;
};
struct Pose { float3 position; float padding; float4 rotation; };
StructuredBuffer<Shape> _Boxes, _Details;
StructuredBuffer<Pose> _Poses;
int _BoxVertices;

struct InputVertex { uint id : SV_VertexID; };

float3 RotatePoint(float3 p, float4 q)
{
    return p + 2.0 * cross(q.xyz, cross(q.xyz,p) + q.w*p);
}

SurfacePoint ReadPoint(InputVertex input)
{
    SurfacePoint o;
    uint id = input.id;
    Shape s;
    if (id < (uint)_BoxVertices)
    {
        s = _Boxes[id / 36];
        uint face = (id / 6) % 6;
        uint corner = id % 6;
        float2 uv = float2(corner==1 || corner==2 || corner==4, corner==2 || corner>=4);
        float3 n = (face < 2) ? float3(1,0,0) : (face < 4 ? float3(0,1,0) : float3(0,0,1));
        n *= (face & 1) ? -1 : 1;
        float3 v = face < 2 || face >= 4 ? float3(0,1,0) : float3(0,0,-1);
        float3 u = cross(v,n);
        float3 size = s.sizeOrNormal;
        s.offset += (n + u*(2*uv.x-1) + v*(2*uv.y-1)) * (.5*size);
        s.sizeOrNormal = n;
        s.uv = s.material == 0 ? uv : uv*float2(dot(abs(u),size),dot(abs(v),size));
    }
    else s = _Details[id - (uint)_BoxVertices];

    Pose pose = _Poses[s.group];
    o.pos = pose.position + RotatePoint(s.offset,pose.rotation);
    o.normal = RotatePoint(s.sizeOrNormal,pose.rotation);
    o.uv = float3(s.uv,s.material);
    o.tint = s.color;
    return o;
}
#else
struct InputVertex
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float3 uv : TEXCOORD0;
    half4 color : COLOR;
};

SurfacePoint ReadPoint(InputVertex input)
{
    SurfacePoint o;
    o.pos = TransformObjectToWorld(input.position);
    o.normal = TransformObjectToWorldNormal(input.normal);
    o.uv = input.uv;
    o.tint = input.color;
    return o;
}
#endif
#endif
