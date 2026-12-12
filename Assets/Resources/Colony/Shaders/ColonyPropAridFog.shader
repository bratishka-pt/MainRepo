Shader "Colony/PropAridFog"
{
    Properties
    {
        _BaseColor("Base Color", Color) = (0.7, 0.7, 0.7, 1)
        _GrainStrength("Surface Grain", Range(0, 0.35)) = 0.0
        _UseRockTriplanar("Use Rock Triplanar PBR", Float) = 0.0
        _EmissiveBoost("Highlight Emissive Boost", Range(0, 1)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "ColonyFog.hlsl"

            // Reuse global cliff/rock PBR textures bound by ColonyTerrainSystem!
            SAMPLER(sampler_BiomeDiff3);
            TEXTURE2D(_BiomeDiff3);
            TEXTURE2D(_BiomeNorm3);
            TEXTURE2D(_BiomeRough3);
            float4 _ColonyBiomeTiling;
            float4 _ColonyQualityParams;

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _GrainStrength;
                half _UseRockTriplanar;
                half _EmissiveBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs norm = GetVertexNormalInputs(input.normalOS);
                output.positionCS = pos.positionCS;
                output.positionWS = pos.positionWS;
                output.normalWS = norm.normalWS;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = input.positionWS;
                float fog = SampleColonyFogFactor(posWS);
                if (fog >= 0.998)
                    return half4((half3)_ColonyFogColor.rgb, 1.0h);

                float3 geomN = normalize(input.normalWS);
                float3 nWS = geomN;
                half3 albedo = _BaseColor.rgb;
                half rough = 0.78h;

                if (_UseRockTriplanar > 0.5h && _ColonyBiomeTiling.w > 0.5)
                {
                    float invRock = max(0.05, _ColonyBiomeTiling.y * 1.45);
                    float3 triW = pow(abs(geomN), 4.0);
                    triW /= max(0.0001, triW.x + triW.y + triW.z);

                    float2 uvX = posWS.zy * invRock;
                    float2 uvY = posWS.xz * invRock;
                    float2 uvZ = posWS.xy * invRock;

                    half3 colX = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvX, ddx(uvX), ddy(uvX)).rgb;
                    half3 colY = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvY, ddx(uvY), ddy(uvY)).rgb;
                    half3 colZ = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvZ, ddx(uvZ), ddy(uvZ)).rgb;
                    half3 rockTex = colX * (half)triW.x + colY * (half)triW.y + colZ * (half)triW.z;

                    float normalStr = _ColonyQualityParams.z * 1.15;
                    half3 tnx = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvX, ddx(uvX), ddy(uvX)), normalStr);
                    half3 tny = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvY, ddx(uvY), ddy(uvY)), normalStr);
                    half3 tnz = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvZ, ddx(uvZ), ddy(uvZ)), normalStr);

                    float3 wnX = float3(geomN.x, tnx.y + geomN.y, tnx.x + geomN.z);
                    float3 wnY = float3(tny.x + geomN.x, geomN.y, tny.y + geomN.z);
                    float3 wnZ = float3(tnz.x + geomN.x, tnz.y + geomN.y, geomN.z);
                    nWS = normalize(wnX * triW.x + wnY * triW.y + wnZ * triW.z);

                    rough = SAMPLE_TEXTURE2D_GRAD(_BiomeRough3, sampler_BiomeDiff3, uvY, ddx(uvY), ddy(uvY)).r;
                    // Distinct darker basalt contrast so impassable 3D rocks clearly stand out from walkable ground!
                    albedo = rockTex * _BaseColor.rgb * half3(0.76h, 0.72h, 0.74h);
                }
                else if (_GrainStrength > 0.001h)
                {
                    float g = ColonyValueNoise(posWS.xz * 0.75 + posWS.y * 0.9);
                    albedo *= (half)(1.0 + (g - 0.5) * _GrainStrength * 2.0);
                }

                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndotl = saturate(dot(nWS, mainLight.direction));
                half shadow = mainLight.shadowAttenuation * mainLight.distanceAttenuation;

                half3 ambient = SampleSH(nWS) * 0.74h + half3(0.14, 0.12, 0.15);
                half3 diffuse = mainLight.color * (ndotl * shadow);
                half3 lit = albedo * (ambient + diffuse) + albedo * _EmissiveBoost;

                half3 finalColor = lerp(lit, (half3)_ColonyFogColor.rgb, (half)fog);
                return half4(finalColor, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    output.positionCS.z = min(output.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    output.positionCS.z = max(output.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return output;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 DepthFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
}
