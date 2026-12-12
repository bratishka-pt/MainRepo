Shader "Colony/TerrainAridFog"
{
    Properties
    {
        _BaseColor("Tint", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry-100"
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

            // Map-wide control textures (share linear-clamp sampler from _ColonyFogTex or _ColonySurfaceTex)
            TEXTURE2D(_ColonySurfaceTex);
            SAMPLER(sampler_ColonySurfaceTex);
            TEXTURE2D(_ColonyBiomeTex);

            // 4 Planet Biome PBR Texture Sets (share ONE anisotropic trilinear repeat sampler to stay well under D3D12's 16-sampler limit!)
            SAMPLER(sampler_BiomeDiff3);

            // Biome 0: sandy_gravel_02
            TEXTURE2D(_BiomeDiff0);
            TEXTURE2D(_BiomeNorm0);
            TEXTURE2D(_BiomeHeight0);
            TEXTURE2D(_BiomeRough0);

            // Biome 1: river_small_rocks
            TEXTURE2D(_BiomeDiff1);
            TEXTURE2D(_BiomeNorm1);
            TEXTURE2D(_BiomeHeight1);
            TEXTURE2D(_BiomeRough1);

            // Biome 2: rocks_ground_03
            TEXTURE2D(_BiomeDiff2);
            TEXTURE2D(_BiomeNorm2);
            TEXTURE2D(_BiomeHeight2);
            TEXTURE2D(_BiomeRough2);

            // Biome 3: rocks_ground_05 (steep slopes, cliffs, mountains)
            TEXTURE2D(_BiomeDiff3);
            TEXTURE2D(_BiomeNorm3);
            TEXTURE2D(_BiomeHeight3);
            TEXTURE2D(_BiomeRough3);

            // Global biome & quality uniforms set by ColonyTerrainSystem
            // x = 1/groundTileSize, y = 1/rockTileSize, z = heightBlendContrast, w = hasTextures (1 or 0)
            float4 _ColonyBiomeTiling;
            // x = enablePom (0/1), y = pomHeightScale, z = pomFadeStartDist, w = pomFadeEndDist
            float4 _ColonyPomParams;
            // x = highQuality (0/1), y = antiTiling (0/1), z = normalStrength, w = pomMaxSteps
            float4 _ColonyQualityParams;

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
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

            float2 RotateUV37(float2 uv)
            {
                // cos(37 deg) = 0.7986355, sin(37 deg) = 0.6018150
                return float2(uv.x * 0.7986355 - uv.y * 0.6018150, uv.x * 0.6018150 + uv.y * 0.7986355);
            }

            // Keep only top-3 biome weights and zero tiny weights so at most 2-3 biomes are sampled per pixel.
            float4 FilterTopBiomes(float4 w)
            {
                w = max(w, 0.0);
                // Drop smallest of the 4 weights completely
                float minW = min(min(w.x, w.y), min(w.z, w.w));
                if (minW > 0.0)
                {
                    if (w.x == minW) w.x = 0.0;
                    else if (w.y == minW) w.y = 0.0;
                    else if (w.z == minW) w.z = 0.0;
                    else w.w = 0.0;
                }
                if (w.x < 0.02) w.x = 0.0;
                if (w.y < 0.02) w.y = 0.0;
                if (w.z < 0.02) w.z = 0.0;
                if (w.w < 0.02) w.w = 0.0;
                float sum = w.x + w.y + w.z + w.w;
                return sum > 0.0001 ? (w / sum) : float4(1.0, 0.0, 0.0, 0.0);
            }

            float SampleBlendedHeight(float2 uv, float2 dx, float2 dy, float4 w)
            {
                float h = 0.0;
                if (w.x > 0.0) h += SAMPLE_TEXTURE2D_GRAD(_BiomeHeight0, sampler_BiomeDiff3, uv, dx, dy).r * w.x;
                if (w.y > 0.0) h += SAMPLE_TEXTURE2D_GRAD(_BiomeHeight1, sampler_BiomeDiff3, uv, dx, dy).r * w.y;
                if (w.z > 0.0) h += SAMPLE_TEXTURE2D_GRAD(_BiomeHeight2, sampler_BiomeDiff3, uv, dx, dy).r * w.z;
                if (w.w > 0.0) h += SAMPLE_TEXTURE2D_GRAD(_BiomeHeight3, sampler_BiomeDiff3, uv, dx, dy).r * w.w;
                return h;
            }

            void SampleBiomePBR(
                TEXTURE2D_PARAM(diffTex, samp),
                TEXTURE2D_PARAM(normTex, sampN),
                TEXTURE2D_PARAM(heightTex, sampH),
                TEXTURE2D_PARAM(roughTex, sampR),
                float2 uv1, float2 dx1, float2 dy1,
                float2 uv2, float2 dx2, float2 dy2,
                float antiTileBlend, bool useAntiTile, float normalStrength,
                out half3 albedo, out half3 normTS, out float heightVal, out half rough)
            {
                albedo = SAMPLE_TEXTURE2D_GRAD(diffTex, samp, uv1, dx1, dy1).rgb;
                normTS = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(normTex, sampN, uv1, dx1, dy1), normalStrength);
                heightVal = SAMPLE_TEXTURE2D_GRAD(heightTex, sampH, uv1, dx1, dy1).r;
                rough = SAMPLE_TEXTURE2D_GRAD(roughTex, sampR, uv1, dx1, dy1).r;

                if (useAntiTile)
                {
                    half3 albedo2 = SAMPLE_TEXTURE2D_GRAD(diffTex, samp, uv2, dx2, dy2).rgb;
                    half3 norm2 = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(normTex, sampN, uv2, dx2, dy2), normalStrength);
                    // Rotate tangent XY back by -37 deg so normal lighting direction stays accurate in world space!
                    half2 rotN = half2(norm2.x * 0.7986355h + norm2.y * 0.6018150h, -norm2.x * 0.6018150h + norm2.y * 0.7986355h);
                    norm2 = normalize(half3(rotN, norm2.z));
                    float h2 = SAMPLE_TEXTURE2D_GRAD(heightTex, sampH, uv2, dx2, dy2).r;
                    half r2 = SAMPLE_TEXTURE2D_GRAD(roughTex, sampR, uv2, dx2, dy2).r;

                    albedo = lerp(albedo, albedo2, (half)antiTileBlend);
                    normTS = normalize(lerp(normTS, norm2, (half)antiTileBlend));
                    heightVal = lerp(heightVal, h2, antiTileBlend);
                    rough = lerp(rough, r2, (half)antiTileBlend);
                }
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = input.positionWS;
                float3 geomN = normalize(input.normalWS);

                // Early out inside 100% opaque fog at >= 500m!
                float fog = SampleColonyFogFactor(posWS);
                if (fog >= 0.998)
                    return half4((half3)_ColonyFogColor.rgb, 1.0h);

                float2 mapUV = saturate((posWS.xz - _ColonyFogBounds.xy) * _ColonyFogBounds.zw);
                half4 surfaceSample = SAMPLE_TEXTURE2D(_ColonySurfaceTex, sampler_ColonySurfaceTex, mapUV);
                float buildingFlatten = surfaceSample.a;

                float3 viewVec = _WorldSpaceCameraPos - posWS;
                float camDist = length(viewVec);
                float3 viewDirWS = viewVec / max(0.0001, camDist);

                half3 finalAlbedo;
                float3 finalNormalWS = geomN;
                half finalRoughness = 0.82h;

                if (_ColonyBiomeTiling.w < 0.5)
                {
                    // Fallback if textures are ever unassigned in headless test
                    finalAlbedo = surfaceSample.rgb * _BaseColor.rgb;
                }
                else
                {
                    // Build smooth tangent frame aligned with world X and Z on the terrain surface
                    float3 tangentWS = normalize(float3(1.0, 0.0, 0.0) - geomN * geomN.x);
                    float3 bitangentWS = cross(geomN, tangentWS);

                    // Read base biome weights + perturb gently with multi-scale boundary noise for organic non-linear borders
                    float4 rawBiome = SAMPLE_TEXTURE2D(_ColonyBiomeTex, sampler_ColonySurfaceTex, mapUV);
                    float nBorder1 = ColonyValueNoise(posWS.xz * 0.045) - 0.5;
                    float nBorder2 = ColonyValueNoise(posWS.xz * 0.16 + float2(19.1, -7.3)) - 0.5;
                    float jitter = nBorder1 * 0.20 + nBorder2 * 0.09;
                    rawBiome.x += jitter;
                    rawBiome.z -= jitter;
                    rawBiome.y += nBorder2 * 0.12;

                    // Steep slopes & cliffs always expose rocky bedrock (Biome 3: rocks_ground_05), regardless of biome!
                    float steepMask = smoothstep(0.955, 0.78, geomN.y);
                    rawBiome = lerp(rawBiome, float4(0.0, 0.0, 0.0, 1.0), steepMask);
                    float4 weights = FilterTopBiomes(rawBiome);

                    float invTile = max(0.02, _ColonyBiomeTiling.x);
                    float2 baseUV = posWS.xz * invTile;
                    float2 dx1 = ddx(baseUV);
                    float2 dy1 = ddy(baseUV);

                    // Distance-faded Parallax Occlusion Mapping (POM) near camera, attenuated under buildings & cliffs
                    float2 pomOffset = float2(0.0, 0.0);
                    float cliffTriplanar = smoothstep(0.84, 0.54, geomN.y);
                    bool pomActive = (_ColonyPomParams.x > 0.5) && (_ColonyQualityParams.x > 0.5)
                        && (camDist < _ColonyPomParams.w) && (cliffTriplanar < 0.85) && (buildingFlatten < 0.98);

                    if (pomActive)
                    {
                        float distFade = 1.0 - smoothstep(_ColonyPomParams.z, _ColonyPomParams.w, camDist);
                        float heightScale = _ColonyPomParams.y * distFade * (1.0 - buildingFlatten) * (1.0 - cliffTriplanar);
                        if (heightScale > 0.0005)
                        {
                            float3 viewTS = float3(
                                dot(viewDirWS, tangentWS),
                                dot(viewDirWS, bitangentWS),
                                max(0.22, dot(viewDirWS, geomN)));

                            int numSteps = (int)clamp(lerp(4.0, _ColonyQualityParams.w, distFade * saturate(1.2 - viewTS.z * 0.6)), 4.0, 24.0);
                            float stepLayer = 1.0 / (float)numSteps;
                            float2 deltaUV = (viewTS.xy / viewTS.z) * heightScale / (float)numSteps;

                            float currLayer = 0.0;
                            float2 currUV = baseUV;
                            float currMap = 1.0 - SampleBlendedHeight(currUV, dx1, dy1, weights);

                            [loop]
                            for (int s = 0; s < 24; s++)
                            {
                                if (s >= numSteps || currLayer >= currMap)
                                    break;
                                currUV -= deltaUV;
                                currMap = 1.0 - SampleBlendedHeight(currUV, dx1, dy1, weights);
                                currLayer += stepLayer;
                            }

                            // Linear occlusion interpolation between last two steps for smooth stone silhouettes
                            float2 prevUV = currUV + deltaUV;
                            float afterDepth = currMap - currLayer;
                            float beforeDepth = (1.0 - SampleBlendedHeight(prevUV, dx1, dy1, weights)) - currLayer + stepLayer;
                            float interp = saturate(afterDepth / max(0.0001, afterDepth - beforeDepth));
                            float2 finalPomUV = lerp(currUV, prevUV, interp);
                            pomOffset = finalPomUV - baseUV;
                        }
                    }

                    float2 uv1 = baseUV + pomOffset;
                    bool useAntiTile = (_ColonyQualityParams.y > 0.5) && (_ColonyQualityParams.x > 0.5) && (camDist < 220.0);
                    float2 uv2 = RotateUV37(posWS.xz * (invTile * 0.39)) + float2(13.7, 29.3) + pomOffset * 0.39;
                    float2 dx2 = ddx(uv2);
                    float2 dy2 = ddy(uv2);
                    float antiTileBlend = useAntiTile
                        ? smoothstep(0.28, 0.72, ColonyValueNoise(posWS.xz * 0.032)) * (1.0 - smoothstep(140.0, 220.0, camDist))
                        : 0.0;

                    float normalStr = _ColonyQualityParams.z;
                    half3 a0 = 0, a1 = 0, a2 = 0, a3 = 0;
                    half3 n0 = half3(0,0,1), n1 = half3(0,0,1), n2 = half3(0,0,1), n3 = half3(0,0,1);
                    float h0 = 0, h1 = 0, h2 = 0, h3 = 0;
                    half r0 = 0.85h, r1 = 0.8h, r2 = 0.85h, r3 = 0.78h;

                    if (weights.x > 0.0)
                        SampleBiomePBR(TEXTURE2D_ARGS(_BiomeDiff0, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeNorm0, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeHeight0, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeRough0, sampler_BiomeDiff3),
                            uv1, dx1, dy1, uv2, dx2, dy2, antiTileBlend, useAntiTile, normalStr, a0, n0, h0, r0);

                    if (weights.y > 0.0)
                        SampleBiomePBR(TEXTURE2D_ARGS(_BiomeDiff1, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeNorm1, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeHeight1, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeRough1, sampler_BiomeDiff3),
                            uv1, dx1, dy1, uv2, dx2, dy2, antiTileBlend, useAntiTile, normalStr, a1, n1, h1, r1);

                    if (weights.z > 0.0)
                        SampleBiomePBR(TEXTURE2D_ARGS(_BiomeDiff2, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeNorm2, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeHeight2, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeRough2, sampler_BiomeDiff3),
                            uv1, dx1, dy1, uv2, dx2, dy2, antiTileBlend, useAntiTile, normalStr, a2, n2, h2, r2);

                    if (weights.w > 0.0)
                        SampleBiomePBR(TEXTURE2D_ARGS(_BiomeDiff3, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeNorm3, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeHeight3, sampler_BiomeDiff3),
                            TEXTURE2D_ARGS(_BiomeRough3, sampler_BiomeDiff3),
                            uv1, dx1, dy1, uv2, dx2, dy2, antiTileBlend, useAntiTile, normalStr, a3, n3, h3, r3);

                    // Height-map driven blending so stones & pebbles poke naturally through neighboring biome sand/soil!
                    float depth = max(0.04, _ColonyBiomeTiling.z);
                    float4 hw = float4(
                        weights.x > 0.0 ? (h0 * depth + weights.x) : -10.0,
                        weights.y > 0.0 ? (h1 * depth + weights.y) : -10.0,
                        weights.z > 0.0 ? (h2 * depth + weights.z) : -10.0,
                        weights.w > 0.0 ? (h3 * depth + weights.w) : -10.0);
                    float maxH = max(max(hw.x, hw.y), max(hw.z, hw.w)) - depth * 0.55;
                    float4 b = max(0.0, hw - maxH);
                    float bSum = b.x + b.y + b.z + b.w;
                    b = bSum > 0.0001 ? (b / bSum) : weights;

                    finalAlbedo = a0 * (half)b.x + a1 * (half)b.y + a2 * (half)b.z + a3 * (half)b.w;
                    half3 blendedNormTS = normalize(n0 * (half)b.x + n1 * (half)b.y + n2 * (half)b.z + n3 * (half)b.w);
                    finalRoughness = r0 * (half)b.x + r1 * (half)b.y + r2 * (half)b.z + r3 * (half)b.w;
                    finalNormalWS = normalize(tangentWS * blendedNormTS.x + bitangentWS * blendedNormTS.y + geomN * blendedNormTS.z);

                    // Triplanar projection on steep slopes, cliffs, and canyon walls to prevent any vertical UV stretching!
                    if (cliffTriplanar > 0.01)
                    {
                        float invRock = max(0.02, _ColonyBiomeTiling.y);
                        float3 triW = pow(abs(geomN), 4.0);
                        triW /= max(0.0001, triW.x + triW.y + triW.z);

                        float2 uvX = posWS.zy * invRock;
                        float2 uvY = posWS.xz * invRock;
                        float2 uvZ = posWS.xy * invRock;

                        half3 colX = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvX, ddx(uvX), ddy(uvX)).rgb;
                        half3 colY = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvY, ddx(uvY), ddy(uvY)).rgb;
                        half3 colZ = SAMPLE_TEXTURE2D_GRAD(_BiomeDiff3, sampler_BiomeDiff3, uvZ, ddx(uvZ), ddy(uvZ)).rgb;
                        half3 triCol = colX * (half)triW.x + colY * (half)triW.y + colZ * (half)triW.z;

                        half3 tnx = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvX, ddx(uvX), ddy(uvX)), normalStr);
                        half3 tny = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvY, ddx(uvY), ddy(uvY)), normalStr);
                        half3 tnz = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BiomeNorm3, sampler_BiomeDiff3, uvZ, ddx(uvZ), ddy(uvZ)), normalStr);

                        // Swizzle triplanar tangent normals into world space (Whiteout blend)
                        float3 wnX = float3(geomN.x, tnx.y + geomN.y, tnx.x + geomN.z);
                        float3 wnY = float3(tny.x + geomN.x, geomN.y, tny.y + geomN.z);
                        float3 wnZ = float3(tnz.x + geomN.x, tnz.y + geomN.y, geomN.z);
                        float3 triNormWS = normalize(wnX * triW.x + wnY * triW.y + wnZ * triW.z);

                        finalAlbedo = lerp(finalAlbedo, triCol, (half)cliffTriplanar);
                        finalNormalWS = normalize(lerp(finalNormalWS, triNormWS, cliffTriplanar));
                        finalRoughness = lerp(finalRoughness, 0.76h, (half)cliffTriplanar);
                    }

                    // Harmonize texture colors with elevation/moisture tint & dry planet atmosphere
                    finalAlbedo *= lerp(half3(1.0, 1.0, 1.0), surfaceSample.rgb, 0.34h) * _BaseColor.rgb;
                }

                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndotl = saturate(dot(finalNormalWS, mainLight.direction));
                half shadow = mainLight.shadowAttenuation * mainLight.distanceAttenuation;

                // Subtle physically-plausible micro-specular highlight from roughness map under tilted sun
                float3 halfDir = normalize(mainLight.direction + viewDirWS);
                half smoothness = saturate(1.0h - finalRoughness);
                half specPower = exp2(4.0h + smoothness * 6.0h);
                half spec = pow(saturate(dot(finalNormalWS, halfDir)), specPower) * (0.04h + smoothness * 0.16h) * ndotl * shadow;

                half3 ambient = SampleSH(finalNormalWS) * 0.74h + half3(0.14, 0.12, 0.15);
                half3 diffuse = mainLight.color * (ndotl * shadow);
                half3 lit = finalAlbedo * (ambient + diffuse) + mainLight.color * spec;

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
