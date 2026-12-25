#version 330 core

layout(std140) uniform FrameData
{
    mat4 ViewProjection;
    mat4 ShadowViewProjection;
    vec4 CameraPosition;
    vec4 SkyRadiance;
    vec4 ShadowParams;
    ivec4 Counts;
    vec4 DirLightDirections[8];
    vec4 DirLightRadiances[8];
    vec4 PointLightPosRange[32];
    vec4 PointLightRadiances[32];
    vec4 SpotLightPosRange[16];
    vec4 SpotLightDirInner[16];
    vec4 SpotLightRadOuter[16];
    mat4 InverseViewProjection;
    vec4 SkyZenith;
    vec4 SkyHorizon;
    vec4 SkyGround;
    vec4 FogColorDensity;
    vec4 PostProcessParams0;
    vec4 PostProcessParams1;
    vec4 PostProcessParams2;
    vec4 ViewportParams;
} Frame;

uniform sampler2D SourceTexture;
uniform vec2 SrcTexelSize;

in vec2 Uv;
layout(location = 0) out vec4 OutColor;

void main()
{
    float Radius = max(Frame.PostProcessParams1.w, 0.1);
    vec2 D = SrcTexelSize * Radius;
    vec3 Sum = vec3(0.0);
    Sum += texture(SourceTexture, Uv + vec2(-D.x, D.y)).rgb * 1.0;
    Sum += texture(SourceTexture, Uv + vec2(0.0, D.y)).rgb * 2.0;
    Sum += texture(SourceTexture, Uv + vec2(D.x, D.y)).rgb * 1.0;
    Sum += texture(SourceTexture, Uv + vec2(-D.x, 0.0)).rgb * 2.0;
    Sum += texture(SourceTexture, Uv).rgb * 4.0;
    Sum += texture(SourceTexture, Uv + vec2(D.x, 0.0)).rgb * 2.0;
    Sum += texture(SourceTexture, Uv + vec2(-D.x, -D.y)).rgb * 1.0;
    Sum += texture(SourceTexture, Uv + vec2(0.0, -D.y)).rgb * 2.0;
    Sum += texture(SourceTexture, Uv + vec2(D.x, -D.y)).rgb * 1.0;
    OutColor = vec4(max(Sum * (1.0 / 16.0), vec3(0.0)), 1.0);
}
