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
} Frame;

layout(location = 0) in vec2 Ndc;
layout(location = 0) out vec4 FinalColor;

vec3 SafeNormalize(vec3 Value, vec3 Fallback)
{
    float LengthSq = dot(Value, Value);
    if (LengthSq > 1e-10)
    {
        return Value * inversesqrt(LengthSq);
    }
    return Fallback;
}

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
    vec4 WorldClip = Frame.InverseViewProjection * vec4(Ndc.x, -Ndc.y, 1.0, 1.0);
    float InvW = abs(WorldClip.w) > 1e-9 ? (1.0 / WorldClip.w) : 1.0;
    vec3 WorldPoint = WorldClip.xyz * InvW;
    vec3 RayDir = SafeNormalize(WorldPoint - Frame.CameraPosition.xyz, vec3(0.0, 1.0, 0.0));

    vec3 Zenith = pow(max(Frame.SkyZenith.rgb, vec3(0.0)), vec3(2.2));
    vec3 Horizon = pow(max(Frame.SkyHorizon.rgb, vec3(0.0)), vec3(2.2));
    vec3 Ground = pow(max(Frame.SkyGround.rgb, vec3(0.0)), vec3(2.2));

    vec3 SkyLinear = Horizon;
    if (RayDir.y >= 0.0)
    {
        float Factor = pow(clamp(RayDir.y, 0.0, 1.0), 0.55);
        SkyLinear = mix(Horizon, Zenith, Factor);
    }
    else
    {
        float Factor = pow(clamp(-RayDir.y, 0.0, 1.0), 0.45);
        SkyLinear = mix(Horizon, Ground, Factor);
    }

    if (Frame.Counts.x > 0)
    {
        vec3 SunDir = SafeNormalize(-Frame.DirLightDirections[0].xyz, vec3(0.0, 1.0, 0.0));
        float SunDot = max(dot(RayDir, SunDir), 0.0);
        float AboveHorizon = smoothstep(-0.08, 0.08, RayDir.y);
        float SunHalo = (pow(SunDot, 32.0) * 0.25 + pow(SunDot, 256.0) * 0.65) * AboveHorizon;
        SkyLinear += max(Frame.DirLightRadiances[0].xyz, vec3(0.0)) * SunHalo;
    }

    if (Frame.SkyHorizon.w > 0.5 && Frame.FogColorDensity.w > 0.0)
    {
        vec3 FogLinear = pow(max(Frame.FogColorDensity.rgb, vec3(0.0)), vec3(2.2));
        float HorizonBand = pow(1.0 - clamp(abs(RayDir.y), 0.0, 1.0), 4.0);
        float HazeAmount = clamp(1.0 - exp(-Frame.FogColorDensity.w * 25.0), 0.0, 0.85) * HorizonBand;
        SkyLinear = mix(SkyLinear, FogLinear, HazeAmount);
    }

    vec3 SrgbColor = pow(AcesToneMap(max(SkyLinear, vec3(0.0))), vec3(1.0 / 2.2));
    FinalColor = vec4(SrgbColor, 1.0);
}
