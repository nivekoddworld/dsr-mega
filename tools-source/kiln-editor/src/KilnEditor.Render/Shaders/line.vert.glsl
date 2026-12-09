#version 450

layout(set = 0, binding = 0) uniform FrameBuffer
{
    mat4 Mvp;
    mat4 Model;
    vec4 Options;
} frame;

layout(location = 0) in vec3 Position;
layout(location = 1) in vec4 Color;

layout(location = 0) out vec4 vColor;

void main()
{
    gl_Position = frame.Mvp * vec4(Position, 1.0);
    vColor = Color;
}
