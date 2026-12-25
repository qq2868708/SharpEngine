#version 330 core

out vec2 Uv;

void main()
{
    vec2 Pos = vec2(-1.0, -1.0);
    if (gl_VertexID == 1)
    {
        Pos = vec2(3.0, -1.0);
    }
    else if (gl_VertexID == 2)
    {
        Pos = vec2(-1.0, 3.0);
    }
    Uv = Pos * 0.5 + 0.5;
    gl_Position = vec4(Pos, 0.0, 1.0);
}
