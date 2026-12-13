Shader "Colony/SilverDust"
{
    Properties
    {
        _Phase ("Fraction of lifetime elapsed, negative for preview", Float) = -1
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ColonyFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Phase;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 uv : TEXCOORD1;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float3 pos = TransformObjectToWorld(v.positionOS);
                float rise = saturate(_Phase * 9.0);
                float dome = saturate(1.0 - dot(v.uv.xy, v.uv.xy));
                float curl = ColonyValueNoise(pos.xz * 0.63 + _Phase * float2(1.4, -2.0));
                pos.y += v.uv.z * (0.25 + 1.65 * rise) * dome * (0.65 + 0.7 * curl);
                o.positionCS = TransformWorldToHClip(pos);
                o.positionWS = pos;
                o.uv = v.uv;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float r = length(i.uv.xy);
                clip(1.0 - r);
                float visibility = 1.0 - SampleColonyFogFactor(i.positionWS);
                float rim = smoothstep(0.934, 0.96, r);
                if (_Phase < 0.0)
                {
                    float stripe = step(0.58, frac((i.positionWS.x + i.positionWS.z) * 1.25));
                    float3 amber = lerp(float3(1.0, 0.23, 0.02), float3(1.0, 0.77, 0.08), rim);
                    return half4(amber, visibility * (0.08 + 0.1 * stripe + 0.8 * rim));
                }

                float layer = i.uv.z;
                float2 p = i.positionWS.xz * 0.87 + float2(layer, -layer * 1.7);
                float2 drift = _Phase * float2(1.9, -1.3);
                float n = ColonyValueNoise(p + drift) * 0.65
                        + ColonyValueNoise(p * 2.7 - drift * 1.4) * 0.35;
                float haze = (1.0 - smoothstep(0.48, 1.0, r + layer * 0.16 - n * 0.13));
                float density = haze * (0.09 + n * 0.39) * (1.0 - smoothstep(0.58, 1.0, _Phase));
                float3 silver = lerp(float3(0.17, 0.115, 0.26), float3(0.9, 0.84, 1.0), saturate(n + layer * 0.25));
                // Keep the boundary legible until movement is allowed again.
                float edge = (layer < 0.01) ? rim : 0.0;
                return half4(lerp(silver, float3(0.95, 0.44, 1.0), edge), visibility * (density + 0.78 * edge));
            }
            ENDHLSL
        }
    }
}
