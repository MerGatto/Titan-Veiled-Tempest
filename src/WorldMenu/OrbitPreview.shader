// Titan and Saturn as the new-game menu shows them. Both are ray traced on one quad in front of
// the menu camera, so limbs, haze and rings stay smooth at any resolution. The star field
// behind comes from the menu's skybox.
Shader "TitanVT/OrbitPreview"
{
  Properties
  {
    _LinearOutput ("Render in linear colour space", Float) = 0
  }

  SubShader
  {
    Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
    CGINCLUDE
    #include "UnityCG.cginc"

    float _LinearOutput;

    // Positions are relative to the menu camera, which looks along +z. Only the ratio of size
    // to distance shows. Titan sits between the world list and the texts on the right.
    static const float3 TitanCentre = float3(1.15, -1.02, 10);
    static const float TitanRadius = 2.95;
    static const float3 SaturnCentre = float3(19.5, 36.5, 100);
    static const float SaturnRadius = 9.6;
    // Saturn's flattening is visible even in a small telescope.
    static const float SaturnPolar = 0.902;
    static const float3 SaturnAxis = normalize(float3(0.34, 0.9, -0.78));
    static const float3 TitanAxis = normalize(float3(0.28, 0.93, -0.25));
    static const float3 ToSun = normalize(float3(-0.72, 0.42, -0.5));

    struct Varyings
    {
      float4 pos : SV_POSITION;
      float3 ray : TEXCOORD0;
    };

    Varyings vert(appdata_base v)
    {
      Varyings o;
      o.pos = UnityObjectToClipPos(v.vertex);
      o.ray = mul(unity_ObjectToWorld, v.vertex).xyz - _WorldSpaceCameraPos;
      return o;
    }

    float hash(float3 p)
    {
      p = frac(p * 0.3183099 + 0.1);
      p *= 17;
      return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
    }

    float noise(float3 p)
    {
      float3 i = floor(p), f = frac(p);
      f = f * f * f * (f * (f * 6 - 15) + 10);
      float4 near = float4(hash(i), hash(i + float3(1, 0, 0)),
        hash(i + float3(0, 1, 0)), hash(i + float3(1, 1, 0)));
      float4 far = float4(hash(i + float3(0, 0, 1)), hash(i + float3(1, 0, 1)),
        hash(i + float3(0, 1, 1)), hash(i + 1));
      float4 z = lerp(near, far, f.z);
      float2 y = lerp(z.xy, z.zw, f.y);
      return lerp(y.x, y.y, f.x);
    }

    float fbm(float3 p)
    {
      float sum = 0, weight = 0.5;
      for (int i = 0; i < 5; i++)
      {
        sum += weight * noise(p);
        p = p.yzx * 2.03 + 11.7;
        weight *= 0.5;
      }
      return sum;
    }

    // World direction to a body's frame, with its axis as y.
    float3 toBody(float3 v, float3 axis)
    {
      float3 x = normalize(cross(axis, float3(0, 0, 1)));
      return float3(dot(v, x), dot(v, axis), dot(v, cross(x, axis)));
    }

    float3 spin(float3 p, float angle)
    {
      float s, c;
      sincos(angle, s, c);
      return float3(c * p.x + s * p.z, p.y, c * p.z - s * p.x);
    }

    float3 titanSurface(float3 n, float facing)
    {
      float3 p = toBody(n, TitanAxis);
      float latitude = p.y;
      // The ground shows through faintly, as in the near infrared: dark dune seas along the
      // equator between bright uplands. The haze turns a little faster than the ground.
      float3 ground = spin(p, 0.9 - _Time.y * 0.004);
      float dunes = fbm(ground * float3(2.2, 3.6, 2.2) + 1.6 * fbm(ground * 1.7));
      dunes = smoothstep(0.4, 0.66, dunes) * (1 - smoothstep(0.25, 0.7, abs(latitude)));
      float3 air = spin(p, -_Time.y * 0.007);
      float3 stretched = air * float3(1.6, 8, 1.6);
      float streaks = fbm(stretched + 1.2 * fbm(air * float3(2, 4, 2) + 7));
      // A methane tempest over the southern middle latitudes.
      float storm = smoothstep(0.5, 0.72, fbm(air * float3(5, 13, 5) + 3 * fbm(air * 4)))
        * smoothstep(0.34, 0.1, abs(latitude + 0.42));

      float3 color = lerp(float3(0.83, 0.57, 0.21), float3(0.9, 0.66, 0.28),
        smoothstep(0.25, 0.75, streaks));
      color *= 1 - 0.24 * dunes * facing;
      color = lerp(color, float3(1, 0.86, 0.6), 0.4 * storm * facing);
      // The dark hood over the winter pole.
      color *= lerp(1, float3(0.72, 0.64, 0.62), smoothstep(0.6, 0.92, latitude));
      return color;
    }

    float4 titan(float3 ray)
    {
      float along = dot(ray, TitanCentre);
      float3 closest = ray * along - TitanCentre;
      float miss = length(closest);
      float3 limb = closest / max(miss, 1e-4);

      float depth = sqrt(max(0, TitanRadius * TitanRadius - miss * miss));
      float3 n = normalize(closest - ray * depth);
      float facing = saturate(-dot(n, ray));
      float sun = dot(n, ToSun);
      // The thick air carries light past the terminator and reddens it there.
      float light = pow(smoothstep(-0.22, 1.05, sun), 0.9) * 1.04;
      float coverage = saturate((TitanRadius - miss) / fwidth(miss) + 0.5);
      float3 color = 0;
      if (coverage > 0) color = titanSurface(n, facing) * light;
      color *= lerp(float3(1, 0.68, 0.42), 1, smoothstep(-0.15, 0.45, sun));
      color *= lerp(0.78, 1, sqrt(facing));
      float rimLight = smoothstep(-0.35, 0.6, sun);
      color += float3(0.95, 0.62, 0.24) * 0.32 * pow(1 - facing, 4) * rimLight;

      // Outside the limb: the orange haze thinning out, and the detached violet layer.
      float height = max(0, miss - TitanRadius) / TitanRadius;
      float limbLight = smoothstep(-0.45, 0.55, dot(limb, ToSun));
      float3 haze = float3(1, 0.62, 0.24) * 0.75 * exp(-height / 0.014);
      float layer = (height - 0.038) / 0.012;
      haze += float3(0.44, 0.4, 0.72) * 0.24 * exp(-layer * layer);
      haze += float3(0.9, 0.5, 0.2) * 0.1 * exp(-height / 0.06);
      haze *= limbLight;
      float hazeAlpha = 0.8 * exp(-height / 0.014) * limbLight;

      return lerp(float4(haze, hazeAlpha), float4(color, 1), coverage);
    }

    // Opacity of the rings, r in Saturn radii: C, B, Cassini division, A with the Encke gap.
    float ringOpacity(float r, float blur)
    {
      #define EDGE(at) smoothstep((at) - blur, (at) + blur, r)
      float opacity = 0.16 * (EDGE(1.24) - EDGE(1.526));
      opacity += 0.92 * (EDGE(1.526) - EDGE(1.95));
      opacity += 0.1 * (EDGE(1.95) - EDGE(2.025));
      opacity += 0.66 * (EDGE(2.025) - EDGE(2.27));
      opacity -= 0.5 * (EDGE(2.212) - EDGE(2.222));
      #undef EDGE
      // Ringlets fade out before they get finer than the screen can show.
      float coarse = (noise(float3(r * 24, 0, 0)) - 0.5) * saturate(1.5 - blur * 24);
      float fine = (noise(float3(r * 60, 5, 0)) - 0.5) * saturate(1.5 - blur * 60);
      return saturate(opacity * (1 + 0.35 * (coarse + fine)));
    }

    // Distance along the ray to the flattened globe, or -1. Units are Saturn radii.
    float hitSaturn(float3 origin, float3 ray, out float miss)
    {
      float3 squash = float3(1, 1 / SaturnPolar, 1);
      origin *= squash;
      ray *= squash;
      float a = dot(ray, ray), b = dot(origin, ray);
      float3 closest = origin - ray * (b / a);
      miss = length(closest);
      return (-b - sqrt(max(0, (1 - miss * miss) * a))) / a;
    }

    float4 saturn(float3 ray)
    {
      float3 origin = toBody(-SaturnCentre, SaturnAxis) / SaturnRadius;
      float3 r = toBody(ray, SaturnAxis);
      float3 sun = toBody(ToSun, SaturnAxis);

      float miss;
      float globeAt = hitSaturn(origin, r, miss);
      float globe = saturate((1 - miss) / fwidth(miss) + 0.5);
      float3 p = origin + r * globeAt;
      float3 n = normalize(p * float3(1, 1 / (SaturnPolar * SaturnPolar), 1));
      float latitude = p.y / SaturnPolar;
      float bands = noise(float3(latitude * 9, 0, 3)) * 0.6
        + noise(float3(latitude * 24, 0, 9)) * 0.4;
      float3 color = lerp(float3(0.84, 0.66, 0.43), float3(1, 0.88, 0.67), bands);
      color = lerp(color, float3(0.72, 0.62, 0.48), smoothstep(0.7, 1, abs(latitude)));
      float light = pow(saturate(dot(n, sun) * 1.05 + 0.02), 0.75);
      // The rings' shadow falls on the globe where the way to the sun crosses their plane.
      float toPlane = -p.y / sun.y;
      float shadow = toPlane > 0
        ? ringOpacity(length((p + sun * toPlane).xz), 0.03)
        : 0;
      color *= light * (1 - 0.8 * shadow) * lerp(0.7, 1, saturate(-dot(n, r)));

      float ringAt = -origin.y / r.y;
      float3 q = origin + r * ringAt;
      float radius = length(q.xz);
      float opacity = ringOpacity(radius, clamp(fwidth(radius) * 0.7, 0.003, 0.2));
      float shadeMiss;
      float shadeAt = hitSaturn(q, sun, shadeMiss);
      // Shaded only behind the globe, seen from the sun.
      float ringLight = shadeAt > 0 ? smoothstep(0.985, 1.015, shadeMiss) : 1;
      float3 ringColor = lerp(float3(0.62, 0.54, 0.44), float3(0.9, 0.81, 0.66),
        smoothstep(0.2, 0.9, opacity)) * lerp(0.03, 0.92, ringLight);

      float4 body = float4(color, 1) * globe;
      float4 ring = float4(ringColor, 1) * opacity * step(0, ringAt);
      return ringAt < globeAt
        ? ring + body * (1 - ring.a)
        : body + ring * (1 - body.a);
    }

    float4 frag(Varyings i) : SV_Target
    {
      float3 ray = normalize(i.ray);
      float4 color = titan(ray);
      color += saturn(ray) * (1 - color.a);
      // A grain below one display step hides banding in the dark gradients.
      float3 grain = float3(i.pos.xy, frac(_Time.y) * 61);
      color.rgb += (hash(grain) - 0.5) / 255 * step(0.004, color.g);
      color = saturate(color);
      if (_LinearOutput > 0.5) color.rgb = GammaToLinearSpace(color.rgb);
      return color;
    }

    // Depth only, where the bodies hide what lies behind them. The haze and the gaps in the
    // rings stay open.
    float4 fragDepth(Varyings i) : SV_Target
    {
      float3 ray = normalize(i.ray);
      float alpha = titan(ray).a;
      alpha += saturn(ray).a * (1 - alpha);
      clip(alpha - 0.5);
      return 0;
    }
    ENDCG

    // The menu's stars are transparent meshes around the camera, so they are drawn after this
    // quad. Only depth keeps them from shining through the bodies.
    Pass
    {
      ColorMask 0
      Cull Off
      ZWrite On

      CGPROGRAM
      #pragma vertex vert
      #pragma fragment fragDepth
      #pragma target 3.0
      ENDCG
    }

    Pass
    {
      // Premultiplied: the haze outside the limb adds light without hiding the stars.
      Blend One OneMinusSrcAlpha
      ColorMask RGB
      Cull Off
      ZWrite Off

      CGPROGRAM
      #pragma vertex vert
      #pragma fragment frag
      #pragma target 3.0
      ENDCG
    }
  }
}
