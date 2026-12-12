Shader "Colony/WaterAridFog"
{
    Properties
    {
        _BaseColor("Water Color", Color) = (0.21, 0.34, 0.38, 0.86)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "ColonyFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = pos.positionCS;
                output.positionWS = pos.positionWS;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 posWS = input.positionWS;
                float fog = SampleColonyFogFactor(posWS);
                if (fog >= 0.998)
                    return half4((half3)_ColonyFogColor.rgb, 1.0h);

                float t = _Time.y * 0.7;
                float ripple = ColonyValueNoise(posWS.xz * 0.55 + float2(t, -t * 0.6));
                float3 nWS = normalize(float3((ripple - 0.5) * 0.14, 1.0, (ripple - 0.5) * 0.14));

                Light mainLight = GetMainLight(TransformWorldToShadowCoord(posWS));
                float3 viewDir = normalize(_WorldSpaceCameraPos - posWS);
                float3 halfVec = normalize(mainLight.direction + viewDir);
                half spec = pow(saturate(dot(nWS, halfVec)), 48.0h) * 0.45h * mainLight.shadowAttenuation;
                half ndotl = saturate(dot(nWS, mainLight.direction));

                half3 lit = _BaseColor.rgb * (0.45h + 0.55h * ndotl * mainLight.color) + mainLight.color * spec;
                half3 finalColor = lerp(lit, (half3)_ColonyFogColor.rgb, (half)fog);
                half finalAlpha = lerp(_BaseColor.a, 1.0h, (half)fog);
                return half4(finalColor, finalAlpha);
            }
            ENDHLSL
        }
    }
}
