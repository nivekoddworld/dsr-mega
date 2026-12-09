using System.Numerics;
using System.Runtime.InteropServices;
using KilnEditor.Render.Shaders;
using Veldrid;
using Veldrid.SPIRV;

namespace KilnEditor.Render.Scene;

/// <summary>
/// Backend-independent drawing: pipelines, the per-frame uniform buffer, the ground grid and the
/// draw order for meshes plus overlays. Works on a swapchain framebuffer or an offscreen one.
/// </summary>
internal sealed class SceneRendererCore : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly ResourceLayout _meshLayout;
    private readonly ResourceLayout _lineLayout;
    private readonly DeviceBuffer _frameBuffer;
    private readonly ResourceSet _lineFrameSet;
    private readonly Sampler _sampler;
    private readonly Texture _whiteTexture;
    private readonly TextureView _whiteView;
    private readonly DeviceBuffer? _gridBuffer;
    private readonly uint _gridVertexCount;
    private readonly VertexLayoutDescription _meshVertexLayout;
    private readonly VertexLayoutDescription _lineVertexLayout;
    private Shader _meshVs;
    private Shader _meshFs;
    private Shader _lineVs;
    private Shader _lineFs;
    private Pipeline? _meshPipeline;
    private Pipeline? _linePipeline;
    private Pipeline? _overlayLinePipeline;
    private Pipeline? _overlayPointPipeline;
    private PixelFormat? _pipelineColorFormat;
    private PixelFormat? _pipelineDepthFormat;
    private bool _disposed;

    public SceneRendererCore(GraphicsDevice gd)
    {
        _gd = gd;
        var factory = gd.ResourceFactory;

        // Veldrid.SPIRV generates HLSL with TEXCOORDn semantics for every vertex input, so the
        // layout uses TextureCoordinate indices 0..N; Vulkan binds by location and is unaffected.
        _meshVertexLayout = new VertexLayoutDescription(
            new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Uv", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2));

        _lineVertexLayout = new VertexLayoutDescription(
            new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm));

        _meshLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Frame", ResourceKind.UniformBuffer, ShaderStages.Vertex | ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Material", ResourceKind.UniformBuffer, ShaderStages.Vertex | ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BaseTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BaseSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        _lineLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Frame", ResourceKind.UniformBuffer, ShaderStages.Vertex)));

        var frameSize = (uint)Marshal.SizeOf<FrameUniforms>();
        _frameBuffer = factory.CreateBuffer(new BufferDescription(frameSize, BufferUsage.UniformBuffer));
        _lineFrameSet = factory.CreateResourceSet(new ResourceSetDescription(_lineLayout, _frameBuffer));

        _sampler = factory.CreateSampler(SamplerDescription.Linear);
        _whiteTexture = factory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        gd.UpdateTexture(_whiteTexture, new byte[] { 255, 255, 255, 255 }, 0, 0, 0, 1, 1, 1, 0, 0);
        _whiteView = factory.CreateTextureView(_whiteTexture);

        var grid = GeometryBuilder.BuildGrid();
        if (grid.Length > 0)
        {
            _gridBuffer = factory.CreateBuffer(
                new BufferDescription(ColorVertex.SizeInBytes * (uint)grid.Length, BufferUsage.VertexBuffer));
            gd.UpdateBuffer(_gridBuffer, 0u, grid);
            _gridVertexCount = (uint)grid.Length;
        }

        (_meshVs, _meshFs) = CreateProgram(ShaderSources.MeshVertex, "mesh.vert", ShaderSources.MeshFragment, "mesh.frag");
        (_lineVs, _lineFs) = CreateProgram(ShaderSources.LineVertex, "line.vert", ShaderSources.LineFragment, "line.frag");
    }

    /// <summary>
    /// GLSL is compiled to SPIR-V for every backend. Direct3D 11 cannot consume SPIR-V, so the
    /// vertex/fragment pair is cross-compiled to HLSL with Veldrid.SPIRV.
    /// </summary>
    private (Shader Vertex, Shader Fragment) CreateProgram(
        string vertexSource, string vertexName,
        string fragmentSource, string fragmentName)
    {
        var options = new GlslCompileOptions(false);
        var vertexSpirv = SpirvCompilation.CompileGlslToSpirv(vertexSource, vertexName, ShaderStages.Vertex, options).SpirvBytes;
        var fragmentSpirv = SpirvCompilation.CompileGlslToSpirv(fragmentSource, fragmentName, ShaderStages.Fragment, options).SpirvBytes;
        var factory = _gd.ResourceFactory;

        if (_gd.BackendType == GraphicsBackend.Direct3D11)
        {
            var hlsl = SpirvCompilation.CompileVertexFragment(
                vertexSpirv,
                fragmentSpirv,
                CrossCompileTarget.HLSL,
                new CrossCompileOptions(false, false));

            return (
                factory.CreateShader(new ShaderDescription(ShaderStages.Vertex, System.Text.Encoding.UTF8.GetBytes(hlsl.VertexShader), "main")),
                factory.CreateShader(new ShaderDescription(ShaderStages.Fragment, System.Text.Encoding.UTF8.GetBytes(hlsl.FragmentShader), "main")));
        }

        return (
            factory.CreateShader(new ShaderDescription(ShaderStages.Vertex, vertexSpirv, "main")),
            factory.CreateShader(new ShaderDescription(ShaderStages.Fragment, fragmentSpirv, "main")));
    }

    internal ResourceLayout MeshLayout => _meshLayout;

    internal DeviceBuffer FrameBuffer => _frameBuffer;

    internal Sampler Sampler => _sampler;

    internal TextureView WhiteView => _whiteView;

    /// <summary>Creates the line buffers for meshes if wireframe access has been requested.</summary>
    public void Prepare(GpuScene? scene, in ViewSettings settings)
    {
        if (settings.Wireframe)
            scene?.EnsureWireframe(_gd);
    }

    public void Draw(
        CommandList commandList,
        Framebuffer framebuffer,
        Matrix4x4 viewProjection,
        GpuScene? scene,
        in ViewSettings settings,
        RgbaFloat clearColor)
    {
        EnsurePipelines(framebuffer.OutputDescription);

        commandList.SetFramebuffer(framebuffer);
        commandList.ClearColorTarget(0, clearColor);
        commandList.ClearDepthStencil(1f);

        commandList.UpdateBuffer(_frameBuffer, 0u, new FrameUniforms(
            viewProjection,
            Matrix4x4.Identity,
            new Vector4(settings.Textures ? 1f : 0f, 1f, 0f, 0f)));

        if (settings.Grid && _gridBuffer != null && _gridVertexCount > 0 && _linePipeline != null)
        {
            commandList.SetPipeline(_linePipeline);
            commandList.SetGraphicsResourceSet(0, _lineFrameSet);
            commandList.SetVertexBuffer(0, _gridBuffer);
            commandList.Draw(_gridVertexCount);
        }

        if (scene == null)
            return;

        // Wireframe replaces the shaded surface. Drawing both makes a dense mesh look like a
        // solid white blob because every triangle edge is painted over the filled triangles.
        if (!settings.Wireframe && _meshPipeline != null)
        {
            commandList.SetPipeline(_meshPipeline);

            foreach (var mesh in scene.Meshes)
            {
                // Material set 0 binds the frame uniforms, material uniforms, texture and sampler.
                commandList.SetGraphicsResourceSet(0, scene.MaterialSetFor(mesh.MaterialIndex));
                commandList.SetVertexBuffer(0, mesh.VertexBuffer);
                commandList.SetIndexBuffer(mesh.IndexBuffer, IndexFormat.UInt32);
                commandList.DrawIndexed(mesh.IndexCount);
            }
        }

        if (settings.Wireframe && _linePipeline != null)
        {
            commandList.SetPipeline(_linePipeline);
            commandList.SetGraphicsResourceSet(0, _lineFrameSet);

            foreach (var mesh in scene.Meshes)
            {
                if (mesh.WireVertexBuffer == null || mesh.WireVertexCount == 0)
                    continue;

                commandList.SetVertexBuffer(0, mesh.WireVertexBuffer);
                commandList.Draw(mesh.WireVertexCount);
            }
        }

        if (settings.Bones && _overlayLinePipeline != null)
        {
            commandList.SetPipeline(_overlayLinePipeline);
            commandList.SetGraphicsResourceSet(0, _lineFrameSet);

            if (scene.BoneLines != null && scene.BoneLineCount > 0)
            {
                commandList.SetVertexBuffer(0, scene.BoneLines);
                commandList.Draw(scene.BoneLineCount);
            }

            if (_overlayPointPipeline != null && scene.BonePoints != null && scene.BonePointCount > 0)
            {
                commandList.SetPipeline(_overlayPointPipeline);
                // A pipeline change resets the bound resource sets in Veldrid's Vulkan backend.
                commandList.SetGraphicsResourceSet(0, _lineFrameSet);
                commandList.SetVertexBuffer(0, scene.BonePoints);
                commandList.Draw(scene.BonePointCount);
            }
        }

        if (settings.Dummies && _overlayLinePipeline != null && scene.DummyAxes != null && scene.DummyVertexCount > 0)
        {
            commandList.SetPipeline(_overlayLinePipeline);
            commandList.SetGraphicsResourceSet(0, _lineFrameSet);
            commandList.SetVertexBuffer(0, scene.DummyAxes);
            commandList.Draw(scene.DummyVertexCount);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _meshPipeline?.Dispose();
        _linePipeline?.Dispose();
        _overlayLinePipeline?.Dispose();
        _overlayPointPipeline?.Dispose();
        _meshVs.Dispose();
        _meshFs.Dispose();
        _lineVs.Dispose();
        _lineFs.Dispose();
        _gridBuffer?.Dispose();
        _whiteView.Dispose();
        _whiteTexture.Dispose();
        _sampler.Dispose();
        _lineFrameSet.Dispose();
        _frameBuffer.Dispose();
        _lineLayout.Dispose();
        _meshLayout.Dispose();
    }

    private void EnsurePipelines(OutputDescription outputs)
    {
        var colorFormat = outputs.ColorAttachments.Length > 0
            ? outputs.ColorAttachments[0].Format
            : PixelFormat.B8_G8_R8_A8_UNorm;
        var depthFormat = outputs.DepthAttachment?.Format;

        if (_meshPipeline != null && _linePipeline != null &&
            _pipelineColorFormat == colorFormat && _pipelineDepthFormat == depthFormat)
            return;

        _meshPipeline?.Dispose();
        _linePipeline?.Dispose();
        _overlayLinePipeline?.Dispose();
        _overlayPointPipeline?.Dispose();
        _meshPipeline = null;
        _linePipeline = null;
        _overlayLinePipeline = null;
        _overlayPointPipeline = null;

        _pipelineColorFormat = colorFormat;
        _pipelineDepthFormat = depthFormat;

        var factory = _gd.ResourceFactory;
        var blend = BlendStateDescription.SingleDisabled;
        var depthWrite = new DepthStencilStateDescription(true, true, ComparisonKind.LessEqual);
        var depthRead = new DepthStencilStateDescription(true, false, ComparisonKind.LessEqual);
        var rasterizer = RasterizerStateDescription.CullNone;

        _meshPipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            blend,
            depthWrite,
            rasterizer,
            PrimitiveTopology.TriangleList,
            new ShaderSetDescription(new[] { _meshVertexLayout }, new[] { _meshVs, _meshFs }),
            new[] { _meshLayout },
            outputs));

        _linePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            blend,
            depthRead,
            rasterizer,
            PrimitiveTopology.LineList,
            new ShaderSetDescription(new[] { _lineVertexLayout }, new[] { _lineVs, _lineFs }),
            new[] { _lineLayout },
            outputs));

        // Bone and dummy overlays ignore depth so a skeleton inside a skinned mesh stays visible.
        _overlayLinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            blend,
            DepthStencilStateDescription.Disabled,
            rasterizer,
            PrimitiveTopology.LineList,
            new ShaderSetDescription(new[] { _lineVertexLayout }, new[] { _lineVs, _lineFs }),
            new[] { _lineLayout },
            outputs));

        _overlayPointPipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            blend,
            DepthStencilStateDescription.Disabled,
            rasterizer,
            PrimitiveTopology.PointList,
            new ShaderSetDescription(new[] { _lineVertexLayout }, new[] { _lineVs, _lineFs }),
            new[] { _lineLayout },
            outputs));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct FrameUniforms
    {
        public readonly Matrix4x4 Mvp;
        public readonly Matrix4x4 Model;
        public readonly Vector4 Options;

        public FrameUniforms(Matrix4x4 mvp, Matrix4x4 model, Vector4 options)
        {
            Mvp = mvp;
            Model = model;
            Options = options;
        }
    }
}
