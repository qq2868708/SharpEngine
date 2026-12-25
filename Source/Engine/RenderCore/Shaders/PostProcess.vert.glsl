#version 450

layout(location = 0) out vec2 TexCoord;

void main()
{
    vec2 Pos = vec2(-1.0, -1.0);
    if (gl_VertexIndex == 1)
    {
        Pos = vec2(3.0, -1.0);
    }
    else if (gl_VertexIndex == 2)
    {
        Pos = vec2(-1.0, 3.0);
    }
    TexCoord = Pos * 0.5 + 0.5;
    gl_Position = vec4(Pos, 0.0, 1.0);
}
