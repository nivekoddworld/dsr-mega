#version 450

layout(set = 0, binding = 0) uniform FrameBuffer
{
    mat4 Mvp;
    mat4 Model;
    vec4 Options;
} frame;

layout(set = 0, binding = 1) uniform MaterialBuffer
{
    vec4 BaseColor;
    vec4 Params;
} material;

layout(location = 0) in vec3 Position;
layout(location = 1) in vec3 Normal;
layout(location = 2) in vec2 Uv;

layout(location = 0) out vec3 vNormal;
layout(location = 1) out vec2 vUv;

void main()
{
    gl_Position = frame.Mvp * vec4(Position, 1.0);
    vNormal = (frame.Model * vec4(Normal, 0.0)).xyz;
    vUv = Uv;
}
