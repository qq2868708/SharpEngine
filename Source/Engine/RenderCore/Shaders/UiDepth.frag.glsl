#version 450

layout(location = 0) in vec2 FragUv;
layout(location = 1) in vec4 FragColor;

layout(location = 0) out vec4 OutColor;

void main()
{
    gl_FragDepth = clamp(FragUv.x, 0.0, 1.0);
    OutColor = FragColor;
}
