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

layout(set = 1, binding = 0) uniform sampler2D SceneDepth;

layout(location = 0) in vec2 TexCoord;
layout(location = 0) out vec4 OutColor;

const vec3 SsaoKernel[16] = vec3[16](
    vec3( 0.04977,  0.04471, 0.04996),
    vec3(-0.07071,  0.05657, 0.05657),
    vec3( 0.02828, -0.09899, 0.06364),
    vec3(-0.09192, -0.07778, 0.08485),
    vec3( 0.14142,  0.03536, 0.09899),
    vec3(-0.03536,  0.17678, 0.10607),
    vec3( 0.16971, -0.14142, 0.12728),
    vec3(-0.22627,  0.08485, 0.14142),
    vec3( 0.08485,  0.26870, 0.16971),
    vec3(-0.19799, -0.25456, 0.18385),
    vec3( 0.35355, -0.07071, 0.21213),
    vec3(-0.28284,  0.28284, 0.24042),
    vec3( 0.14142, -0.45255, 0.25456),
    vec3(-0.48083, -0.21213, 0.28284),
    vec3( 0.38184,  0.42426, 0.31113),
    vec3(-0.11314,  0.62225, 0.36770)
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

vec3 ReconstructWorldPosition(vec2 Uv, float Depth)
{
    vec4 Clip = vec4(Uv.x * 2.0 - 1.0, 1.0 - Uv.y * 2.0, Depth, 1.0);
    vec4 World = Frame.InverseViewProjection * Clip;
    float InvW = abs(World.w) > 1e-9 ? (1.0 / World.w) : 1.0;
    return World.xyz * InvW;
}

void main()
{
    float CenterDepth = texture(SceneDepth, TexCoord).r;
    if (CenterDepth >= 0.99999)
    {
        OutColor = vec4(1.0, 0.0, 0.0, 1.0);
        return;
    }

    vec3 WorldPos = ReconstructWorldPosition(TexCoord, CenterDepth);
    vec3 CameraPos = Frame.CameraPosition.xyz;
    vec3 ToCamera = CameraPos - WorldPos;
    float CenterDist = length(ToCamera);
    vec3 ViewDir = SafeNormalize(ToCamera, vec3(0.0, 0.0, 1.0));

    vec2 Texel = Frame.ViewportParams.zw;
    vec2 UvRight = clamp(TexCoord + vec2(Texel.x, 0.0), vec2(0.0), vec2(1.0));
    vec2 UvLeft = clamp(TexCoord - vec2(Texel.x, 0.0), vec2(0.0), vec2(1.0));
    vec2 UvUp = clamp(TexCoord - vec2(0.0, Texel.y), vec2(0.0), vec2(1.0));
    vec2 UvDown = clamp(TexCoord + vec2(0.0, Texel.y), vec2(0.0), vec2(1.0));

    float DepthRight = texture(SceneDepth, UvRight).r;
    float DepthLeft = texture(SceneDepth, UvLeft).r;
    float DepthUp = texture(SceneDepth, UvUp).r;
    float DepthDown = texture(SceneDepth, UvDown).r;

    vec3 dPx;
    if (abs(DepthRight - CenterDepth) <= abs(DepthLeft - CenterDepth))
    {
        dPx = ReconstructWorldPosition(UvRight, DepthRight) - WorldPos;
    }
    else
    {
        dPx = WorldPos - ReconstructWorldPosition(UvLeft, DepthLeft);
    }

    vec3 dPy;
    if (abs(DepthUp - CenterDepth) <= abs(DepthDown - CenterDepth))
    {
        dPy = ReconstructWorldPosition(UvUp, DepthUp) - WorldPos;
    }
    else
    {
        dPy = WorldPos - ReconstructWorldPosition(UvDown, DepthDown);
    }

    vec3 Normal = SafeNormalize(cross(dPx, dPy), ViewDir);
    if (dot(Normal, ViewDir) < 0.0)
    {
        Normal = -Normal;
    }

    vec3 UpAxis = abs(Normal.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 Tangent = normalize(cross(UpAxis, Normal));
    vec3 Bitangent = cross(Normal, Tangent);

    ivec2 TopDownPixel = ivec2(gl_FragCoord.xy);
    int NoiseIndex = (TopDownPixel.y & 3) * 4 + (TopDownPixel.x & 3);
    float Angle = NoiseAngles[NoiseIndex];
    float CosA = cos(Angle);
    float SinA = sin(Angle);
    vec3 RotT = Tangent * CosA + Bitangent * SinA;
    vec3 RotB = -Tangent * SinA + Bitangent * CosA;

    float Radius = Frame.PostProcessParams2.y;
    float Intensity = Frame.PostProcessParams2.z;
    float Bias = Frame.PostProcessParams2.w;

    float Occlusion = 0.0;
    for (int Index = 0; Index < 16; ++Index)
    {
        vec3 K = SsaoKernel[Index];
        vec3 SampleWorld = WorldPos + (RotT * K.x + RotB * K.y + Normal * K.z) * Radius;
        vec4 SampleClip = Frame.ViewProjection * vec4(SampleWorld, 1.0);
        if (SampleClip.w <= 1e-6)
        {
            continue;
        }
        vec3 SampleProj = SampleClip.xyz / SampleClip.w;
        vec2 SampleUv = vec2(SampleProj.x * 0.5 + 0.5, -SampleProj.y * 0.5 + 0.5);
        if (SampleUv.x < 0.0 || SampleUv.x > 1.0 || SampleUv.y < 0.0 || SampleUv.y > 1.0)
        {
            continue;
        }
        float SurfaceDepth = texture(SceneDepth, SampleUv).r;
        if (SurfaceDepth >= 0.99999)
        {
            continue;
        }
        vec3 SurfaceWorld = ReconstructWorldPosition(SampleUv, SurfaceDepth);
        float SurfaceDist = length(SurfaceWorld - CameraPos);
        float SampleDist = length(SampleWorld - CameraPos);
        float RangeCheck = smoothstep(0.0, 1.0,
            Radius / max(abs(CenterDist - SurfaceDist), 1e-4));
        if (SurfaceDist + Bias < SampleDist)
        {
            Occlusion += RangeCheck;
        }
    }

    float Ao = 1.0 - clamp((Occlusion / 16.0) * Intensity, 0.0, 1.0);
    OutColor = vec4(Ao, 0.0, 0.0, 1.0);
}
