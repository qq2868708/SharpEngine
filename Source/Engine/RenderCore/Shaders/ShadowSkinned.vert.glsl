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
} Frame;

layout(set = 0, binding = 1, std430) readonly buffer BoneBuffer
{
    mat4 Bones[];
};

layout(set = 0, binding = 2, std430) readonly buffer InstanceBuffer
{
    InstanceData Instances[];
};

mat4 WeightedSkin(uint Offset, uvec4 Indices, vec4 Weights)
{
    return Bones[Offset + Indices.x] * Weights.x +
        Bones[Offset + Indices.y] * Weights.y +
        Bones[Offset + Indices.z] * Weights.z +
        Bones[Offset + Indices.w] * Weights.w;
}

void main()
{
    InstanceData Instance = Instances[gl_InstanceIndex];
    float WeightTotal = dot(InBoneWeights + InBoneWeights1 + InBoneWeights2, vec4(1.0));
    mat4 Skin = mat4(1.0);
    if (WeightTotal > 0.0 && Instance.SkinInfo.y > 0u)
    {
        Skin = (WeightedSkin(Instance.SkinInfo.x, InBoneIndices, InBoneWeights) +
            WeightedSkin(Instance.SkinInfo.x, InBoneIndices1, InBoneWeights1) +
            WeightedSkin(Instance.SkinInfo.x, InBoneIndices2, InBoneWeights2)) / WeightTotal;
    }
    vec4 World = Instance.Model * Skin * vec4(InPosition, 1.0);
    gl_Position = Frame.ShadowViewProjection * World;
    gl_Position.y = -gl_Position.y;
}
