Shader "Custom/JellyShader"
{
    Properties
    {
        _BaseColor   ("Base Color", Color)                  = (1, 1, 1, 1)
        _Smoothness  ("Smoothness", Range(0, 1))            = 0.5
        _SpecColor   ("Specular Color", Color)              = (0.2, 0.2, 0.2, 1)
    }
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType"     = "Opaque"
            "Queue"          = "Geometry"
        }
        LOD 300

        // ------------------------------------------------------------------
        // Forward Lit Pass
        // ------------------------------------------------------------------
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile_instancing
            #pragma exclude_renderers gles gles3
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _USE_COMPUTE_BUFFER

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Smoothness;
                float4 _SpecColor;
            CBUFFER_END

            #if defined(SHADER_API_D3D11) || defined(SHADER_API_D3D12) || defined(SHADER_API_METAL) || defined(SHADER_API_VULKAN)
            StructuredBuffer<float3> _CurrentPosition;
            #define HAS_BUFFER_ACCESS
            #endif

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes IN, uint id : SV_VertexID)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);

                float3 posOS = IN.positionOS.xyz;
                #if defined(HAS_BUFFER_ACCESS) && defined(_USE_COMPUTE_BUFFER)
                posOS = _CurrentPosition[id];
                #endif

                float3 posWS   = TransformObjectToWorld(posOS);
                OUT.positionHCS = TransformWorldToHClip(posWS);
                OUT.positionWS  = posWS;
                OUT.normalWS    = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            float4 frag(Varyings IN) : SV_Target
            {
                float3 normalWS  = normalize(IN.normalWS);
                float3 viewDirWS = normalize(GetWorldSpaceViewDir(IN.positionWS));

                // Ambient: spherical harmonics (same as Simple Lit)
                float3 ambient = SampleSH(normalWS);

                // Main directional light (with optional shadow)
                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                #else
                Light mainLight = GetMainLight();
                #endif

                float  NdotL     = saturate(dot(normalWS, mainLight.direction));
                float3 mainAtten = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
                float3 diffuse   = mainAtten * NdotL;

                // Blinn-Phong specular
                float  specPower = exp2(10.0 * _Smoothness + 1.0);
                float3 halfDir   = normalize(mainLight.direction + viewDirWS);
                float  NdotH     = saturate(dot(normalWS, halfDir));
                float3 specular  = mainAtten * _SpecColor.rgb * pow(NdotH, specPower) * NdotL;

                // Additional point / spot lights
                uint addLightsCount = GetAdditionalLightsCount();
                for (uint i = 0; i < addLightsCount; i++)
                {
                    Light light     = GetAdditionalLight(i, IN.positionWS);
                    float3 addAtten = light.color * (light.distanceAttenuation * light.shadowAttenuation);
                    float  addNdotL = saturate(dot(normalWS, light.direction));
                    diffuse        += addAtten * addNdotL;
                    halfDir         = normalize(light.direction + viewDirWS);
                    NdotH           = saturate(dot(normalWS, halfDir));
                    specular       += addAtten * _SpecColor.rgb * pow(NdotH, specPower) * addNdotL;
                }

                float3 finalColor = _BaseColor.rgb * (ambient + diffuse) + specular;
                return float4(finalColor, _BaseColor.a);
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        // Shadow Caster Pass (also reads the compute buffer for displacement)
        // ------------------------------------------------------------------
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma exclude_renderers gles gles3
            #pragma shader_feature_local _USE_COMPUTE_BUFFER

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Smoothness;
                float4 _SpecColor;
            CBUFFER_END

            #if defined(SHADER_API_D3D11) || defined(SHADER_API_D3D12) || defined(SHADER_API_METAL) || defined(SHADER_API_VULKAN)
            StructuredBuffer<float3> _CurrentPosition;
            #define HAS_BUFFER_ACCESS
            #endif

            struct ShadowAttribs
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 ShadowVert(ShadowAttribs IN, uint id : SV_VertexID) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                float3 posOS = IN.positionOS.xyz;
                #if defined(HAS_BUFFER_ACCESS) && defined(_USE_COMPUTE_BUFFER)
                posOS = _CurrentPosition[id];
                #endif

                float3 posWS    = TransformObjectToWorld(posOS);
                float3 normalWS = TransformObjectToWorldNormal(IN.normalOS);
                float4 posHCS   = TransformWorldToHClip(ApplyShadowBias(posWS, normalWS, _MainLightPosition.xyz));

                #if UNITY_REVERSED_Z
                posHCS.z = min(posHCS.z, posHCS.w * UNITY_NEAR_CLIP_VALUE);
                #else
                posHCS.z = max(posHCS.z, posHCS.w * UNITY_NEAR_CLIP_VALUE);
                #endif
                return posHCS;
            }

            half4 ShadowFrag(float4 posHCS : SV_POSITION) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
