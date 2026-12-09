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
