#version 330 core

uniform sampler2D AoInput;
uniform sampler2D SceneDepth;
uniform vec2 BlurStep;

in vec2 Uv;
layout(location = 0) out float OutAo;

void main()
{
    float CenterDepth = texture(SceneDepth, Uv).r;
    float CenterAo = texture(AoInput, Uv).r;
    if (CenterDepth >= 0.99999)
    {
        OutAo = 1.0;
        return;
    }

    const float Weights[5] = float[5](0.0625, 0.25, 0.375, 0.25, 0.0625);
    float Sum = 0.0;
    float WeightSum = 0.0;
    for (int Offset = -2; Offset <= 2; ++Offset)
    {
        vec2 SampleUv = Uv + BlurStep * float(Offset);
        float SampleAo = texture(AoInput, SampleUv).r;
        float SampleDepth = texture(SceneDepth, SampleUv).r;
        float DepthWeight = exp(-abs(SampleDepth - CenterDepth) * 500.0);
        float Weight = Weights[Offset + 2] * DepthWeight;
        Sum += SampleAo * Weight;
        WeightSum += Weight;
    }

    OutAo = WeightSum > 1e-6 ? (Sum / WeightSum) : CenterAo;
}
