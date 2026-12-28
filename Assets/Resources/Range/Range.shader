Shader "Colony/Range"
{
    Properties
    {
        _Brick ("Brick", 2D) = "white" {}
        _Slabs ("Slabs", 2D) = "white" {}
        _Concrete ("Concrete", 2D) = "white" {}
        _Roof ("Roof", 2D) = "white" {}
        _Metal ("Metal", 2D) = "white" {}
        _Door ("Painted steel door", 2D) = "white" {}
        _Glass ("Glass", 2D) = "white" {}
        _Grime ("Weather mask", 2D) = "black" {}
        _Weather ("Intensity, variation, phase, mirror", Vector) = (1,0,0,1)
        _Tint ("Tint", Color) = (1,1,1,1)
        _Mode ("Surface mode", Float) = 0
        _GroundY ("Ground height", Float) = 500
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ RANGE_RUBBLE
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #include "RangeGeometry.hlsl"

            sampler2D _Brick, _Slabs, _Concrete, _Roof, _Metal, _Glass, _Door, _Grime;
            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float4 _Weather;
                half _Mode;
                float _GroundY;
            CBUFFER_END

            float _GroundMarkCount;
            float4 _GroundMarks[32];    // xyz: worldPos, w: radius
            float4 _GroundMarkMeta[32]; // x: scorch, y: dustHalo

            struct Varyings
            {
                float4 clipPos : SV_POSITION;
                float3 pos : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 uv : TEXCOORD2;
                float2 weather : TEXCOORD3;
                float3 source : TEXCOORD4;
                float3 rubbleInfo : TEXCOORD5;
                half4 tint : COLOR;
            };

            Varyings Vert(InputVertex input)
            {
                Varyings o = (Varyings)0;
                SurfacePoint p = ReadPoint(input);
                if (p.culled)
                {
                    o.clipPos = float4(0, 0, 0, 0);
                    return o;
                }
                o.pos = p.pos;
                o.source = p.source;
                o.clipPos = TransformWorldToHClip(o.pos);
                o.normal = p.normal;
                o.uv = p.uv;
                o.tint = p.tint;
                o.rubbleInfo = p.rubbleInfo;
                int chart = (int)round(p.tint.a * 255.0);
                o.weather = WeatherUV(p.source, chart);
                if (chart == 1 || chart == 2 || chart == 7)
                    o.weather.x = (o.weather.x - 1.0 / 3.0) * _Weather.w + 1.0 / 3.0;
                return o;
            }

            float gridLine(float2 p, float thickness)
            {
                float2 d = abs(frac(p + .5) - .5);
                float2 w = max(fwidth(p), .0001);
                float2 g = saturate((thickness - d) / w + .5) * saturate(thickness * 3 / w);
                return max(g.x, g.y);
            }

            float Hash31(float3 p)
            {
                p = frac(p * float3(.1031, .1030, .0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            // Procedural sparse jagged fracture lines (broken open so they never form closed cobblestone cells).
            float CrackMask(float3 p)
            {
                float3 q1 = p * 2.6;
                float3 cell = floor(q1);
                float3 f = frac(q1);
                float minD1 = 8.0, minD2 = 8.0;
                [unroll]
                for (int z = -1; z <= 1; z++)
                {
                    [unroll]
                    for (int y = -1; y <= 1; y++)
                    {
                        [unroll]
                        for (int x = -1; x <= 1; x++)
                        {
                            float3 nb = float3(x, y, z);
                            float3 id = cell + nb;
                            float3 jitter = float3(Hash31(id), Hash31(id + 17.3), Hash31(id + 41.7));
                            float3 r = nb + jitter - f;
                            float d = dot(r, r);
                            if (d < minD1) { minD2 = minD1; minD1 = d; }
                            else if (d < minD2) { minD2 = d; }
                        }
                    }
                }
                float edge = sqrt(minD2) - sqrt(minD1);
                float fine = tex2D(_Concrete, p.xy * 2.3 + p.zy * 1.7).r;
                float gate = tex2D(_Concrete, p.xz * 0.42 + p.xy * 0.37).r;
                edge += (fine - 0.5) * 0.13;
                float lineMask = 1.0 - smoothstep(0.003, 0.024, abs(edge));
                return lineMask * smoothstep(0.44, 0.68, gate);
            }

            void EvaluateBlastDamage(float3 sourcePos, float vertexWear, out float crackFactor, out float scorchFactor, out float dustFactor)
            {
                crackFactor = saturate(vertexWear * 1.15);
                scorchFactor = 0.0;
                dustFactor = saturate(vertexWear * 0.30);

                int impactCount = (int)_ImpactCount;
                for (int k = 0; k < impactCount && k < MAX_HOUSE_IMPACTS; k++)
                {
                    float4 imp = _Impacts[k];
                    float3 delta = sourcePos - imp.xyz;
                    float r = max(0.15, imp.w);
                    float d2 = dot(delta, delta);
                    if (d2 >= r * r) continue;

                    float normD = sqrt(d2) / r;
                    float falloff = 1.0 - normD;
                    float4 meta = _ImpactMeta[k];
                    scorchFactor = max(scorchFactor, meta.x * smoothstep(0.88, 0.08, normD));
                    crackFactor = max(crackFactor, meta.y * smoothstep(0.75, 0.15, normD));
                    dustFactor = max(dustFactor, (meta.x * 0.42 + 0.28) * falloff);
                }
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv.xy;
                float3 n = SafeNormalize(i.normal);
                half3 col = _Tint.rgb;
                int mat = (int)round(i.uv.z);
                float wear = i.uv.w;

                if (_Mode == 1)
                {
                    float2 p = i.pos.xz;
                    half n1 = tex2D(_Concrete, p * .45).r;
                    half n2 = tex2D(_Concrete, p * .078).r;
                    col = tex2D(_Concrete, p * .45).rgb * half3(.69, .75, .79);
                    col *= .74 + n2 * 1.25;
                    col *= 1 - .25 * gridLine(p, .009);
                    col += gridLine(p / 5, .003) * half3(.09, .093, .083);

                    // Ground blast scorch craters & masonry dust blanket under collapsed walls
                    float groundScorch = 0.0, groundDust = 0.0;
                    int markCount = (int)_GroundMarkCount;
                    for (int m = 0; m < markCount && m < 32; m++)
                    {
                        float4 gm = _GroundMarks[m];
                        float2 d = p - gm.xz;
                        float r = max(0.3, gm.w);
                        float d2 = dot(d, d);
                        if (d2 >= r * r) continue;
                        float nd = sqrt(d2) / r;
                        float noiseMod = 0.72 + 0.55 * n1;
                        groundScorch = max(groundScorch, _GroundMarkMeta[m].x * smoothstep(0.72, 0.06, nd) * noiseMod);
                        groundDust = max(groundDust, _GroundMarkMeta[m].y * smoothstep(1.0, 0.18, nd) * (0.78 + 0.42 * n2));
                    }
                    col = lerp(col, half3(.59, .54, .46) * (.78 + .4 * n1), saturate(groundDust * .72));
                    col = lerp(col, half3(.09, .085, .08), saturate(groundScorch * .84));

                    float edge = max(abs(p.x), abs(p.y));
                    col = lerp(col, half3(.67, .35, .095), (1 - smoothstep(.04, .09, abs(edge - 54))) * step(.45, frac((p.x + p.y) * .5)));
                }
                else if (_Mode == 2) return half4(saturate(col), 1);
                else if (_Mode == 4)
                {
                    if (frac((floor(i.clipPos.x) + floor(i.clipPos.y)) * .5) < .25) discard;
                    return half4(col * (.66 + .34 * abs(n.y)), 1);
                }
                else
                {
                    col = i.tint.rgb;
                    if (mat == 0 || mat == 8)
                    {
                        float2 du = ddx(uv), dv = ddy(uv);
                        float2 brick = frac(uv);
                        float2 crop = float2(.98, .24);
                        col *= tex2Dgrad(_Brick, brick * crop + float2(.01, .0158), du * crop, dv * crop).rgb;
                        float2 bevel = min(brick, 1 - brick) * float2(4, 1);
                        float a = min(bevel.x, bevel.y);
                        float aa = max(.01, max(fwidth(uv.x) * 4, fwidth(uv.y)));
                        float seam = saturate((.045 - a) / aa + .5) * saturate(.22 / aa);
                        col *= 1 - .63 * seam;
                        col += .024 * saturate(1 - abs(a - .06) * 65) * saturate(.08 / aa);
                    }
                    else if (mat == 1) col *= tex2D(_Slabs, uv).rgb;
                    else if (mat == 2) col *= tex2D(_Concrete, uv).rgb;
                    else if (mat == 3) col *= tex2D(_Roof, uv).rgb;
                    else if (mat == 4) col *= tex2D(_Metal, uv).rgb;
                    else if (mat == 5) col *= tex2D(_Glass, uv).rgb;
                    else if (mat == 10) col *= tex2D(_Door, uv).rgb;
                    else if (mat == 6)
                    {
                        bool wood = col.r > col.b;
                        half grain = tex2D(_Concrete, uv * (wood ? float2(3, .18) : float2(.45, 1.8))).r;
                        half3 base = wood ? half3(.28, .155, .069) : half3(.33, .102, .036);
                        col = lerp(col, base, smoothstep(.115, .30, grain));
                    }
                    else if (mat == 7) col *= tex2D(_Brick, uv).rgb;
                    else if (mat == 9)
                    {
                        // Textured broken brick/concrete edge with dusty mortar residue (retaining real material texture!)
                        float2 brick = frac(uv);
                        float2 crop = float2(.98, .24);
                        half3 brickTex = i.tint.rgb * tex2D(_Brick, brick * crop + float2(.01, .0158)).rgb;
                        float lumaB = dot(brickTex, float3(.2126, .7152, .0722));
                        brickTex = max(0, lerp(lumaB.xxx, brickTex, 1.45) * 1.26 - .038);
                        half3 conc = tex2D(_Concrete, uv * .85).rgb;
                        half grit = tex2D(_Concrete, uv * 3.4).r;
                        half3 mortar = half3(.56, .54, .50) * (.72 + .52 * conc.r) * (.85 + .30 * grit);
                        float mortarMask = smoothstep(.42, .68, grit);
                        col = lerp(brickTex, mortar, mortarMask * .38);
                    }

                    if (mat == 0 || mat == 7 || mat == 8)
                    {
                        float luma = dot(col, float3(.2126, .7152, .0722));
                        col = max(0, lerp(luma.xxx, col, 1.55) * 1.32 - .043);
                    }

                    // Exclude horizontal concrete floor slabs (mat == 1) from vertical XY facade grime projection
                    // so slabs keep full 2D HM10_Slabs texture without 1D horizontal streaks.
                    if (i.tint.a > 0 && mat != 1 && mat != 5 && mat != 6 && mat != 10)
                    {
                        float2 w = i.weather;
                        float variation = saturate(_Weather.y * 5);
                        float streak = sin(w.x * 67 + w.y * 3 + _Weather.z * 19);
                        float patch = sin(w.x * 21 - w.y * 9 + _Weather.y * 16);
                        w.x += variation * .0014 * patch;
                        float dirt = tex2D(_Grime, w).r * _Weather.x;
                        dirt *= 1 + variation * (.32 * streak + .18 * patch);
                        col *= lerp(1.0, float3(.105, .084, .057), saturate(dirt));
                    }

                    #if !defined(RANGE_RUBBLE)
                    // Procedural pre-fracture cracks, blast dust & carbon scorch marks on the standing house rim.
                    // Detached rubble (bricks & concrete slabs) preserves its exact house texture without flat soot tinting!
                    if (mat != 5 && ((int)_ImpactCount > 0 || wear > 0.02))
                    {
                        float crackF, scorchF, blastDustF;
                        EvaluateBlastDamage(i.source, wear, crackF, scorchF, blastDustF);
                        if (crackF > 0.06)
                        {
                            float cm = CrackMask(i.source);
                            float activeCrack = cm * smoothstep(0.08, 0.72, crackF);
                            col = lerp(col, half3(.58, .54, .47), saturate(activeCrack * .30));
                            col *= 1.0 - saturate(activeCrack * activeCrack * .78);
                        }
                        if (blastDustF > 0.02)
                        {
                            half dustTex = tex2D(_Concrete, i.source.xy * 1.4 + i.source.zy * 1.1).r;
                            col = lerp(col, half3(.64, .56, .43), saturate(blastDustF * (.08 + .13 * dustTex)));
                        }
                        if (scorchF > 0.01)
                        {
                            half sootNoise = tex2D(_Concrete, i.source.xy * .95 - i.source.zy * 1.25).r;
                            float soot = saturate(scorchF * (.45 + .68 * sootNoise));
                            col = lerp(col, half3(.085, .075, .065), soot * .68);
                        }
                    }
                    #endif
                }

                Light sun = GetMainLight(TransformWorldToShadowCoord(i.pos));
                float3 ambient = lerp(float3(.21, .19, .17), float3(.64, .74, .87), n.y * .5 + .5);

                // Ground-contact Ambient Occlusion tucked into the base crease (leaving sunlit top brick faces vibrant)
                float contactAO = 1.0;
                #if defined(RANGE_RUBBLE)
                {
                    float hGround = i.rubbleInfo.x;
                    float crease = saturate(1.0 - max(0.0, n.y) * 1.15);
                    contactAO = lerp(1.0 - 0.34 * crease, 1.0, smoothstep(0.0, 0.14, hGround));
                }
                #endif

                float3 directSun = float3(1.39, 1.245, 1.025) * saturate(dot(n, sun.direction)) * saturate(sun.shadowAttenuation);

                // Dynamic transient blast flash lights illuminating rooms & flying debris
                float3 addLight = 0;
                #if defined(_ADDITIONAL_LIGHTS)
                uint lightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < lightCount; ++li)
                {
                    Light l = GetAdditionalLight(li, i.pos);
                    float ndl = saturate(dot(n, l.direction)) * 0.75 + 0.25;
                    addLight += l.color * (l.distanceAttenuation * ndl);
                }
                #endif

                float3 rgb = col * (ambient * contactAO + directSun + addLight);

                if (_Mode == 0 && mat == 5)
                {
                    float3 viewDir = SafeNormalize(_WorldSpaceCameraPos - i.pos);
                    float3 refl = reflect(-viewDir, n);
                    float fresnel = pow(1.0 - saturate(dot(viewDir, abs(n))), 3.0);
                    rgb += float3(.065, .135, .195) * (smoothstep(-.26, .55, refl.y) + fresnel * .65);
                    // Crisp sunlight glint on spinning shattered glass shards
                    float spec = pow(saturate(dot(refl, sun.direction)), 28.0) * saturate(sun.shadowAttenuation);
                    rgb += float3(.42, .40, .35) * spec;
                    rgb *= .68 + .32 * smoothstep(.0, .08, min(min(uv.x, 1 - uv.x), min(uv.y, 1 - uv.y)));
                }

                // Compress highlights without washing out midtones or clipping individual channels (< 0.95 -> 0 clipped whites).
                float peak = max(rgb.x, max(rgb.y, rgb.z));
                if (peak > .67) rgb *= (.67 + .28 * (1 - exp(-3.57 * (peak - .67)))) / peak;
                return half4(saturate(rgb), 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Shadow
            #pragma fragment Depth
            #pragma multi_compile_local _ RANGE_RUBBLE
            #include "RangeGeometry.hlsl"
            float3 _LightDirection;
            float4 Shadow(InputVertex input) : SV_POSITION
            {
                SurfacePoint p = ReadPoint(input);
                if (p.culled) return float4(0, 0, 0, 0);
                #if defined(RANGE_RUBBLE)
                // Distance shadow culling: tiny chips, single bricks & shards (< 0.175m) skip shadow cascades beyond 26m
                if (p.rubbleInfo.z < 0.175)
                {
                    float3 toCam = p.pos - _WorldSpaceCameraPos;
                    if (dot(toCam, toCam) > 26.0 * 26.0) return float4(0, 0, 0, 0);
                }
                #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(p.pos, p.normal, _LightDirection)));
            }
            half4 Depth() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVertex
            #pragma fragment Depth
            #pragma multi_compile_local _ RANGE_RUBBLE
            #include "RangeGeometry.hlsl"
            float4 DepthVertex(InputVertex input) : SV_POSITION
            {
                SurfacePoint p = ReadPoint(input);
                if (p.culled) return float4(0, 0, 0, 0);
                return TransformWorldToHClip(p.pos);
            }
            half4 Depth() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
