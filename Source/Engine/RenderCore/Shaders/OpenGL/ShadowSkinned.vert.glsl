#version 330 core

layout(location = 0) in vec3 InPosition;
layout(location = 2) in uvec4 InBoneIndices;
layout(location = 3) in vec4 InBoneWeights;
layout(location = 9) in uvec4 InBoneIndices1;
layout(location = 10) in vec4 InBoneWeights1;
layout(location = 11) in uvec4 InBoneIndices2;
layout(location = 12) in vec4 InBoneWeights2;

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
} Frame;

layout(std140) uniform BonePalette
{
    mat4 Bones[256];
};

uniform mat4 Model;
uniform int HasBones;

mat4 WeightedSkin(uvec4 Indices, vec4 Weights)
{
    return Bones[Indices.x] * Weights.x +
        Bones[Indices.y] * Weights.y +
        Bones[Indices.z] * Weights.z +
        Bones[Indices.w] * Weights.w;
}

void main()
{
    float WeightTotal = dot(InBoneWeights + InBoneWeights1 + InBoneWeights2, vec4(1.0));
    mat4 Skin = mat4(1.0);
    if (WeightTotal > 0.0 && HasBones != 0)
    {
        Skin = (WeightedSkin(InBoneIndices, InBoneWeights) +
            WeightedSkin(InBoneIndices1, InBoneWeights1) +
            WeightedSkin(InBoneIndices2, InBoneWeights2)) / WeightTotal;
    }
    vec4 World = Model * Skin * vec4(InPosition, 1.0);
    gl_Position = Frame.ShadowViewProjection * World;
    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;
}
