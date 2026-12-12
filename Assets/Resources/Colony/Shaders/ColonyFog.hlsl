#ifndef COLONY_FOG_INCLUDED
#define COLONY_FOG_INCLUDED

TEXTURE2D(_ColonyFogTex);
SAMPLER(sampler_ColonyFogTex);

float4 _ColonyFogBounds; // xy = originXZ, zw = invSizeXZ
float4 _ColonyFogColor;  // rgb = grey-violet fog color, a = enabled (1 or 0)
float4 _ColonyFogParams; // x = densityPower, y = time/billow, z = visibilityRadius, w = fadeDistance

float ColonyHash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float ColonyValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = ColonyHash21(i);
    float b = ColonyHash21(i + float2(1.0, 0.0));
    float c = ColonyHash21(i + float2(0.0, 1.0));
    float d = ColonyHash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

float SampleColonyFogFactor(float3 positionWS)
{
    if (_ColonyFogColor.a < 0.5)
        return 0.0;

    float2 uv = (positionWS.xz - _ColonyFogBounds.xy) * _ColonyFogBounds.zw;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float rawFog = SAMPLE_TEXTURE2D(_ColonyFogTex, sampler_ColonyFogTex, uv).r;
    if (rawFog <= 0.001)
        return 0.0;
    if (rawFog >= 0.995)
        return 1.0;

    // Subtle dusty billow only inside the transition band (keeps 0 inside clear zone and 1.0 opaque at 500m).
    float drift = _Time.y * 0.04;
    float wisp = ColonyValueNoise(positionWS.xz * 0.014 + float2(drift, -drift * 0.7)) - 0.5;
    float edgeMask = rawFog * (1.0 - rawFog) * 4.0;
    float shaped = saturate(rawFog + wisp * 0.14 * edgeMask);
    return pow(shaped, max(0.25, _ColonyFogParams.x));
}

half3 ApplyColonyFog(half3 litColor, float3 positionWS)
{
    float fog = SampleColonyFogFactor(positionWS);
    return lerp(litColor, (half3)_ColonyFogColor.rgb, (half)fog);
}

#endif
