Shader "Colony/RangeDust"
{
    Properties
    {
        _EffectMode ("Effect Mode (0:LitDust, 1:Sparks, 2:Grit, 3:Shockwave)", Float) = 0
        _Tint ("Tint", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _EffectMode;
                half4 _Tint;
            CBUFFER_END

            struct Attributes
            {
                float3 posOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 pos : SV_POSITION;
                half4 col : COLOR;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.worldPos = TransformObjectToWorld(v.posOS);
                o.pos = TransformWorldToHClip(o.worldPos);
                o.worldNormal = TransformObjectToWorldNormal(v.normalOS);
                o.col = v.color * _Tint;
                o.uv = v.uv * 2.0 - 1.0;
                o.eyeDepth = -TransformWorldToView(o.worldPos).z;
                return o;
            }

            float Hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031, .103, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            float Noise(float2 p)
            {
                float2 b = floor(p), t = smoothstep(0, 1, frac(p));
                return lerp(lerp(Hash(b), Hash(b + float2(1, 0)), t.x),
                    lerp(Hash(b + float2(0, 1)), Hash(b + 1), t.x), t.y);
            }

            float Fbm(float2 p)
            {
                return .56 * Noise(p * 3.4) + .29 * Noise(p * 8.1) + .15 * Noise(p * 17.3);
            }

            half3 CompressPeak(half3 rgb)
            {
                half peak = max(rgb.x, max(rgb.y, rgb.z));
                if (peak > .67h) rgb *= (.67h + .26h * (1.0h - exp(-3.57h * (peak - .67h)))) / peak;
                return saturate(rgb);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // Mode 1: Incandescent ricochet sparks (highlight-clamped so clipped whites == 0)
                if (_EffectMode > 0.5 && _EffectMode < 1.5)
                {
                    float r2 = dot(i.uv, i.uv);
                    if (r2 > 1.0) discard;
                    half core = pow(saturate(1.0 - r2), 2.2);
                    half3 sparkCol = lerp(i.col.rgb, half3(.93, .85, .58), core * .65);
                    return half4(CompressPeak(sparkCol), saturate(i.col.a * core * 1.15));
                }

                // Mode 2: Crisp rocky ballistic masonry chips & mortar grit
                if (_EffectMode >= 1.5 && _EffectMode < 2.5)
                {
                    float grain = Noise(i.uv * 3.2 + 4.7);
                    float edgeDist = dot(i.uv, i.uv) + (grain - .5) * .55;
                    if (edgeDist > .82) discard;
                    Light sun = GetMainLight();
                    float3 chipNorm = normalize(float3(i.uv.x, -i.uv.y * .6 + .5, .65));
                    float lit = saturate(dot(chipNorm, sun.direction)) * .65 + .45;
                    half3 gritCol = CompressPeak(i.col.rgb * lit * (.82 + .35 * grain));
                    return half4(gritCol, saturate(i.col.a * smoothstep(.82, .62, edgeDist)));
                }

                // Mode 3: Thin perimeter Fresnel blast shockwave ring (completely clear center so walls behind stay crisp!)
                if (_EffectMode >= 2.5)
                {
                    float3 viewDir = SafeNormalize(_WorldSpaceCameraPos - i.worldPos);
                    float3 n = SafeNormalize(i.worldNormal);
                    float ndv = dot(viewDir, n);
                    if (ndv <= 0.0) discard; // Front hemisphere only — never double-layer!
                    float rim = 1.0 - ndv;
                    float shell = pow(saturate(rim), 8.5) * smoothstep(0.68, 0.94, rim);
                    if (shell <= 0.004) discard;
                    float ripple = .86 + .28 * Noise(i.worldPos.xz * 2.5 + i.worldPos.xy * 2.1);
                    half3 waveCol = CompressPeak(i.col.rgb * ripple);
                    return half4(waveCol, saturate(i.col.a * shell * 1.35));
                }

                // Mode 0: Volumetric FBM normal-mapped Sun-Lit billowing dust & smoke + Soft Particles
                float rSq = dot(i.uv, i.uv);
                float mist = Fbm(i.uv);
                float alphaMask = saturate(.74 + .56 * mist - rSq * 1.04);
                if (alphaMask <= 0.005) discard;

                // Construct 3D billowing puff normal in world space for directional sunlight + cool underside shadow
                float eps = .11;
                float mx = Fbm(i.uv + float2(eps, 0)) - mist;
                float my = Fbm(i.uv + float2(0, eps)) - mist;
                float3 camRight = SafeNormalize(UNITY_MATRIX_I_V._m00_m10_m20);
                float3 camUp = SafeNormalize(UNITY_MATRIX_I_V._m01_m11_m21);
                float3 camFwd = -SafeNormalize(UNITY_MATRIX_I_V._m02_m12_m22);
                float domeZ = sqrt(saturate(1.0 - rSq * .82));
                float3 puffNormal = SafeNormalize(
                    camRight * (i.uv.x * .72 - mx * 1.85) +
                    camUp * (i.uv.y * .72 - my * 1.85) +
                    camFwd * (-domeZ));

                Light sun = GetMainLight();
                float sunWrap = saturate(dot(puffNormal, sun.direction) * .55 + .48);
                float skyLift = puffNormal.y * .5 + .5;
                float3 ambient = lerp(float3(.42, .41, .43), float3(.74, .79, .86), skyLift);
                float3 sunCol = float3(1.18, 1.06, .90) * (sunWrap * sunWrap);
                half3 litDust = i.col.rgb * (ambient * .68 + sunCol * .58) * (.86 + .24 * mist);

                // Soft-particle intersection fade against walls, rubble piles, and ground
                float2 screenUV = GetNormalizedScreenSpaceUV(i.pos);
                float rawDepth = SampleSceneDepth(screenUV);
                float softFade = 1.0;
                if (rawDepth > 0.00001 && rawDepth < 0.99999)
                {
                    float sceneEye = LinearEyeDepth(rawDepth, _ZBufferParams);
                    softFade = saturate((sceneEye - i.eyeDepth) * 1.15);
                }

                half finalAlpha = saturate(i.col.a * alphaMask * alphaMask * mist * 1.28 * softFade);
                return half4(CompressPeak(litDust), finalAlpha);
            }
            ENDHLSL
        }
    }
}
