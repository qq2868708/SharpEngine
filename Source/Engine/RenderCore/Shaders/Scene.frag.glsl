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

layout(set = 0, binding = 3) uniform sampler2D ShadowMap;

layout(set = 1, binding = 0) uniform sampler2D AlbedoMap;
layout(set = 1, binding = 1) uniform sampler2D NormalMap;
layout(set = 1, binding = 2) uniform sampler2D MetallicRoughnessMap;

layout(location = 0) in vec3 WorldPosition;
layout(location = 1) in vec3 WorldNormal;
layout(location = 2) in vec2 TexCoord;
layout(location = 3) in vec4 WorldTangent;
layout(location = 4) flat in vec4 SurfaceColor;
layout(location = 5) flat in vec4 MaterialParams;
layout(location = 6) flat in uint MaterialFlags;
layout(location = 7) flat in vec4 EmissiveParams;

layout(location = 0) out vec4 FinalColor;

layout(push_constant) uniform DrawOptions
{
    uint SelectionPass;
} Options;

vec3 SafeNormalize(vec3 Value, vec3 Fallback)
{
    float LengthSq = dot(Value, Value);
    if (LengthSq > 1e-10)
    {
        return Value * inversesqrt(LengthSq);
    }
    return Fallback;
}

vec3 EvaluatePunctualPbr(vec3 Normal, vec3 ViewDir, vec3 LightDir, vec3 Radiance,
    vec3 Albedo, float Metallic, float Roughness, vec3 F0)
{
    float NdotL = max(dot(Normal, LightDir), 0.0);
    if (NdotL <= 0.0)
    {
        return vec3(0.0);
    }
    float NdotV = max(dot(Normal, ViewDir), 0.001);
    vec3 HalfVec = SafeNormalize(ViewDir + LightDir, Normal);
    float NdotH = max(dot(Normal, HalfVec), 0.0);
    float HdotV = max(dot(HalfVec, ViewDir), 0.0);

    float Alpha = Roughness * Roughness;
    float Alpha2 = Alpha * Alpha;
    float Denom = NdotH * NdotH * (Alpha2 - 1.0) + 1.0;
    float D = Alpha2 / max(Denom * Denom, 1e-5);

    float K = (Roughness + 1.0) * (Roughness + 1.0) * 0.125;
    float Gv = NdotV / (NdotV * (1.0 - K) + K);
    float Gl = NdotL / (NdotL * (1.0 - K) + K);
    float G = Gv * Gl;

    vec3 F = F0 + (vec3(1.0) - F0) * pow(clamp(1.0 - HdotV, 0.0, 1.0), 5.0);
    vec3 Specular = (D * G * F) / max(4.0 * NdotV * NdotL, 0.001);
    vec3 Kd = (vec3(1.0) - F) * (1.0 - Metallic);
    vec3 Diffuse = Kd * Albedo;
    return (Diffuse + Specular) * Radiance * NdotL;
}

float SampleDirectionalShadow(vec3 Position, vec3 GeomNormal, float NdotL)
{
    vec3 BiasedWorld = Position + GeomNormal * Frame.ShadowParams.z;
    vec4 ShadowClip = Frame.ShadowViewProjection * vec4(BiasedWorld, 1.0);
    vec3 ShadowProj = ShadowClip.xyz / max(ShadowClip.w, 1e-6);
    vec2 ShadowUv = vec2(ShadowProj.x * 0.5 + 0.5, -ShadowProj.y * 0.5 + 0.5);
    float CurrentDepth = ShadowProj.z;
    if (ShadowUv.x < 0.0 || ShadowUv.x > 1.0 ||
        ShadowUv.y < 0.0 || ShadowUv.y > 1.0 ||
        CurrentDepth < 0.0 || CurrentDepth > 1.0)
    {
        return 1.0;
    }
    float Bias = max(Frame.ShadowParams.y * (1.0 - NdotL), Frame.ShadowParams.y * 0.25);
    float TexelSize = Frame.ShadowParams.w;
    float Visibility = 0.0;
    for (int Dy = -1; Dy <= 1; ++Dy)
    {
        for (int Dx = -1; Dx <= 1; ++Dx)
        {
            vec2 Offset = vec2(float(Dx), float(Dy)) * TexelSize;
            float SampledDepth = texture(ShadowMap, ShadowUv + Offset).r;
            if (CurrentDepth - Bias <= SampledDepth)
            {
                Visibility += 1.0;
            }
        }
    }
    return Visibility / 9.0;
}

vec3 SampleSkyEnvironment(vec3 Dir, vec3 Zenith, vec3 Horizon, vec3 Ground)
{
    if (Dir.y >= 0.0)
    {
        float Factor = pow(clamp(Dir.y, 0.0, 1.0), 0.55);
        return mix(Horizon, Zenith, Factor);
    }
    float Factor = pow(clamp(-Dir.y, 0.0, 1.0), 0.45);
    return mix(Horizon, Ground, Factor);
}

