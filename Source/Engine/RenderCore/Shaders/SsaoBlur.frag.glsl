#version 450

layout(set = 1, binding = 0) uniform sampler2D SsaoInput;
layout(set = 1, binding = 1) uniform sampler2D SceneDepth;

layout(push_constant) uniform PostPushConstants
{
    vec4 Params;
} Push;

layout(location = 0) in vec2 TexCoord;
layout(location = 0) out vec4 OutColor;

void main()
{
    const float Weights[5] = float[5](0.0625, 0.25, 0.375, 0.25, 0.0625);
    float CenterDepth = texture(SceneDepth, TexCoord).r;
    float CenterAo = texture(SsaoInput, TexCoord).r;
    if (CenterDepth >= 0.99999)
    {
        OutColor = vec4(1.0, 0.0, 0.0, 1.0);
        return;
    }

    vec2 Step = Push.Params.xy;
    float Sum = 0.0;
    float WeightSum = 0.0;
    for (int Offset = -2; Offset <= 2; ++Offset)
    {
        vec2 SampleUv = clamp(TexCoord + Step * float(Offset), vec2(0.0), vec2(1.0));
        float SampleDepth = texture(SceneDepth, SampleUv).r;
        float SampleAo = texture(SsaoInput, SampleUv).r;
        float DepthWeight = exp(-abs(SampleDepth - CenterDepth) * 500.0);
        float Weight = Weights[Offset + 2] * DepthWeight;
        Sum += SampleAo * Weight;
        WeightSum += Weight;
    }

    float Ao = WeightSum > 1e-6 ? (Sum / WeightSum) : CenterAo;
    OutColor = vec4(clamp(Ao, 0.0, 1.0), 0.0, 0.0, 1.0);
}
