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

uniform sampler2D SceneDepth;

in vec2 Uv;
layout(location = 0) out float OutAo;

const vec3 SsaoKernel[16] = vec3[16](
    vec3(0.04977, 0.04471, 0.04996),
    vec3(-0.07071, 0.05657, 0.05657),
    vec3(0.02828, -0.09899, 0.06364),
    vec3(-0.09192, -0.07778, 0.08485),
    vec3(0.14142, 0.03536, 0.09899),
    vec3(-0.03536, 0.17678, 0.10607),
    vec3(0.16971, -0.14142, 0.12728),
    vec3(-0.22627, 0.08485, 0.14142),
    vec3(0.08485, 0.26870, 0.16971),
    vec3(-0.19799, -0.25456, 0.18385),
    vec3(0.35355, -0.07071, 0.21213),
    vec3(-0.28284, 0.28284, 0.24042),
    vec3(0.14142, -0.45255, 0.25456),
    vec3(-0.48083, -0.21213, 0.28284),
    vec3(0.38184, 0.42426, 0.31113),
    vec3(-0.11314, 0.62225, 0.36770)
);

const float NoiseAngles[16] = float[16](
    0.0, 3.141593, 0.785398, 3.926991,
    4.712389, 1.570796, 5.497787, 2.356194,
    1.178097, 4.319690, 0.392699, 3.534292,
    5.890486, 2.748894, 5.105088, 1.963495
);

vec3 SafeNormalize(vec3 Value, vec3 Fallback)
{
    float LengthSq = dot(Value, Value);
    if (LengthSq > 1e-10)
    {
        return Value * inversesqrt(LengthSq);
    }
    return Fallback;
}

vec3 ReconstructWorldPos(vec2 SampleUv, float Depth)
{
    vec4 Clip = vec4(SampleUv.x * 2.0 - 1.0, SampleUv.y * 2.0 - 1.0, Depth, 1.0);
    vec4 World = Frame.InverseViewProjection * Clip;
    float InvW = abs(World.w) > 1e-9 ? (1.0 / World.w) : 1.0;
    return World.xyz * InvW;
}

void main()
{
    float CenterDepth = texture(SceneDepth, Uv).r;
    if (CenterDepth >= 0.99999)
    {
        OutAo = 1.0;
        return;
    }

    vec2 TexelSize = Frame.ViewportParams.zw;
    vec3 CenterPos = ReconstructWorldPos(Uv, CenterDepth);
    vec3 ViewDir = SafeNormalize(Frame.CameraPosition.xyz - CenterPos, vec3(0.0, 0.0, 1.0));

    vec2 UvRight = Uv + vec2(TexelSize.x, 0.0);
    vec2 UvLeft = Uv - vec2(TexelSize.x, 0.0);
    vec2 UvUp = Uv + vec2(0.0, TexelSize.y);
    vec2 UvDown = Uv - vec2(0.0, TexelSize.y);

    float DepthRight = texture(SceneDepth, UvRight).r;
    float DepthLeft = texture(SceneDepth, UvLeft).r;
    float DepthUp = texture(SceneDepth, UvUp).r;
    float DepthDown = texture(SceneDepth, UvDown).r;

    vec3 PosRight = ReconstructWorldPos(UvRight, DepthRight);
    vec3 PosLeft = ReconstructWorldPos(UvLeft, DepthLeft);
    vec3 PosUp = ReconstructWorldPos(UvUp, DepthUp);
    vec3 PosDown = ReconstructWorldPos(UvDown, DepthDown);

    vec3 dPx = abs(DepthRight - CenterDepth) < abs(DepthLeft - CenterDepth)
        ? (PosRight - CenterPos)
        : (CenterPos - PosLeft);
    vec3 dPy = abs(DepthUp - CenterDepth) < abs(DepthDown - CenterDepth)
        ? (PosUp - CenterPos)
        : (CenterPos - PosDown);

    vec3 Normal = SafeNormalize(cross(dPx, dPy), ViewDir);
    if (dot(Normal, ViewDir) < 0.0)
    {
        Normal = -Normal;
    }

    int TopDownX = int(gl_FragCoord.x);
    int TopDownY = int(Frame.ViewportParams.y) - 1 - int(gl_FragCoord.y);
    int NoiseIdx = ((TopDownY & 3) * 4) + (TopDownX & 3);
    float Angle = NoiseAngles[NoiseIdx];
    float CosA = cos(Angle);
    float SinA = sin(Angle);

    vec3 UpAxis = abs(Normal.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 Tangent = SafeNormalize(cross(UpAxis, Normal), vec3(1.0, 0.0, 0.0));
    vec3 Bitangent = cross(Normal, Tangent);
    vec3 RotT = Tangent * CosA + Bitangent * SinA;
    vec3 RotB = -Tangent * SinA + Bitangent * CosA;

    float Radius = max(Frame.PostProcessParams2.y, 0.001);
    float Intensity = max(Frame.PostProcessParams2.z, 0.0);
    float Bias = max(Frame.PostProcessParams2.w, 0.0);
    float CenterDist = length(CenterPos - Frame.CameraPosition.xyz);

    float Occlusion = 0.0;
    for (int Index = 0; Index < 16; ++Index)
    {
        vec3 K = SsaoKernel[Index];
        vec3 Offset = (RotT * K.x + RotB * K.y + Normal * K.z) * Radius;
        vec3 SampleWorld = CenterPos + Offset;
        vec4 SampleClip = Frame.ViewProjection * vec4(SampleWorld, 1.0);
        if (SampleClip.w <= 1e-6)
        {
            continue;
        }
        vec3 SampleProj = SampleClip.xyz / SampleClip.w;
        vec2 SampleUv = SampleProj.xy * 0.5 + 0.5;
        if (SampleUv.x < 0.0 || SampleUv.x > 1.0 ||
            SampleUv.y < 0.0 || SampleUv.y > 1.0)
        {
            continue;
        }
        float SurfaceDepth = texture(SceneDepth, SampleUv).r;
        if (SurfaceDepth >= 0.99999)
        {
            continue;
        }
        vec3 SurfacePos = ReconstructWorldPos(SampleUv, SurfaceDepth);
        float SurfaceDist = length(SurfacePos - Frame.CameraPosition.xyz);
        float SampleDist = length(SampleWorld - Frame.CameraPosition.xyz);
        if (SurfaceDist + Bias < SampleDist)
        {
            float RangeCheck = smoothstep(0.0, 1.0,
                Radius / max(abs(CenterDist - SurfaceDist), 1e-4));
            Occlusion += RangeCheck;
        }
    }

    OutAo = 1.0 - clamp((Occlusion / 16.0) * Intensity, 0.0, 1.0);
}