vec3 EvaluateSkyIbl(vec3 Normal, vec3 ViewDir, vec3 Albedo,
    float Metallic, float Roughness, vec3 F0)
{
    vec3 SkyRad = max(Frame.SkyRadiance.xyz, vec3(0.0));
    float IblIntensity = max(Frame.PostProcessParams0.w, 0.0);
    if (IblIntensity <= 1e-6 || max(SkyRad.r, max(SkyRad.g, SkyRad.b)) <= 1e-6)
    {
        return vec3(0.0);
    }

    vec3 Zenith = pow(max(Frame.SkyZenith.rgb, vec3(0.0)), vec3(2.2));
    vec3 Horizon = pow(max(Frame.SkyHorizon.rgb, vec3(0.0)), vec3(2.2));
    vec3 Ground = pow(max(Frame.SkyGround.rgb, vec3(0.0)), vec3(2.2));
    vec3 EnvAvg = (Zenith + Horizon * 2.0 + Ground) * 0.25;
    float EnvAvgLum = dot(EnvAvg, vec3(0.2126, 0.7152, 0.0722));

    vec3 DiffuseEnv = vec3(1.0);
    vec3 SpecEnv = vec3(1.0);
    if (EnvAvgLum > 1e-4)
    {
        vec3 DiffuseSample = SampleSkyEnvironment(Normal, Zenith, Horizon, Ground);
        vec3 ReflectDir = reflect(-ViewDir, Normal);
        vec3 ReflectSample = SampleSkyEnvironment(ReflectDir, Zenith, Horizon, Ground);
        vec3 SpecSample = mix(ReflectSample, EnvAvg, Roughness * Roughness);
        DiffuseEnv = DiffuseSample / EnvAvgLum;
        SpecEnv = SpecSample / EnvAvgLum;
    }

    vec3 Irradiance = SkyRad * DiffuseEnv;
    vec3 PrefilteredSpec = SkyRad * SpecEnv;

    float NdotV = max(dot(Normal, ViewDir), 0.001);
    vec3 F = F0 + (max(vec3(1.0 - Roughness), F0) - F0) *
        pow(clamp(1.0 - NdotV, 0.0, 1.0), 5.0);
    vec3 Kd = (vec3(1.0) - F) * (1.0 - Metallic);
    vec3 DiffuseIbl = Kd * Albedo * Irradiance;
    vec3 SpecularIbl = PrefilteredSpec * F * (1.0 - Roughness * 0.65);
    return (DiffuseIbl + SpecularIbl) * IblIntensity;
}

