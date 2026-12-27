Shader "Colony/RangeDust"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Varyings { float4 pos : SV_POSITION; half4 col : COLOR; float2 uv : TEXCOORD0; };
            Varyings Vert(float3 v : POSITION, half4 color : COLOR, float2 uv : TEXCOORD0)
            {
                Varyings o;
                o.pos = TransformObjectToHClip(v);
                o.col = color;
                o.uv = uv*2-1;
                return o;
            }
            float Hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031,.103,.0973));
                q += dot(q,q.yzx + 33.33);
                return frac((q.x+q.y)*q.z);
            }
            float Noise(float2 p)
            {
                float2 b = floor(p), t = smoothstep(0,1,frac(p));
                return lerp(lerp(Hash(b),Hash(b+float2(1,0)),t.x),
                    lerp(Hash(b+float2(0,1)),Hash(b+1),t.x),t.y);
            }
            half4 Frag(Varyings i) : SV_Target
            {
                half mist = .62*Noise(i.uv*4)+.38*Noise(i.uv*12);
                half a = saturate(.72+.55*mist-dot(i.uv,i.uv));
                return half4(i.col.rgb*(.82+.28*mist), i.col.a*a*a*mist);
            }
            ENDHLSL
        }
    }
}
