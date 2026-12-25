#version 330 core

layout(location = 0) in vec3 InPosition;
layout(location = 4) in vec4 InstanceModel0;
layout(location = 5) in vec4 InstanceModel1;
layout(location = 6) in vec4 InstanceModel2;
layout(location = 7) in vec4 InstanceModel3;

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

void main()
{
    mat4 Model = mat4(InstanceModel0, InstanceModel1,
        InstanceModel2, InstanceModel3);
    vec4 World = Model * vec4(InPosition, 1.0);
    gl_Position = Frame.ShadowViewProjection * World;
    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;
}
