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
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            sampler2D _Brick, _Slabs, _Concrete, _Roof, _Metal, _Glass;
            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half _Mode;
            CBUFFER_END
            struct Varyings
            {
                float4 clipPos : SV_POSITION;
                float3 pos : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float3 uv : TEXCOORD2;
                half4 tint : COLOR;
            };
            Varyings Vert(float3 position : POSITION, float3 normal : NORMAL, float3 uv : TEXCOORD0, half4 color : COLOR)
            {
                Varyings o;
                o.pos = TransformObjectToWorld(position);
                o.clipPos = TransformWorldToHClip(o.pos);
                o.normal = TransformObjectToWorldNormal(normal);
                o.uv = uv;
                o.tint = color;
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
                float3 n = normalize(i.normal);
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
                else if (_Mode == 2) return half4(col,1);
                else if (_Mode == 4)
                {
                    if (frac((floor(i.clipPos.x)+floor(i.clipPos.y))*.5)<.25) discard;
                    return half4(col*(.66+.34*abs(n.y)),1);
                }
                else if (_Mode == 3)
                {
                    col *= .65 + tex2D(_Concrete,uv).r*1.65;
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
                        col *= 1 - .57*seam;
                        col += .035*saturate(1-abs(a-.06)*65)*saturate(.08/aa);
                    }
                    else if (mat == 1) col *= tex2D(_Slabs,uv).rgb;
                    else if (mat == 2) col *= tex2D(_Concrete,uv).rgb;
                    else if (mat == 3) col *= tex2D(_Roof,uv).rgb;
                    else if (mat == 4) col *= tex2D(_Metal,uv).rgb;
                    else if (mat == 5) col *= tex2D(_Glass,uv).rgb;
                    else if (mat == 7) col *= tex2D(_Brick,uv).rgb;
                }
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.pos));
                half3 ambient = lerp(half3(.17,.14,.12),half3(.49,.59,.72), n.y*.5+.5);
                half3 rgb = col*(ambient + half3(1.09,.97,.78)*saturate(dot(n,sun.direction))*sun.shadowAttenuation);
                if (_Mode == 0 && mat == 5)
                {
                    float3 refl = reflect(normalize(i.pos-_WorldSpaceCameraPos),n);
                    rgb += half3(.12,.21,.29)*saturate(refl.y*2+.32);
                }
                if (_Mode == 0) rgb *= .73+.27*saturate((i.pos.y-500)*1.7);
                return half4(lerp(rgb,half3(.53,.65,.73),smoothstep(42,155,d)),1);
            }
            ENDHLSL
        }
        UsePass "Colony/PropAridFog/ShadowCaster"
        UsePass "Colony/PropAridFog/DepthOnly"
    }
}
