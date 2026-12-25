#version 450

layout(location = 0) in vec3 InPosition;
layout(location = 1) in vec3 InNormal;
layout(location = 13) in vec2 InTexCoord;
layout(location = 14) in vec4 InTangent;

struct InstanceData
{
    mat4 Model;
    vec4 Color;
    vec4 Material;
    uvec4 SkinInfo;
    vec4 Emissive;
};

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

layout(set = 0, binding = 2, std430) readonly buffer InstanceBuffer
{
    InstanceData Instances[];
};

layout(location = 0) out vec3 WorldPosition;
layout(location = 1) out vec3 WorldNormal;
layout(location = 2) out vec2 TexCoord;
layout(location = 3) out vec4 WorldTangent;
layout(location = 4) flat out vec4 SurfaceColor;
layout(location = 5) flat out vec4 MaterialParams;
layout(location = 6) flat out uint MaterialFlags;
layout(location = 7) flat out vec4 EmissiveParams;

mat3 SafeNormalMatrix(mat3 Linear)
{
    float Det = determinant(Linear);
    if (abs(Det) > 1e-8)
    {
        return transpose(inverse(Linear));
    }
    return Linear;
}

void main()
{
    InstanceData Instance = Instances[gl_InstanceIndex];
    mat3 Linear = mat3(Instance.Model);
    mat3 NormalMatrix = SafeNormalMatrix(Linear);
    vec4 World = Instance.Model * vec4(InPosition, 1.0);
    WorldPosition = World.xyz;
    WorldNormal = NormalMatrix * InNormal;
    TexCoord = InTexCoord;
    WorldTangent = vec4(Linear * InTangent.xyz, InTangent.w);
    SurfaceColor = Instance.Color;
    MaterialParams = Instance.Material;
    MaterialFlags = Instance.SkinInfo.w;
    EmissiveParams = Instance.Emissive;
    gl_Position = Frame.ViewProjection * World;
    gl_Position.y = -gl_Position.y;
}
