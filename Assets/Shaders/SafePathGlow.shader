Shader "UA_AR_Nav/SafePathGlow"
{
    Properties
    {
        _Color ("Color", Color) = (0.2,1,0.4,1)
        _Intensity ("Intensity", Range(0,4)) = 1.5
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend One One
        ZWrite Off
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Intensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float d = saturate(1.0 - abs(i.uv.y - 0.5) * 2.0);
                return _Color * (_Intensity * d);
            }
            ENDCG
        }
    }
}

