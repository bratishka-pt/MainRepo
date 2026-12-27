#ifndef RANGE_GEOMETRY
#define RANGE_GEOMETRY
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#define MAX_HOUSE_IMPACTS 16

float _ImpactCount;
float4 _Impacts[MAX_HOUSE_IMPACTS];    // xyz: local house pos, w: visual radius
float4 _ImpactMeta[MAX_HOUSE_IMPACTS]; // x: scorch, y: cracks, z: dent, w: active

struct SurfacePoint
{
    float3 pos;
    float3 source;
    float3 normal;
    float4 uv; // xy: uv, z: material, w: wear
    float4 tint;
    float3 rubbleInfo; // x: heightAboveGround, y: dustCoat (0..1), z: boundingRadius
    bool culled;
};

float3 ApplyBlastDent(float3 localPos, int mat)
{
    int impactCount = (int)_ImpactCount;
    if ((mat != 3 && mat != 4) || impactCount <= 0) return localPos;
    float3 dented = localPos;
    for (int k = 0; k < impactCount && k < MAX_HOUSE_IMPACTS; k++)
    {
        float dentAmt = _ImpactMeta[k].z;
        if (dentAmt <= 0.0001) continue;
        float3 delta = localPos - _Impacts[k].xyz;
        float r = max(0.2, _Impacts[k].w * 0.72);
        float d2 = dot(delta, delta);
        if (d2 >= r * r) continue;
        float w = 1.0 - sqrt(d2) / r;
        w = w * w;
        float3 pushDir = normalize(delta + float3(0.0, -0.35, 0.0));
        dented += float3(pushDir.x * 0.35, -1.0, pushDir.z * 0.35) * (dentAmt * w);
    }
    return dented;
}

#if defined(RANGE_RUBBLE)
struct PackedBox
{
    uint offsetXY;
    uint offsetZ_sizeX;
    uint sizeYZ;
    uint color;
    uint group;
    uint meta;
};

struct PackedDetail
{
    uint offsetXY;
    uint offsetZ_normX;
    uint normYZ;
    uint uvXY;
    uint color;
    uint groupAndMeta;
};

struct PackedPose
{
    float3 position;
    uint rotXY;
    uint rotZW;
    uint pivotXY;
    uint pivotZ_radius;
    uint flagsAndGround;
};

StructuredBuffer<PackedBox> _Boxes;
StructuredBuffer<uint> _VisibleFaces;
StructuredBuffer<PackedDetail> _Details;
StructuredBuffer<PackedPose> _Poses;
StructuredBuffer<uint> _PoseVisBits;
float _FaceVertices;
float _UseGpuCull;

struct InputVertex { uint id : SV_VertexID; };

float2 UnpackHalf2(uint v)
{
    return float2(f16tof32(v & 0xFFFFu), f16tof32(v >> 16));
}

float2 UnpackSnorm16x2(uint v)
{
    int ix = (int)(v << 16) >> 16;
    int iy = (int)v >> 16;
    return float2(ix, iy) * (1.0 / 32767.0);
}

float4 UnpackRGBA8(uint c)
{
    return float4(
        (c & 255u) * (1.0 / 255.0),
        ((c >> 8) & 255u) * (1.0 / 255.0),
        ((c >> 16) & 255u) * (1.0 / 255.0),
        ((c >> 24) & 255u) * (1.0 / 255.0));
}

float3 RotatePoint(float3 p, float4 q)
{
    return p + 2.0 * cross(q.xyz, cross(q.xyz, p) + q.w * p);
}

