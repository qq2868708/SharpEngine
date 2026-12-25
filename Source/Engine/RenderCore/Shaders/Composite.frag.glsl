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

layout(set = 1, binding = 0) uniform sampler2D SceneColor;
layout(set = 1, binding = 1) uniform sampler2D SceneDepth;
layout(set = 1, binding = 2) uniform sampler2D SsaoTexture;
layout(set = 1, binding = 3) uniform sampler2D BloomTexture;

layout(location = 0) in vec2 TexCoord;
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
    vec3 Hdr = max(texture(SceneColor, TexCoord).rgb, vec3(0.0));
    float Depth = texture(SceneDepth, TexCoord).r;

    if (Frame.PostProcessParams2.x > 0.5 && Depth < 0.99999)
    {
        float Ao = texture(SsaoTexture, TexCoord).r;
        float MaxChannel = max(Hdr.r, max(Hdr.g, Hdr.b));
        float HighlightKeep = clamp(MaxChannel * 0.25, 0.0, 0.75);
        Hdr *= mix(Ao, 1.0, HighlightKeep);
    }

    if (Frame.PostProcessParams1.x > 0.5)
    {
        vec3 Bloom = max(texture(BloomTexture, TexCoord).rgb, vec3(0.0));
        Hdr += Bloom * Frame.PostProcessParams1.z;
    }

    Hdr *= Frame.PostProcessParams0.y;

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

    float Vignette = Frame.PostProcessParams0.z;
    if (Vignette > 0.0)
    {
        vec2 Centered = TexCoord * 2.0 - 1.0;
        float VigFactor = clamp(1.0 - dot(Centered, Centered) * Vignette * 0.5, 0.0, 1.0);
        Mapped *= VigFactor;
    }

    vec3 Srgb = pow(clamp(Mapped, 0.0, 1.0), vec3(1.0 / 2.2));
    FinalColor = vec4(Srgb, 1.0);
    gl_FragDepth = Depth;
}
