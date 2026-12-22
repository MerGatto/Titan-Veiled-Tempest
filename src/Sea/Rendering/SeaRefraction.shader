Shader "TitanVT/SeaRefraction"
{
    Properties
    {
        _Broad ("Broad ripples", 2D) = "bump" {}
        _Fine ("Fine ripples", 2D) = "bump" {}
        _Strength ("Ripple strengths", Vector) = (0.25, 0.5, 0, 0)
        _WaveA ("Main wave", Vector) = (0, 0, 0, 0)
        _WaveB ("Cross wave", Vector) = (0, 0, 0, 0)
        _SwellUV ("Swell tiling and drift", Vector) = (1, 1, 0, 0)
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
            float4 _WaveA, _WaveB, _SwellUV;
            half4 _Murk;

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float4 screen : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
                float4 rippleUV : TEXCOORD2;
                float4 axes : TEXCOORD3;
                float3 toEye : TEXCOORD4;
                float4 swellUV : TEXCOORD5;
            };

            Varyings vert(appdata_tan v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screen = float4(ComputeGrabScreenPos(o.pos).xy, ComputeScreenPos(o.pos).xy);
                o.eyeDepth = o.pos.w;
                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.toEye = _WorldSpaceCameraPos - world;
                o.swellUV.xy = float2(dot(world.xz, _WaveA.xy) - _WaveA.z,
                                      dot(world.xz, _WaveB.xy) - _WaveB.z);
                o.swellUV.zw = v.texcoord.xy * _SwellUV.xy + _SwellUV.zw;
                o.rippleUV = float4(TRANSFORM_TEX(v.texcoord, _Broad),
                                    TRANSFORM_TEX(v.texcoord, _Fine));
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

            // The broad faces catch the amber sky even when a hill blocks the sun. Follow
            // the mesh waves in world space, well past where their geometry flattens out.
            half swell(Varyings i, half2 ripples)
            {
                half3 view = normalize(i.toEye);
                half2 amplitude = half2(_WaveA.w, _WaveB.w);
                half2 weight = amplitude / (0.03 + amplitude.x + amplitude.y);
                // Bend long parallel crests into shorter arcs offshore. Use whole tile
                // multiples so all three scales wrap together when the drift wraps.
                half2 drift = UnpackNormal(tex2D(_Broad, i.swellUV.zw)).xy;
                half2 chop = UnpackNormal(tex2D(_Broad, i.swellUV.zw * 4)).xy;
                half2 wavelets = UnpackNormal(tex2D(_Broad, i.swellUV.zw * 12)).xy;
                // Filter each direction independently as crests converge near the horizon.
                weight *= 1 - smoothstep(1.0, 3.2, fwidth(i.swellUV.xy));
                float2 phase = i.swellUV.xy + chop + 4 * drift * smoothstep(11, 32, i.eyeDepth);
                half height = dot(sin(phase), weight);
                half2 tilt = cos(phase) * weight;
                half facing = -dot(view.xz, _WaveA.xy * tilt.x + _WaveB.xy * tilt.y);
                half facet = dot(chop + 0.65 * wavelets, half2(1, 0.55)) * (weight.x + weight.y);
                half roll = 0.55 * height + facing + facet;
                // Only favourably tilted facets pick up the brighter part of the sky.
                half glint = smoothstep(0.35, 0.70, roll + dot(ripples, half2(1.3, 0.8)));
                roll += 0.45 * glint;
                return roll * (1 - smoothstep(100, 220, i.eyeDepth))
                    * saturate(1.25 - view.y * view.y);
            }

            // Mix in perceptual colour so a bright machine loses similar contrast
            // in both colour spaces.
            half3 methaneHaze(half3 scene, half haze, half roll)
            {
                half3 tint = _Murk.rgb;
                #ifndef UNITY_COLORSPACE_GAMMA
                    scene = sqrt(max(scene, 0));
                    tint = sqrt(tint);
                #endif
                // Let dark areas stay dark at night.
                half light = saturate(dot(scene, half3(3, 5, 2)));
                scene = lerp(scene, tint * light, haze);
                scene *= 1 - 0.45 * saturate(-roll);
                half highlight = max(0, roll);
                scene += half3(0.26, 0.22, 0.19) * (highlight / (1 + 0.45 * highlight)) * light;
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
                float2 bend = clamp(41 * (slope.x * i.axes.xy + slope.y * i.axes.zw), -5.7, 5.7)
                    * scale;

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
                half roll = swell(i, slope) * smoothstep(0.12, 1.5, path);
                return half4(methaneHaze(blurred.rgb, blurred.a, roll), 1);
            }
            ENDCG
        }
    }
}