SurfacePoint ReadPoint(InputVertex input)
{
    SurfacePoint o = (SurfacePoint)0;
    uint id = input.id;
    uint group;
    float3 localOffset;
    float3 localNormal;
    float2 uv;
    int mat;
    float wear;
    float4 tint;

    uint faceVerts = (uint)_FaceVertices;
    if (id < faceVerts)
    {
        uint faceEntry = _VisibleFaces[id / 6u];
        uint boxIdx = faceEntry >> 3;
        uint face = faceEntry & 7u;
        uint corner = id % 6u;

        PackedBox b = _Boxes[boxIdx];
        group = b.group;

        float2 oxOy = UnpackHalf2(b.offsetXY);
        float2 ozSx = UnpackHalf2(b.offsetZ_sizeX);
        float2 sySz = UnpackHalf2(b.sizeYZ);
        float3 centerOff = float3(oxOy.x, oxOy.y, ozSx.x);
        float3 size = float3(ozSx.y, sySz.x, sySz.y);

        mat = (int)((b.meta >> 6) & 15u);
        wear = ((b.meta >> 16) & 255u) * (1.0 / 255.0);

        float u01 = (corner == 1u || corner == 2u || corner == 4u) ? 1.0 : 0.0;
        float v01 = (corner == 2u || corner >= 4u) ? 1.0 : 0.0;
        uv = float2(u01, v01);
        float3 n = (face < 2u) ? float3(1, 0, 0) : (face < 4u ? float3(0, 1, 0) : float3(0, 0, 1));
        n *= (face & 1u) ? -1.0 : 1.0;
        float3 v = (face < 2u || face >= 4u) ? float3(0, 1, 0) : float3(0, 0, -1);
        float3 u = cross(v, n);

        localOffset = centerOff + (n + u * (2.0 * uv.x - 1.0) + v * (2.0 * uv.y - 1.0)) * (0.5 * size);
        localNormal = n;
        if (mat == 0)
        {
            float uLen = dot(abs(u), size);
            float vLen = dot(abs(v), size);
            if (uLen < vLen) uv = uv.yx;
        }
        else
        {
            float2 scaleUv = float2(dot(abs(u), size), dot(abs(v), size));
            uv *= (mat == 9) ? scaleUv * 2.4 : scaleUv;
        }
        tint = UnpackRGBA8(b.color);
    }
    else
    {
        PackedDetail d = _Details[id - faceVerts];
        group = d.groupAndMeta & 0x3FFFFFu;
        mat = (int)((d.groupAndMeta >> 22) & 15u);
        wear = ((d.groupAndMeta >> 26) & 63u) * (1.0 / 63.0);

        float2 oxOy = UnpackHalf2(d.offsetXY);
        float2 ozNx = UnpackHalf2(d.offsetZ_normX);
        float2 nyNz = UnpackHalf2(d.normYZ);
        localOffset = float3(oxOy.x, oxOy.y, ozNx.x);
        localNormal = float3(ozNx.y, nyNz.x, nyNz.y);
        uv = UnpackHalf2(d.uvXY);
        tint = UnpackRGBA8(d.color);
    }

    PackedPose pose = _Poses[group];
    uint poseFlags = pose.flagsAndGround;
    if ((poseFlags & (1u << 16)) != 0u ||
        (_UseGpuCull > 0.5 && (_PoseVisBits[group >> 5] & (1u << (group & 31u))) == 0u))
    {
        o.culled = true;
        return o;
    }

    float4 q = normalize(float4(UnpackSnorm16x2(pose.rotXY), UnpackSnorm16x2(pose.rotZW)));
    float2 pxPy = UnpackHalf2(pose.pivotXY);
    float2 pzRad = UnpackHalf2(pose.pivotZ_radius);
    float3 origPivot = float3(pxPy.x, pxPy.y, pzRad.x);
    float hAboveGround = f16tof32(poseFlags & 0xFFFFu);
    float dustCoat = ((poseFlags >> 24) & 255u) * (1.0 / 255.0);

    o.source = origPivot + localOffset;
    float3 worldOff = RotatePoint(localOffset, q);
    o.pos = pose.position + worldOff;
    o.normal = RotatePoint(localNormal, q);
    o.uv = float4(uv, mat, wear);
    o.tint = tint;
    o.rubbleInfo = float3(max(0.0, hAboveGround + worldOff.y), dustCoat, pzRad.y);
    o.culled = false;
    return o;
}
#else
struct InputVertex
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float4 uv : TEXCOORD0;
    half4 color : COLOR;
};

SurfacePoint ReadPoint(InputVertex input)
{
    SurfacePoint o;
    int mat = (int)round(input.uv.z);
    o.source = input.position;
    float3 deformed = ApplyBlastDent(input.position, mat);
    o.pos = TransformObjectToWorld(deformed);
    o.normal = TransformObjectToWorldNormal(input.normal);
    o.uv = input.uv;
    o.tint = input.color;
    o.rubbleInfo = float3(max(0.0, input.position.y), 0.0, 1.0);
    o.culled = false;
    return o;
}
#endif

// Blender's second UV layer is projected in undeformed house space. Rebuild
// it on the simplified mesh as well as on faces exposed by a fracture.
float2 WeatherUV(float3 p, int chart)
{
    float2 coord = p.xy;
    if (chart == 2) coord.x = -.82 * p.x;
    else if (chart == 3) coord.x = p.z + 9.75;
    else if (chart == 4) coord.x = p.z - .86;
    else if (chart == 5) coord.x += .73 * (p.z + 3.375);
    else if (chart == 6) coord.y = .72 * p.z + 3.45;
    else if (chart == 7) coord.x += sign(p.x) * .19 * (p.z + 4.75);
    else if (chart == 8)
    {
        if (abs(p.x) > 5.86 && abs(p.z) < 3.76)
            coord.x = p.x > 0 ? p.z + 9.75 : p.z - .86;
        else if (p.z > 3.76) coord.x = -.82 * p.x;
    }
    return (coord + float2(7, 0)) / float2(21, 7);
}
#endif