void main()
{
    if (Options.SelectionPass != 0u)
    {
        FinalColor = vec4(1.0, 0.68, 0.18, 1.0);
        return;
    }

    vec3 Albedo = pow(max(SurfaceColor.rgb, vec3(0.0)), vec3(2.2));
    float Alpha = SurfaceColor.a;
    if ((MaterialFlags & 1u) != 0u)
    {
        vec4 AlbedoSample = texture(AlbedoMap, TexCoord);
        Albedo *= AlbedoSample.rgb;
        Alpha *= AlbedoSample.a;
    }

    vec3 LinearColor = Albedo;
    if ((MaterialFlags & 64u) == 0u)
    {
        vec3 Dx = dFdx(WorldPosition);
        vec3 Dy = dFdy(WorldPosition);
        vec3 FaceNormal = SafeNormalize(cross(Dy, Dx), vec3(0.0, 1.0, 0.0));
        vec3 GeomNormal = dot(WorldNormal, WorldNormal) > 1e-8
            ? normalize(WorldNormal)
            : FaceNormal;

        vec3 Normal = GeomNormal;
        if ((MaterialFlags & 2u) != 0u)
        {
            vec3 TangentSample = texture(NormalMap, TexCoord).xyz * 2.0 - 1.0;
            TangentSample.xy *= MaterialParams.z;
            TangentSample.z = max(TangentSample.z, 0.001);
            vec3 OrthoTangent = WorldTangent.xyz - dot(WorldTangent.xyz, GeomNormal) * GeomNormal;
            vec3 FallbackAxis = abs(GeomNormal.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
            vec3 T = SafeNormalize(OrthoTangent, normalize(cross(FallbackAxis, GeomNormal)));
            float Handedness = WorldTangent.w < 0.0 ? -1.0 : 1.0;
            vec3 B = cross(GeomNormal, T) * Handedness;
            Normal = SafeNormalize(T * TangentSample.x + B * TangentSample.y + GeomNormal * TangentSample.z, GeomNormal);
        }

        float Metallic = MaterialParams.x;
        float Roughness = MaterialParams.y;
        if ((MaterialFlags & 4u) != 0u)
        {
            vec4 MrSample = texture(MetallicRoughnessMap, TexCoord);
            Roughness *= MrSample.g;
            Metallic *= MrSample.b;
        }
        Roughness = clamp(Roughness, 0.04, 1.0);
        Metallic = clamp(Metallic, 0.0, 1.0);

        vec3 ViewDir = SafeNormalize(Frame.CameraPosition.xyz - WorldPosition, vec3(0.0, 0.0, 1.0));
        vec3 F0 = mix(vec3(0.04), Albedo, Metallic);
        vec3 Direct = vec3(0.0);

        for (int Index = 0; Index < Frame.Counts.x; ++Index)
        {
            vec3 LightDir = SafeNormalize(-Frame.DirLightDirections[Index].xyz, vec3(0.0, 1.0, 0.0));
            float Shadow = 1.0;
            if (Frame.ShadowParams.x > 0.5 && Index == Frame.Counts.w)
            {
                Shadow = SampleDirectionalShadow(WorldPosition, GeomNormal, max(dot(GeomNormal, LightDir), 0.0));
            }
            Direct += EvaluatePunctualPbr(Normal, ViewDir, LightDir,
                Frame.DirLightRadiances[Index].xyz, Albedo, Metallic, Roughness, F0) * Shadow;
        }

        for (int Index = 0; Index < Frame.Counts.y; ++Index)
        {
            vec3 ToLight = Frame.PointLightPosRange[Index].xyz - WorldPosition;
            float DistSq = dot(ToLight, ToLight);
            float Dist = sqrt(max(DistSq, 1e-6));
            float Range = max(Frame.PointLightPosRange[Index].w, 1e-4);
            float Ratio = Dist / Range;
            float Ratio2 = Ratio * Ratio;
            float Window = clamp(1.0 - Ratio2 * Ratio2, 0.0, 1.0);
            float Attenuation = (Window * Window) / (DistSq + 1.0);
            if (Attenuation > 0.0)
            {
                vec3 LightDir = ToLight / Dist;
                Direct += EvaluatePunctualPbr(Normal, ViewDir, LightDir,
                    Frame.PointLightRadiances[Index].xyz * Attenuation, Albedo, Metallic, Roughness, F0);
            }
        }

        for (int Index = 0; Index < Frame.Counts.z; ++Index)
        {
            vec3 ToLight = Frame.SpotLightPosRange[Index].xyz - WorldPosition;
            float DistSq = dot(ToLight, ToLight);
            float Dist = sqrt(max(DistSq, 1e-6));
            float Range = max(Frame.SpotLightPosRange[Index].w, 1e-4);
            float Ratio = Dist / Range;
            float Ratio2 = Ratio * Ratio;
            float Window = clamp(1.0 - Ratio2 * Ratio2, 0.0, 1.0);
            float Attenuation = (Window * Window) / (DistSq + 1.0);
            if (Attenuation > 0.0)
            {
                vec3 LightDir = ToLight / Dist;
                vec3 SpotDir = SafeNormalize(Frame.SpotLightDirInner[Index].xyz, vec3(0.0, -1.0, 0.0));
                float CosTheta = dot(-LightDir, SpotDir);
                float InnerCos = Frame.SpotLightDirInner[Index].w;
                float OuterCos = Frame.SpotLightRadOuter[Index].w;
                float Cone = smoothstep(OuterCos, max(InnerCos, OuterCos + 1e-4), CosTheta);
                float Factor = Attenuation * Cone;
                if (Factor > 0.0)
                {
                    Direct += EvaluatePunctualPbr(Normal, ViewDir, LightDir,
                        Frame.SpotLightRadOuter[Index].xyz * Factor, Albedo, Metallic, Roughness, F0);
                }
            }
        }

        vec3 Ambient = EvaluateSkyIbl(Normal, ViewDir, Albedo, Metallic, Roughness, F0);
        LinearColor = max(Direct + Ambient, vec3(0.0));
    }

    vec3 Emissive = pow(max(EmissiveParams.rgb, vec3(0.0)), vec3(2.2)) *
        max(EmissiveParams.w, 0.0);
    LinearColor += Emissive;

    if (Frame.SkyHorizon.w > 0.5 && Frame.FogColorDensity.w > 0.0)
    {
        float FogDist = max(length(WorldPosition - Frame.CameraPosition.xyz) - Frame.SkyGround.w, 0.0);
        float FogFactor = clamp(1.0 - exp(-FogDist * Frame.FogColorDensity.w), 0.0, 1.0);
        vec3 FogLinear = pow(max(Frame.FogColorDensity.rgb, vec3(0.0)), vec3(2.2));
        uint BlendMode = (MaterialFlags >> 4u) & 3u;
        if (BlendMode == 2u)
        {
            LinearColor *= (1.0 - FogFactor);
        }
        else
        {
            LinearColor = mix(LinearColor, FogLinear, FogFactor);
        }
    }

    FinalColor = vec4(max(LinearColor, vec3(0.0)), clamp(Alpha, 0.0, 1.0));
}
