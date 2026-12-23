Shader "ClothCore/ClothDoubleSided"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.78, 0.14, 0.24, 1)
        _Sheen ("Fabric Sheen", Range(0, 1)) = 0.65
        _GridStrength ("Pattern Grid Strength", Range(0, 0.35)) = 0.10
        _GridScale ("Pattern Grid Scale (1/m)", Float) = 20.0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            Name "StudioLit"
            // SRPDefaultUnlit hem 2D URP Renderer hem 3D URP Renderer'da çizilir
            Tags { "LightMode"="SRPDefaultUnlit" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Sheen;
                half _GridStrength;
                half _GridScale;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = normInputs.normalWS;
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                // Çift taraflı kumaş: arka yüzde normali ters çevir
                half3 N = normalize(IN.normalWS) * (facing >= 0 ? 1.0h : -1.0h);
                half3 V = normalize(GetWorldSpaceViewDir(IN.positionWS));

                // 3-noktalı moda stüdyosu ışığı (Key + Fill + Rim)
                half3 LKey  = normalize(half3(0.45h, 0.72h, 0.53h));
                half3 LFill = normalize(half3(-0.65h, 0.30h, 0.65h));
                half3 LRim  = normalize(half3(0.10h, 0.45h, -0.88h));

                half keyDiff  = saturate((dot(N, LKey) + 0.22h) / 1.22h);
                half fillDiff = saturate((dot(N, LFill) + 0.30h) / 1.30h);
                half rimDiff  = saturate(dot(N, LRim));

                half3 HKey = normalize(LKey + V);
                half ndv = saturate(dot(N, V));
                half fresnel = pow(1.0h - ndv, 3.0h);
                half spec = pow(saturate(dot(N, HKey)), 22.0h) * _Sheen * 0.45h;

                half3 lightSum = half3(0.16h, 0.17h, 0.20h)
                               + half3(0.95h, 0.92h, 0.88h) * keyDiff * 0.90h
                               + half3(0.55h, 0.62h, 0.75h) * fillDiff * 0.35h
                               + half3(0.80h, 0.85h, 0.95h) * rimDiff * fresnel * 0.45h;

                half3 sheenTerm = (fresnel * _Sheen * 0.40h + spec) * half3(1.0h, 0.97h, 0.94h);

                // 2D kalıp UV üzerinde hafif ölçü ızgarası (_GridStrength = 0 ise kapalı)
                half3 albedo = _BaseColor.rgb;
                if (_GridStrength > 0.001h)
                {
                    float2 g = abs(frac(IN.uv * _GridScale - 0.5) - 0.5) / max(fwidth(IN.uv * _GridScale), 1e-4);
                    half lineMask = 1.0h - saturate(min(g.x, g.y));
                    albedo = lerp(albedo, albedo * 1.22h + 0.07h, lineMask * _GridStrength);
                }

                // Arka yüzü hafif daha koyu yaparak iç/dış katları ayır
                if (facing < 0) albedo *= 0.82h;

                half3 color = albedo * lightSum + sheenTerm;
                return half4(color, _BaseColor.a);
            }
            ENDHLSL
        }
    }
}
