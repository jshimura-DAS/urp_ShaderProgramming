Shader "ShaderProgramming/Chapter10/Grayscale10"
{
	Properties
	{
		_Intensity ("Intensity", Range(0,1)) = 1
	}

	SubShader
	{
		Tags { "RenderPipeline"="UniversalPipeline" }
		Cull Off
		ZWrite Off
		ZTest Always

		Pass
		{
			Name "Grayscale"

			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag

			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

			float _Intensity;

			half4 Frag(Varyings input) : SV_Target
			{
				half3 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
				half luma = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
				half3 gray = half3(luma, luma, luma);
				return half4(lerp(color, gray, _Intensity), 1.0h);
				// return half4(1, 0, 0, 1); 
			}
			ENDHLSL
		}
	}
}