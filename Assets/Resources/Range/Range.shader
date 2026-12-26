Shader "Colony/Range"
{
    Properties
    {
        _Brick ("Brick", 2D) = "white" {}
        _Slabs ("Slabs", 2D) = "white" {}
        _Concrete ("Concrete", 2D) = "white" {}
        _Roof ("Roof", 2D) = "white" {}
        _Metal ("Metal", 2D) = "white" {}
        _Glass ("Glass", 2D) = "white" {}
        _Grime ("Weather mask", 2D) = "black" {}
        _Weather ("Intensity, variation, phase, mirror", Vector) = (1,0,0,1)
        _Tint ("Tint", Color) = (1,1,1,1)
        _Mode ("Surface mode", Float) = 0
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
            #include "RangeGeometry.hlsl"

            sampler2D _Brick, _Slabs, _Concrete, _Roof, _Metal, _Glass, _Grime;
            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float4 _Weather;
                half _Mode;
            CBUFFER_END
            struct Varyings
            {
                float4 clipPos : SV_POSITION;
                float3 pos : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float3 uv : TEXCOORD2;
                float2 weather : TEXCOORD3;
                half4 tint : COLOR;
            };
            Varyings Vert(InputVertex input)
            {
                SurfacePoint p = ReadPoint(input);
                Varyings o;
                o.pos = p.pos;
                o.clipPos = TransformWorldToHClip(o.pos);
                o.normal = p.normal;
                o.uv = p.uv;
                o.tint = p.tint;
                int chart = (int)round(p.tint.a*255);
                o.weather = WeatherUV(p.source,chart);
                if (chart == 1 || chart == 2 || chart == 7)
                    o.weather.x = (o.weather.x - 1.0/3.0)*_Weather.w + 1.0/3.0;
                return o;
            }

            float gridLine(float2 p, float thickness)
            {
                float2 d = abs(frac(p+.5)-.5);
                float2 w = max(fwidth(p),.0001);
                float2 g = saturate((thickness-d)/w+.5) * saturate(thickness*3/w);
                return max(g.x,g.y);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv.xy;
                float3 n = SafeNormalize(i.normal);
                float d = distance(i.pos, _WorldSpaceCameraPos);
                half3 col = _Tint.rgb;
                int mat = (int)round(i.uv.z);
                if (_Mode == 1)
                {
                    float2 p = i.pos.xz;
                    col = tex2D(_Concrete,p*.45).rgb * half3(.69,.75,.79);
                    col *= .74 + tex2D(_Concrete,p*.078).r * 1.25;
                    col *= 1 - .25 * gridLine(p,.009);
                    col += gridLine(p/5,.003)*half3(.09,.093,.083);
                    float edge = max(abs(p.x),abs(p.y));
                    col = lerp(col, half3(.67,.35,.095), (1-smoothstep(.04,.09,abs(edge-54)))*step(.45,frac((p.x+p.y)*.5)));
                }
                else if (_Mode == 2) return half4(saturate(col),1);
                else if (_Mode == 4)
                {
                    if (frac((floor(i.clipPos.x)+floor(i.clipPos.y))*.5)<.25) discard;
                    return half4(col*(.66+.34*abs(n.y)),1);
                }
                else
                {
                    col = i.tint.rgb;
                    if (mat == 0 || mat == 8)
                    {
                        float2 du = ddx(uv), dv = ddy(uv);
                        float2 brick = frac(uv);
                        float2 crop = float2(.98,.24);
                        col *= tex2Dgrad(_Brick,brick*crop+float2(.01,.0158),du*crop,dv*crop).rgb;
                        float2 bevel = min(brick,1-brick) * float2(4,1);
                        float a = min(bevel.x,bevel.y);
                        float aa = max(.01, max(fwidth(uv.x)*4, fwidth(uv.y)));
                        float seam = saturate((.045-a)/aa+.5)*saturate(.22/aa);
                        col *= 1 - .63*seam;
                        col += .024*saturate(1-abs(a-.06)*65)*saturate(.08/aa);
                    }
                    else if (mat == 1) col *= tex2D(_Slabs,uv).rgb;
                    else if (mat == 2) col *= tex2D(_Concrete,uv).rgb;
                    else if (mat == 3) col *= tex2D(_Roof,uv).rgb;
                    else if (mat == 4) col *= tex2D(_Metal,uv).rgb;
                    else if (mat == 5) col *= tex2D(_Glass,uv).rgb;
                    else if (mat == 6)
                    {
                        // The shed's procedural wood and rust share the concrete noise.
                        bool wood = col.r > col.b;
                        half grain = tex2D(_Concrete,uv*(wood ? float2(3,.18) : float2(.45,1.8))).r;
                        half3 base = wood ? half3(.28,.155,.069) : half3(.33,.102,.036);
                        col = lerp(col,base,smoothstep(.115,.30,grain));
                    }
                    else if (mat == 7) col *= tex2D(_Brick,uv).rgb;
                    if (mat == 0 || mat == 7 || mat == 8)
                    {
                        // Recover the painted brick texture's local contrast after tinting.
                        float luma = dot(col, float3(.2126,.7152,.0722));
                        col = max(0,lerp(luma.xxx,col,1.55)*1.32-.043);
                    }
                    if (i.tint.a > 0 && mat != 5 && mat != 6)
                    {
                        // Keep the drips aligned with the sills. Variation is
                        // continuous across mortar, independent of brick IDs.
                        float2 w = i.weather;
                        float variation = saturate(_Weather.y*5);
                        float streak = sin(w.x*67 + w.y*3 + _Weather.z*19);
                        float patch = sin(w.x*21 - w.y*9 + _Weather.y*16);
                        w.x += variation*.0014*patch;
                        float dirt = tex2D(_Grime,w).r * _Weather.x;
                        dirt *= 1 + variation*(.32*streak+.18*patch);
                        col *= lerp(1.0, float3(.105,.084,.057), saturate(dirt));
                    }
                }
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.pos));
                float3 ambient = lerp(float3(.21,.19,.17),float3(.64,.74,.87), n.y*.5+.5);
                float3 rgb = col*(ambient + float3(1.39,1.245,1.025)*saturate(dot(n,sun.direction))*saturate(sun.shadowAttenuation));
                if (_Mode == 0 && mat == 5)
                {
                    float3 refl = reflect(SafeNormalize(i.pos-_WorldSpaceCameraPos),n);
                    rgb += float3(.055,.122,.177)*smoothstep(-.26,.55,refl.y);
                    rgb *= .68+.32*smoothstep(.0,.08,min(min(uv.x,1-uv.x),min(uv.y,1-uv.y)));
                }
                // Compress highlights without washing out midtones or clipping individual channels.
                float peak = max(rgb.x,max(rgb.y,rgb.z));
                if (peak > .67) rgb *= (.67+.28*(1-exp(-3.57*(peak-.67)))) / peak;
                return half4(saturate(lerp(rgb,float3(.53,.65,.73),smoothstep(42,155,d))),1);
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
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(p.pos,p.normal,_LightDirection)));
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
                return TransformWorldToHClip(ReadPoint(input).pos);
            }
            half4 Depth() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
