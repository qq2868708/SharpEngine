#version 330 core

layout(location = 0) in vec3 InPosition;
layout(location = 1) in vec3 InNormal;
layout(location = 2) in uvec4 InBoneIndices;
layout(location = 3) in vec4 InBoneWeights;
layout(location = 9) in uvec4 InBoneIndices1;
layout(location = 10) in vec4 InBoneWeights1;
layout(location = 11) in uvec4 InBoneIndices2;
layout(location = 12) in vec4 InBoneWeights2;
layout(location = 13) in vec2 InTexCoord;
layout(location = 14) in vec4 InTangent;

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

layout(std140) uniform BonePalette
{
    mat4 Bones[256];
};

uniform mat4 Model;
uniform vec4 DrawColor;
uniform vec4 DrawMaterial;
uniform vec4 DrawEmissive;
uniform int HasBones;
uniform int BoneCount;

out vec3 WorldPosition;
out vec3 WorldNormal;
out vec2 TexCoord;
out vec4 WorldTangent;
flat out vec4 SurfaceColor;
flat out vec4 MaterialParams;
flat out uint MaterialFlags;
flat out vec4 EmissiveParams;

mat4 WeightedSkin(uvec4 Indices, vec4 Weights, uint MaxBoneIndex)
{
    mat4 Result = mat4(0.0);
    if (Weights.x > 0.0)
    {
        Result += Bones[min(Indices.x, MaxBoneIndex)] * Weights.x;
    }
    if (Weights.y > 0.0)
    {
        Result += Bones[min(Indices.y, MaxBoneIndex)] * Weights.y;
    }
    if (Weights.z > 0.0)
    {
        Result += Bones[min(Indices.z, MaxBoneIndex)] * Weights.z;
    }
    if (Weights.w > 0.0)
    {
        Result += Bones[min(Indices.w, MaxBoneIndex)] * Weights.w;
    }
    return Result;
}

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
    float WeightTotal = dot(
        max(InBoneWeights, vec4(0.0)) +
        max(InBoneWeights1, vec4(0.0)) +
        max(InBoneWeights2, vec4(0.0)),
        vec4(1.0));
    mat4 Skin = mat4(1.0);
    if (WeightTotal > 0.0 && HasBones != 0 && BoneCount > 0)
    {
        uint MaxBoneIndex = min(uint(max(BoneCount - 1, 0)), 255u);
        Skin = (WeightedSkin(InBoneIndices, InBoneWeights, MaxBoneIndex) +
            WeightedSkin(InBoneIndices1, InBoneWeights1, MaxBoneIndex) +
            WeightedSkin(InBoneIndices2, InBoneWeights2, MaxBoneIndex)) / WeightTotal;
    }
    mat4 WorldMatrix = Model * Skin;
    mat3 Linear = mat3(WorldMatrix);
    mat3 NormalMatrix = SafeNormalMatrix(Linear);
    vec4 World = WorldMatrix * vec4(InPosition, 1.0);
    WorldPosition = World.xyz;
    WorldNormal = NormalMatrix * InNormal;
    TexCoord = InTexCoord;
    WorldTangent = vec4(Linear * InTangent.xyz, InTangent.w);
    SurfaceColor = DrawColor;
    MaterialParams = vec4(DrawMaterial.xyz, 0.0);
    MaterialFlags = uint(DrawMaterial.w + 0.5);
    EmissiveParams = DrawEmissive;
    gl_Position = Frame.ViewProjection * World;
    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;
}
