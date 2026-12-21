Shader "TitanVT/SeaRefraction"
{
    Properties
    {
        _Broad ("Broad ripples", 2D) = "bump" {}
        _Fine ("Fine ripples", 2D) = "bump" {}
        _Strength ("Ripple strengths", Vector) = (0.25, 0.5, 0, 0)
        _Murk ("Submerged tint", Color) = (0, 0, 0, 1)
    }

    SubShader
    {
        // The Standard surface draws crisp reflections over the refracted seabed.
        Tags { "Queue"="Transparent-1" "RenderType"="Transparent" }
        GrabPass { "_TitanVTSeaScene" }
        Pass
        {
            Cull Back
            ZWrite Off
            ColorMask RGB

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _TitanVTSeaScene, _Broad, _Fine;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _Broad_ST, _Fine_ST, _Strength;
            half4 _Murk;

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float4 screen : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
                float4 rippleUV : TEXCOORD2;
                float4 axes : TEXCOORD3;
            };

            Varyings vert(appdata_tan v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screen = float4(ComputeGrabScreenPos(o.pos).xy, ComputeScreenPos(o.pos).xy);
                o.eyeDepth = o.pos.w;
                o.rippleUV = float4(TRANSFORM_TEX(v.texcoord, _Broad), TRANSFORM_TEX(v.texcoord, _Fine));
                // Follow the same wind-turned tangents as the highlights, even as the camera turns.
                float3 across = cross(v.normal, v.tangent.xyz) * v.tangent.w;
                o.axes = float4(mul((float3x3)UNITY_MATRIX_MV, v.tangent.xyz).xy,
                                mul((float3x3)UNITY_MATRIX_MV, across).xy);
                #if UNITY_UV_STARTS_AT_TOP
                    o.axes.yw *= -1;
                #endif
                return o;
            }

            // Carry the haze with the refracted colour. Using the undistorted depth here would
            // leave a sharp outline where a submerged object stands in front of deeper water.
            half4 sampleScene(float2 uv, float path)
            {
                // Half the maximum haze after 1.5 m of liquid, fading to zero at the shore.
                return half4(tex2D(_TitanVTSeaScene, uv).rgb, 0.80 * (1 - exp2(-path / 1.5)));
            }

            // Reject samples in front of the surface so dry rocks stay out of the refraction.
            half4 tap(float4 uv, float4 pixel, float3 plane, float2 offset, half4 original)
            {
                float4 at = uv + offset.xyxy * pixel;
                float depth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, at.zw);
                float sea = plane.z + dot(plane.xy, offset);
                float path = LinearEyeDepth(depth) - LinearEyeDepth(saturate(sea));
                return path > 0 ? sampleScene(at.xy, max(0, path)) : original;
            }

            // Mix in perceptual colour so a bright machine loses similar contrast in both colour spaces.
            half3 methaneHaze(half3 scene, half haze)
            {
                half3 tint = _Murk.rgb;
                #ifndef UNITY_COLORSPACE_GAMMA
                    scene = sqrt(max(scene, 0));
                    tint = sqrt(tint);
                #endif
                // Let dark areas stay dark at night.
                half light = saturate(dot(scene, half3(3, 5, 2)));
                scene = lerp(scene, tint * light, haze);
                #ifndef UNITY_COLORSPACE_GAMMA
                    scene *= scene;
                #endif
                return scene;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // The grab and depth textures can have opposite vertical orientations.
                float4 uv = i.screen / i.eyeDepth;
                float4 pixel = float4(ddx(uv.x), ddy(uv.y), ddx(uv.z), ddy(uv.w));
                float3 plane = float3(ddx(i.pos.z), ddy(i.pos.z), i.pos.z);
                float behind = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv.zw));
                float path = max(0, behind - i.eyeDepth);
                // Refraction develops faster than haze. Keep it visible at lower resolutions,
                // with a smooth fade to zero where rocks or the bank meet the surface.
                float scale = (1 - exp2(-2 * path)) * max(0.9, _ScreenParams.y / 1080.0);
                float2 slope = UnpackNormal(tex2D(_Broad, i.rippleUV.xy)).xy * _Strength.x
                             + UnpackNormal(tex2D(_Fine, i.rippleUV.zw)).xy * (_Strength.y * 0.30);
                float2 bend = clamp(41 * (slope.x * i.axes.xy + slope.y * i.axes.zw), -5.7, 5.7) * scale;

                // Four inner and eight outer taps. Limit the gaps between samples on 4K displays.
                half4 original = sampleScene(uv.xy, path);
                float2 axis = float2(min(scale, 1.55), 0);
                half4 sum = 0;
                [unroll] for (int n = 0; n < 4; ++n)
                {
                    float2 side = float2(-axis.y, axis.x);
                    sum += 2 * tap(uv, pixel, plane, bend + 1.15 * axis + 0.55 * side, original);
                    sum += tap(uv, pixel, plane, bend + 2.90 * axis + 0.35 * side, original);
                    sum += tap(uv, pixel, plane, bend + 1.80 * axis + 2.30 * side, original);
                    axis = side;
                }
                half4 blurred = sum / 16;
                return half4(methaneHaze(blurred.rgb, blurred.a), 1);
            }
            ENDCG
        }
    }
}
