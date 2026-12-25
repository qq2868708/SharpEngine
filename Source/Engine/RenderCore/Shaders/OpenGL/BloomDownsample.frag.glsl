#version 330 core

uniform sampler2D SourceTexture;
uniform vec2 SrcTexelSize;

in vec2 Uv;
layout(location = 0) out vec4 OutColor;

void main()
{
    vec2 T = SrcTexelSize;
    vec3 A = texture(SourceTexture, Uv + vec2(-2.0, 2.0) * T).rgb;
    vec3 B = texture(SourceTexture, Uv + vec2(0.0, 2.0) * T).rgb;
    vec3 C = texture(SourceTexture, Uv + vec2(2.0, 2.0) * T).rgb;

    vec3 D = texture(SourceTexture, Uv + vec2(-1.0, 1.0) * T).rgb;
    vec3 E = texture(SourceTexture, Uv + vec2(1.0, 1.0) * T).rgb;

    vec3 F = texture(SourceTexture, Uv + vec2(-2.0, 0.0) * T).rgb;
    vec3 G = texture(SourceTexture, Uv).rgb;
    vec3 H = texture(SourceTexture, Uv + vec2(2.0, 0.0) * T).rgb;

    vec3 I = texture(SourceTexture, Uv + vec2(-1.0, -1.0) * T).rgb;
    vec3 J = texture(SourceTexture, Uv + vec2(1.0, -1.0) * T).rgb;

    vec3 K = texture(SourceTexture, Uv + vec2(-2.0, -2.0) * T).rgb;
    vec3 L = texture(SourceTexture, Uv + vec2(0.0, -2.0) * T).rgb;
    vec3 M = texture(SourceTexture, Uv + vec2(2.0, -2.0) * T).rgb;

    vec3 Result = G * 0.125;
    Result += (A + C + K + M) * 0.03125;
    Result += (B + F + H + L) * 0.0625;
    Result += (D + E + I + J) * 0.125;
    OutColor = vec4(max(Result, vec3(0.0)), 1.0);
}
