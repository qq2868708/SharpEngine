#version 450

layout(set = 0, binding = 0) uniform sampler2D Texture;

layout(location = 0) in vec2 FragUv;
layout(location = 1) in vec4 FragColor;

layout(location = 0) out vec4 OutColor;

void main()
{
    OutColor = FragColor * texture(Texture, FragUv);
}
