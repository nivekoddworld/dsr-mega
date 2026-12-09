namespace KilnEditor.Render.Shaders;

/// <summary>
/// GLSL 450 sources for the viewport, compiled to SPIR-V at runtime with <c>Veldrid.SPIRV</c>
/// (so no Vulkan SDK is needed on the user's machine). The matching <c>.glsl</c> files next to
/// this file are reference copies for editing and must stay in sync.
/// </summary>
internal static class ShaderSources
{
    public const string MeshVertex = @"#version 450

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
";

    public const string MeshFragment = @"#version 450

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

layout(set = 0, binding = 2) uniform texture2D BaseTexture;
layout(set = 0, binding = 3) uniform sampler BaseSampler;

layout(location = 0) in vec3 vNormal;
layout(location = 1) in vec2 vUv;

layout(location = 0) out vec4 OutColor;

void main()
{
    float useTexture = material.Params.x * frame.Options.x;
    float lightAmount = material.Params.y * frame.Options.y;

    vec4 texel = texture(sampler2D(BaseTexture, BaseSampler), vUv);
    vec3 albedo = material.BaseColor.rgb * mix(vec3(1.0), texel.rgb, useTexture);
    float alpha = material.BaseColor.a * mix(1.0, texel.a, useTexture);

    vec3 n = normalize(vNormal);
    // Two-sided wrap lighting: FLVER meshes are drawn without culling in the editor.
    float ndl = abs(dot(n, normalize(vec3(0.35, 0.85, 0.45))));
    float lit = mix(1.0, 0.30 + 0.70 * ndl, lightAmount);

    OutColor = vec4(albedo * lit, alpha);
}
";

    public const string LineVertex = @"#version 450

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
";

    public const string LineFragment = @"#version 450

layout(location = 0) in vec4 vColor;

layout(location = 0) out vec4 OutColor;

void main()
{
    OutColor = vColor;
}
";
}
