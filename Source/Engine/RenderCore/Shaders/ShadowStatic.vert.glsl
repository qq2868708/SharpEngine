#version 450

layout(location = 0) in vec3 InPosition;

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

void main()
{
    InstanceData Instance = Instances[gl_InstanceIndex];
    vec4 World = Instance.Model * vec4(InPosition, 1.0);
    gl_Position = Frame.ShadowViewProjection * World;
    gl_Position.y = -gl_Position.y;
}
