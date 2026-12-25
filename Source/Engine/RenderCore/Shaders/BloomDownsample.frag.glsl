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
    vec2 T = Push.Params.xy;
    vec3 A = texture(SourceTexture, TexCoord + vec2(-2.0, -2.0) * T).rgb;
    vec3 B = texture(SourceTexture, TexCoord + vec2( 0.0, -2.0) * T).rgb;
    vec3 C = texture(SourceTexture, TexCoord + vec2( 2.0, -2.0) * T).rgb;
    vec3 D = texture(SourceTexture, TexCoord + vec2(-1.0, -1.0) * T).rgb;
    vec3 E = texture(SourceTexture, TexCoord + vec2( 1.0, -1.0) * T).rgb;
    vec3 F = texture(SourceTexture, TexCoord + vec2(-2.0,  0.0) * T).rgb;
    vec3 G = texture(SourceTexture, TexCoord).rgb;
    vec3 H = texture(SourceTexture, TexCoord + vec2( 2.0,  0.0) * T).rgb;
    vec3 I = texture(SourceTexture, TexCoord + vec2(-1.0,  1.0) * T).rgb;
    vec3 J = texture(SourceTexture, TexCoord + vec2( 1.0,  1.0) * T).rgb;
    vec3 K = texture(SourceTexture, TexCoord + vec2(-2.0,  2.0) * T).rgb;
    vec3 L = texture(SourceTexture, TexCoord + vec2( 0.0,  2.0) * T).rgb;
    vec3 M = texture(SourceTexture, TexCoord + vec2( 2.0,  2.0) * T).rgb;

    vec3 Result = G * 0.125;
    Result += (A + C + K + M) * 0.03125;
    Result += (B + F + H + L) * 0.0625;
    Result += (D + E + I + J) * 0.125;
    OutColor = vec4(max(Result, vec3(0.0)), 1.0);
}
