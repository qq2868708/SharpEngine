#version 450

layout(set = 1, binding = 0) uniform sampler2D SourceTexture;

layout(push_constant) uniform PostPushConstants
{
    vec4 Params;
} Push;

layout(location = 0) in vec2 TexCoord;
layout(location = 0) out vec4 OutColor;

void main()
{
    vec2 Delta = Push.Params.xy * Push.Params.z;
    vec3 Result = texture(SourceTexture, TexCoord + vec2(-Delta.x, -Delta.y)).rgb * 1.0;
    Result += texture(SourceTexture, TexCoord + vec2( 0.0, -Delta.y)).rgb * 2.0;
    Result += texture(SourceTexture, TexCoord + vec2( Delta.x, -Delta.y)).rgb * 1.0;
    Result += texture(SourceTexture, TexCoord + vec2(-Delta.x,  0.0)).rgb * 2.0;
    Result += texture(SourceTexture, TexCoord).rgb * 4.0;
    Result += texture(SourceTexture, TexCoord + vec2( Delta.x,  0.0)).rgb * 2.0;
    Result += texture(SourceTexture, TexCoord + vec2(-Delta.x,  Delta.y)).rgb * 1.0;
    Result += texture(SourceTexture, TexCoord + vec2( 0.0,  Delta.y)).rgb * 2.0;
    Result += texture(SourceTexture, TexCoord + vec2( Delta.x,  Delta.y)).rgb * 1.0;
    Result *= (1.0 / 16.0);
    OutColor = vec4(max(Result, vec3(0.0)), 1.0);
}
