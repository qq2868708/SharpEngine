#version 450

layout(location = 0) in vec3 InPosition;
layout(location = 2) in uvec4 InBoneIndices;
layout(location = 3) in vec4 InBoneWeights;
layout(location = 9) in uvec4 InBoneIndices1;
layout(location = 10) in vec4 InBoneWeights1;
layout(location = 11) in uvec4 InBoneIndices2;
layout(location = 12) in vec4 InBoneWeights2;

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

layout(set = 0, binding = 1, std430) readonly buffer BoneBuffer
{
    mat4 Bones[];
};

layout(set = 0, binding = 2, std430) readonly buffer InstanceBuffer
{
    InstanceData Instances[];
};

mat4 WeightedSkin(uint Offset, uint BoneCount, uvec4 Indices, vec4 Weights)
{
    mat4 Result = mat4(0.0);
    if (BoneCount == 0u)
    {
        return Result;
    }
    uint MaxIndex = BoneCount - 1u;
    if (Weights.x > 0.0)
    {
        Result += Bones[Offset + min(Indices.x, MaxIndex)] * Weights.x;
    }
    if (Weights.y > 0.0)
    {
        Result += Bones[Offset + min(Indices.y, MaxIndex)] * Weights.y;
    }
    if (Weights.z > 0.0)
    {
        Result += Bones[Offset + min(Indices.z, MaxIndex)] * Weights.z;
    }
    if (Weights.w > 0.0)
    {
        Result += Bones[Offset + min(Indices.w, MaxIndex)] * Weights.w;
    }
    return Result;
}

void main()
{
    InstanceData Instance = Instances[gl_InstanceIndex];
    float WeightTotal = dot(
        max(InBoneWeights, vec4(0.0)) +
        max(InBoneWeights1, vec4(0.0)) +
        max(InBoneWeights2, vec4(0.0)),
        vec4(1.0));
    mat4 Skin = mat4(1.0);
    if (WeightTotal > 0.0 && Instance.SkinInfo.y > 0u)
    {
        uint BoneOffset = Instance.SkinInfo.x;
        uint BoneCount = Instance.SkinInfo.y;
        Skin = (WeightedSkin(BoneOffset, BoneCount, InBoneIndices, InBoneWeights) +
            WeightedSkin(BoneOffset, BoneCount, InBoneIndices1, InBoneWeights1) +
            WeightedSkin(BoneOffset, BoneCount, InBoneIndices2, InBoneWeights2)) / WeightTotal;
    }
    vec4 World = Instance.Model * Skin * vec4(InPosition, 1.0);
    gl_Position = Frame.ShadowViewProjection * World;
    gl_Position.y = -gl_Position.y;
}
