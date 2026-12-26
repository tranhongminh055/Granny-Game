Shader "Custom/NightSkybox"
{
    Properties
    {
        _TopColor ("Zenith Color", Color) = (0.01, 0.015, 0.04, 1)
        _HorizonColor ("Horizon Color", Color) = (0.035, 0.045, 0.085, 1)
        _GroundColor ("Ground Color", Color) = (0.01, 0.01, 0.015, 1)
        _MoonColor ("Moon Color", Color) = (0.85, 0.9, 1.0, 1)
        _MoonDir ("Moon Direction", Vector) = (0.3, 0.45, -0.84, 0)
        _MoonSize ("Moon Size", Range(0.005, 0.15)) = 0.035
        _StarDensity ("Star Brightness", Range(0, 2)) = 0.9
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _TopColor;
            fixed4 _HorizonColor;
            fixed4 _GroundColor;
            fixed4 _MoonColor;
            float4 _MoonDir;
            float _MoonSize;
            float _StarDensity;

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 dir : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float h = d.y;

                // Night sky gradient
                fixed3 sky = h >= 0
                    ? lerp(_HorizonColor.rgb, _TopColor.rgb, pow(saturate(h), 0.6))
                    : lerp(_HorizonColor.rgb, _GroundColor.rgb, pow(saturate(-h), 0.4));

                // Stars above horizon
                if (h > 0.02)
                {
                    float3 grid = floor(d * 180.0);
                    float r = hash31(grid);
                    if (r > 0.994)
                    {
                        float star = smoothstep(0.994, 0.9995, r) * smoothstep(0.02, 0.25, h);
                        sky += star * _StarDensity * fixed3(0.85, 0.9, 1.0);
                    }
                }

                // Moon disc + soft halo
                float3 moonDir = normalize(_MoonDir.xyz);
                float moonDot = dot(d, moonDir);
                float moonDisc = smoothstep(1.0 - _MoonSize * _MoonSize * 0.5, 1.0 - _MoonSize * _MoonSize * 0.25, moonDot);
                float moonHalo = pow(saturate(moonDot), 48.0) * 0.25;
                sky += _MoonColor.rgb * (moonDisc + moonHalo);

                return fixed4(sky, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}

