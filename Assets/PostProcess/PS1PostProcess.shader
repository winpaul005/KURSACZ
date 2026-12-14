Shader "Hidden/Custom/PS1"
{
    HLSLINCLUDE

    #pragma target 4.5

    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
    #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

    struct Attributes
    {
        uint vertexID : SV_VertexID;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float2 texcoord : TEXCOORD0;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    Varyings Vert(Attributes input)
    {
        Varyings output;

        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        output.positionCS =
            GetFullScreenTriangleVertexPosition(input.vertexID);

        output.texcoord =
            GetFullScreenTriangleTexCoord(input.vertexID);

        return output;
    }

    TEXTURE2D_X(_InputTexture);

    float _Intensity;
    float _ColorBits;
    float _Dithering;
    float4 _Resolution;

    static const float ditherMatrix[16] =
    {
         0,  8,  2, 10,
        12,  4, 14,  6,
         3, 11,  1,  9,
        15,  7, 13,  5
    };

    float GetDither(float2 pixel)
    {
        int x = (int)pixel.x % 4;
        int y = (int)pixel.y % 4;

        return (ditherMatrix[y * 4 + x] + 0.5) / 16.0 - 0.5;
    }

    float4 Frag(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        float2 uv = input.texcoord;
        float2 resolution = _Resolution.xy;


        float2 pixel = floor(uv * resolution);


        float2 pixelUV = (pixel + 0.5) / resolution;


        float3 original = SAMPLE_TEXTURE2D_X(
            _InputTexture,
            s_linear_clamp_sampler,
            uv * _RTHandleScale.xy
        ).rgb;


        float3 color = SAMPLE_TEXTURE2D_X(
            _InputTexture,
            s_point_clamp_sampler,
            pixelUV * _RTHandleScale.xy
        ).rgb;


        color = LinearToSRGB(saturate(color));


        float levels = exp2(_ColorBits) - 1.0;


        float dither = GetDither(pixel);
        color += dither * _Dithering / levels;

        color = floor(saturate(color) * levels + 0.5) / levels;

        color = SRGBToLinear(color);

        return float4(
            lerp(original, color, _Intensity),
            1.0
        );
    }

    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }

        Pass
        {
            Name "PS1 Post Process"

            ZWrite Off
            ZTest Always
            Blend Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
    }

    Fallback Off
}
