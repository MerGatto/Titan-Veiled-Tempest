Shader "TitanVT/Rain"
{
    Properties
    {
        _MainTex ("Drop", 2D) = "white" {}
        _InvFade ("Soft particles", Float) = 10
        _UseSceneDepth ("Overlay depth available", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            Cull Off
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float _InvFade, _UseSceneDepth;

            struct Varyings
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screen : TEXCOORD1;
            };

            Varyings vert(appdata_full v)
            {
                Varyings o;
                float3 view = UnityObjectToViewPos(v.vertex);
                o.pos = UnityViewToClipPos(view);
                o.screen = ComputeScreenPos(o.pos);
                o.screen.z = -view.z;
                o.uv = v.texcoord.xy;
                o.color = v.color;

                // Metres from the eye. Keep the streak's original alpha from 1.7 to 8 m.
                float distanceToEye = length(view);
                o.color.a *= smoothstep(0.55, 1.7, distanceToEye)
                           * (1 - smoothstep(8.0, 21.0, distanceToEye));
                return o;
            }

            fixed4 frag(Varyings i) : SV_Target
            {
                fixed4 color = i.color * tex2D(_MainTex, i.uv);
                // Indoors the main camera's ordinary Z test handles walls and windows.
                if (_UseSceneDepth > 0.5)
                {
                    float raw = SAMPLE_DEPTH_TEXTURE_PROJ(
                        _CameraDepthTexture, UNITY_PROJ_COORD(i.screen));
                    color.a *= saturate((LinearEyeDepth(raw) - i.screen.z) * _InvFade);
                }
                return color;
            }
            ENDCG
        }
    }
}
