#version 330 core

layout(location = 0) in vec3 InPosition;
layout(location = 1) in vec3 InNormal;
layout(location = 2) in vec4 InstanceEmissive;
layout(location = 4) in vec4 InstanceModel0;
layout(location = 5) in vec4 InstanceModel1;
layout(location = 6) in vec4 InstanceModel2;
layout(location = 7) in vec4 InstanceModel3;
layout(location = 8) in vec4 InstanceColor;
layout(location = 13) in vec2 InTexCoord;
layout(location = 14) in vec4 InTangent;
layout(location = 15) in vec4 InstanceMaterial;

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

out vec3 WorldPosition;
out vec3 WorldNormal;
out vec2 TexCoord;
out vec4 WorldTangent;
flat out vec4 SurfaceColor;
flat out vec4 MaterialParams;
flat out uint MaterialFlags;
flat out vec4 EmissiveParams;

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
    mat4 Model = mat4(InstanceModel0, InstanceModel1,
        InstanceModel2, InstanceModel3);
    mat3 Linear = mat3(Model);
    mat3 NormalMatrix = SafeNormalMatrix(Linear);
    vec4 World = Model * vec4(InPosition, 1.0);
    WorldPosition = World.xyz;
    WorldNormal = NormalMatrix * InNormal;
    TexCoord = InTexCoord;
    WorldTangent = vec4(Linear * InTangent.xyz, InTangent.w);
    SurfaceColor = InstanceColor;
    MaterialParams = vec4(InstanceMaterial.xyz, 0.0);
    MaterialFlags = uint(InstanceMaterial.w + 0.5);
    EmissiveParams = InstanceEmissive;
    gl_Position = Frame.ViewProjection * World;
    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;
}
