#version 450

layout(set = 0, binding = 0, std140) uniform FrameData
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

layout(set = 1, binding = 0) uniform sampler2D SourceTexture;

layout(push_constant) uniform PostPushConstants
{
    vec4 Params;
} Push;

layout(location = 0) in vec2 TexCoord;
layout(location = 0) out vec4 OutColor;

void main()
{
    vec2 HalfTexel = Push.Params.xy * 0.5;
    vec3 C0 = clamp(texture(SourceTexture, TexCoord + vec2(-HalfTexel.x, -HalfTexel.y)).rgb, vec3(0.0), vec3(64.0));
    vec3 C1 = clamp(texture(SourceTexture, TexCoord + vec2( HalfTexel.x, -HalfTexel.y)).rgb, vec3(0.0), vec3(64.0));
    vec3 C2 = clamp(texture(SourceTexture, TexCoord + vec2(-HalfTexel.x,  HalfTexel.y)).rgb, vec3(0.0), vec3(64.0));
    vec3 C3 = clamp(texture(SourceTexture, TexCoord + vec2( HalfTexel.x,  HalfTexel.y)).rgb, vec3(0.0), vec3(64.0));
    vec3 Color = (C0 + C1 + C2 + C3) * 0.25;

    float Threshold = max(Frame.PostProcessParams1.y, 0.0);
    float Knee = max(Threshold * 0.5, 1e-4);
    float Brightness = max(Color.r, max(Color.g, Color.b));
    float Soft = clamp(Brightness - Threshold + Knee, 0.0, 2.0 * Knee);
    Soft = (Soft * Soft) / (4.0 * Knee + 1e-5);
    float Contribution = max(Soft, Brightness - Threshold) / max(Brightness, 1e-5);
    OutColor = vec4(Color * max(Contribution, 0.0), 1.0);
}
