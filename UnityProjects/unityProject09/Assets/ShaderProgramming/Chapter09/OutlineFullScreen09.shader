Shader "ShaderProgramming/Chapter9/OutlineFullscreen09"
{
    Properties
    {
        _OutlineColor ("Outline Color", Color) = (0,0,0,1)
        _Threshold ("Threshold", Range(0,0.05)) = 0.003
        _Sharpness ("Sharpness", Range(1,20)) = 8
        _Feather ("Feather", Range(0.0001,0.02)) = 0.002
        _Thickness ("Thickness", Range(0,5)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }

        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "OutlineFullscreen"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half4 _OutlineColor;
            float _Threshold;
            float _Sharpness;
            float _Feather;
            float _Thickness;

            TEXTURE2D_X_FLOAT(_CameraDepthTexture);
            SAMPLER(sampler_CameraDepthTexture);

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                float2 texel = (_Thickness / _ScreenParams.xy);

                float dC = LinearEyeDepth(SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv).r, _ZBufferParams);
                float dL = LinearEyeDepth(SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv + float2(-texel.x, 0)).r, _ZBufferParams);
                float dR = LinearEyeDepth(SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv + float2( texel.x, 0)).r, _ZBufferParams);
                float dU = LinearEyeDepth(SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv + float2(0,  texel.y)).r, _ZBufferParams);
                float dD = LinearEyeDepth(SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv + float2(0, -texel.y)).r, _ZBufferParams);

                float edge = max(max(abs(dC - dL), abs(dC - dR)), max(abs(dC - dU), abs(dC - dD)));
                edge *= _Sharpness;
                edge = smoothstep(_Threshold, _Threshold + _Feather, edge);

                half3 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv).rgb;
                half3 col = lerp(scene, _OutlineColor.rgb, edge);
                return half4(col, 1.0h);
            }
            ENDHLSL
        }
    }
}