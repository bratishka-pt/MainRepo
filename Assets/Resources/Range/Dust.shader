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
            half4 Frag(Varyings i) : SV_Target
            {
                half a = saturate(1-dot(i.uv,i.uv));
                return half4(i.col.rgb, i.col.a*a*a);
            }
            ENDHLSL
        }
    }
}
