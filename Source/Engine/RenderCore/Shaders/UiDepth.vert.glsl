#version 450

layout(push_constant) uniform UiPushConstants
{
    mat4 Transform;
    vec2 Translate;
    vec2 ViewportSize;
} Push;

layout(location = 0) in vec2 Pos;
layout(location = 1) in vec2 Uv;
layout(location = 2) in vec4 Color;

layout(location = 0) out vec2 FragUv;
layout(location = 1) out vec4 FragColor;

void main()
{
    FragUv = Uv;
    FragColor = Color;
    vec4 Transformed = Push.Transform * vec4(Pos + Push.Translate, 0.0, 1.0);
    vec2 SafeViewport = max(Push.ViewportSize, vec2(1.0, 1.0));
    vec2 ClipXy = (Transformed.xy / SafeViewport) * 2.0 - vec2(Transformed.w);
    float ClipZ = 0.5 * Transformed.w - Transformed.z * 0.00005;
    gl_Position = vec4(ClipXy, ClipZ, Transformed.w);
}
