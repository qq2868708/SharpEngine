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

uniform sampler2D HdrScene;
uniform sampler2D SceneDepth;
uniform sampler2D SsaoMap;
uniform sampler2D BloomMap;

in vec2 Uv;
layout(location = 0) out vec4 FinalColor;

vec3 AcesToneMap(vec3 Color)
{
    const float A = 2.51;
    const float B = 0.03;
    const float C = 2.43;
    const float D = 0.59;
    const float E = 0.14;
    return clamp((Color * (A * Color + B)) / (Color * (C * Color + D) + E), 0.0, 1.0);
}

void main()
{
    vec3 Hdr = max(texture(HdrScene, Uv).rgb, vec3(0.0));
    float Depth = texture(SceneDepth, Uv).r;
    gl_FragDepth = Depth;

    if (Frame.PostProcessParams2.x > 0.5 && Depth < 0.99999)
    {
        float Ao = texture(SsaoMap, Uv).r;
        float Peak = max(Hdr.r, max(Hdr.g, Hdr.b));
        float HighlightKeep = clamp(Peak * 0.25, 0.0, 0.75);
        Hdr *= mix(Ao, 1.0, HighlightKeep);
    }

    if (Frame.PostProcessParams1.x > 0.5)
    {
        vec3 Bloom = max(texture(BloomMap, Uv).rgb, vec3(0.0));
        Hdr += Bloom * max(Frame.PostProcessParams1.z, 0.0);
    }

    float Exposure = max(Frame.PostProcessParams0.y, 0.0);
    Hdr = max(Hdr * Exposure, vec3(0.0));

    int ToneMode = int(Frame.PostProcessParams0.x + 0.5);
    vec3 Mapped;
    if (ToneMode == 0)
    {
        Mapped = clamp(Hdr, 0.0, 1.0);
    }
    else if (ToneMode == 2)
    {
        Mapped = Hdr / (vec3(1.0) + Hdr);
    }
    else
    {
        Mapped = AcesToneMap(Hdr);
    }

    float Vignette = clamp(Frame.PostProcessParams0.z, 0.0, 1.0);
    if (Vignette > 0.0)
    {
        vec2 Centered = Uv * 2.0 - 1.0;
        float VignetteFactor = clamp(1.0 - dot(Centered, Centered) * Vignette * 0.5, 0.0, 1.0);
        Mapped *= VignetteFactor;
    }

    vec3 Srgb = pow(clamp(Mapped, 0.0, 1.0), vec3(1.0 / 2.2));
    FinalColor = vec4(Srgb, 1.0);
}
