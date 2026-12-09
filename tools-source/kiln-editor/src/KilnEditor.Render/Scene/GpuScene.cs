using System.Numerics;
using KilnEditor.Core.Documents;
using Veldrid;

namespace KilnEditor.Render.Scene;

/// <summary>
/// GPU mirror of an <see cref="IRenderScene"/>: vertex/index buffers, textures, material uniform
/// buffers and overlay geometry. Rebuilt from scratch every time the scene is replaced.
/// </summary>
internal sealed class GpuScene : IDisposable
{
    private readonly List<MeshDraw> _meshes = new();
    private readonly List<MaterialDraw> _materials = new();
    private readonly List<Texture> _textures = new();
    private readonly List<TextureView> _textureViews = new();
    private DeviceBuffer? _materialUniforms;
    private ResourceSet? _defaultMaterial;
    private DeviceBuffer? _defaultMaterialUniforms;
    private bool _disposed;

    public GpuScene(
        GraphicsDevice gd,
        ResourceLayout meshLayout,
        DeviceBuffer frameBuffer,
        Sampler sampler,
        TextureView whiteView,
        IRenderScene? scene)
    {
        scene ??= SceneSnapshot.Empty;
        Bounds = ComputeBounds(scene);

        // Textures first: materials resolve their base-colour index into this array.
        foreach (var texture in scene.Textures ?? Array.Empty<SceneTexture>())
        {
            if (!TryCreateTexture(gd, texture, out var gpuTexture, out var view))
            {
                _textures.Add(null!);
                _textureViews.Add(null!);
                continue;
            }

            _textures.Add(gpuTexture!);
            _textureViews.Add(view!);
        }

        var materials = scene.Materials ?? Array.Empty<SceneMaterial>();
        var uniformStride = Align(32u, Math.Max(16u, gd.UniformBufferMinOffsetAlignment));
        if (materials.Count > 0)
        {
            var buffer = gd.ResourceFactory.CreateBuffer(
                new BufferDescription(uniformStride * (uint)materials.Count, BufferUsage.UniformBuffer));
            _materialUniforms = buffer;

            for (var i = 0; i < materials.Count; i++)
            {
                var material = materials[i];
                var textureView = whiteView;
                var paramsValue = new Vector4(0f, 1f, 0f, 0f);

                var textureIndex = material.BaseColorTextureIndex;
                if ((uint)textureIndex < (uint)_textureViews.Count && _textureViews[(int)textureIndex] != null)
                {
                    textureView = _textureViews[(int)textureIndex];
                    paramsValue.X = 1f;
                }

                var offset = uniformStride * (uint)i;
                gd.UpdateBuffer(buffer, offset, new MaterialUniforms(material.BaseColor, paramsValue));

                var set = gd.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
                    meshLayout,
                    frameBuffer,
                    new DeviceBufferRange(buffer, offset, 32),
                    textureView,
                    sampler));

                _materials.Add(new MaterialDraw(set));
            }
        }

        // Meshes.
        var meshes = scene.Meshes ?? Array.Empty<SceneMesh>();
        for (var i = 0; i < meshes.Count; i++)
        {
            var draw = TryCreateMesh(gd, meshes[i], i);
            if (draw != null)
                _meshes.Add(draw);
        }

        // Fallback material for meshes without a (valid) material index.
        var defaultUniforms = gd.ResourceFactory.CreateBuffer(new BufferDescription(32, BufferUsage.UniformBuffer));
        gd.UpdateBuffer(defaultUniforms, 0u, new MaterialUniforms(Vector4.One, new Vector4(0f, 1f, 0f, 0f)));
        _defaultMaterialUniforms = defaultUniforms;
        _defaultMaterial = gd.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            meshLayout,
            frameBuffer,
            new DeviceBufferRange(defaultUniforms, 0, 32),
            whiteView,
            sampler));

        // Overlays.
        GeometryBuilder.BuildBoneOverlay(scene.Bones ?? Array.Empty<SceneBone>(), out var boneLines, out var bonePoints);
        BoneLines = CreateVertexBuffer(gd, boneLines);
        BoneLineCount = (uint)boneLines.Length;
        BonePoints = CreateVertexBuffer(gd, bonePoints);
        BonePointCount = (uint)bonePoints.Length;

        var axisLength = MathF.Max(Bounds.Radius * 0.1f, 0.02f);
        var dummyAxes = GeometryBuilder.BuildDummyOverlay(scene.Dummies ?? Array.Empty<SceneDummy>(), axisLength);
        DummyAxes = CreateVertexBuffer(gd, dummyAxes);
        DummyVertexCount = (uint)dummyAxes.Length;

        TextureCount = _textureViews.Count(v => v != null);
    }

    public SceneBounds Bounds { get; }

    public IReadOnlyList<MeshDraw> Meshes => _meshes;

    public int TextureCount { get; }

    public int MaterialCount => _materials.Count;

    public DeviceBuffer? BoneLines { get; }

    public uint BoneLineCount { get; }

    public DeviceBuffer? BonePoints { get; }

    public uint BonePointCount { get; }

    public DeviceBuffer? DummyAxes { get; }

    public uint DummyVertexCount { get; }

    public ResourceSet MaterialSetFor(int index) =>
        (uint)index < (uint)_materials.Count ? _materials[index].Set : _defaultMaterial!;

    /// <summary>Builds the wireframe line buffers once, the first time wireframe is shown.</summary>
    public void EnsureWireframe(GraphicsDevice gd)
    {
        foreach (var mesh in _meshes)
            mesh.EnsureWireframe(gd);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var mesh in _meshes)
            mesh.Dispose();
        foreach (var material in _materials)
            material.Dispose();
        foreach (var view in _textureViews)
            view?.Dispose();
        foreach (var texture in _textures)
            texture?.Dispose();
        _defaultMaterial?.Dispose();
        _defaultMaterialUniforms?.Dispose();
        _materialUniforms?.Dispose();
        BoneLines?.Dispose();
        BonePoints?.Dispose();
        DummyAxes?.Dispose();
    }

    private static MeshDraw? TryCreateMesh(GraphicsDevice gd, SceneMesh mesh, int index)
    {
        if (mesh == null || mesh.Positions == null || mesh.Positions.Length < 3)
            return null;

        var positions = mesh.Positions;
        var indices = mesh.Indices ?? Array.Empty<int>();
        if (indices.Length < 3)
            return null;

        var normals = mesh.Normals != null && mesh.Normals.Length == positions.Length
            ? mesh.Normals
            : GeometryBuilder.ComputeNormals(positions, indices);
        var uvs = mesh.Uv0 != null && mesh.Uv0.Length == positions.Length ? mesh.Uv0 : null;

        var vertices = new MeshVertex[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var normal = i < normals.Length ? normals[i] : Vector3.UnitY;
            var uv = uvs != null ? uvs[i] : Vector2.Zero;
            vertices[i] = new MeshVertex(positions[i], normal, uv);
        }

        // Keep only triangles whose indices are in range.
        var valid = new List<int>(indices.Length);
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            if ((uint)indices[t] >= (uint)positions.Length ||
                (uint)indices[t + 1] >= (uint)positions.Length ||
                (uint)indices[t + 2] >= (uint)positions.Length)
                continue;

            valid.Add(indices[t]);
            valid.Add(indices[t + 1]);
            valid.Add(indices[t + 2]);
        }

        if (valid.Count == 0)
            return null;

        var vertexBuffer = gd.ResourceFactory.CreateBuffer(
            new BufferDescription(MeshVertex.SizeInBytes * (uint)vertices.Length, BufferUsage.VertexBuffer));
        gd.UpdateBuffer(vertexBuffer, 0u, vertices);

        var indexArray = valid.ToArray();
        var indexBuffer = gd.ResourceFactory.CreateBuffer(
            new BufferDescription(sizeof(uint) * (uint)indexArray.Length, BufferUsage.IndexBuffer));
        gd.UpdateBuffer(indexBuffer, 0u, indexArray);

        return new MeshDraw
        {
            Name = mesh.Name,
            Source = mesh,
            VertexBuffer = vertexBuffer,
            IndexBuffer = indexBuffer,
            IndexCount = (uint)indexArray.Length,
            MaterialIndex = mesh.MaterialIndex,
        };
    }

    private static DeviceBuffer? CreateVertexBuffer(GraphicsDevice gd, ColorVertex[] vertices)
    {
        if (vertices.Length == 0)
            return null;

        var buffer = gd.ResourceFactory.CreateBuffer(
            new BufferDescription(ColorVertex.SizeInBytes * (uint)vertices.Length, BufferUsage.VertexBuffer));
        gd.UpdateBuffer(buffer, 0u, vertices);
        return buffer;
    }

    private static bool TryCreateTexture(GraphicsDevice gd, SceneTexture? source, out Texture? texture, out TextureView? view)
    {
        texture = null;
        view = null;

        if (source == null || source.Width <= 0 || source.Height <= 0)
            return false;

        var width = (uint)source.Width;
        var height = (uint)source.Height;
        var rgba = source.Rgba;
        if (rgba == null || rgba.Length < (long)width * height * 4)
            return false;

        texture = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        gd.UpdateTexture(texture, rgba, 0, 0, 0, width, height, 1, 0, 0);
        view = gd.ResourceFactory.CreateTextureView(texture);
        return true;
    }

    private static SceneBounds ComputeBounds(IRenderScene scene)
    {
        if (!scene.Bounds.IsEmpty)
            return scene.Bounds;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;

        foreach (var mesh in scene.Meshes ?? Array.Empty<SceneMesh>())
        {
            if (mesh?.Positions == null)
                continue;

            foreach (var position in mesh.Positions)
            {
                if (!IsFinite(position))
                    continue;
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
                any = true;
            }
        }

        return any ? new SceneBounds(min, max) : SceneBounds.Empty;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static uint Align(uint value, uint alignment) =>
        alignment <= 1 ? value : (value + alignment - 1) / alignment * alignment;

    private readonly struct MaterialUniforms
    {
        public readonly Vector4 BaseColor;
        public readonly Vector4 Params;

        public MaterialUniforms(Vector4 baseColor, Vector4 parameters)
        {
            BaseColor = baseColor;
            Params = parameters;
        }
    }

    public sealed class MeshDraw : IDisposable
    {
        public string Name { get; init; } = string.Empty;

        public SceneMesh Source { get; init; } = null!;

        public DeviceBuffer VertexBuffer { get; init; } = null!;

        public DeviceBuffer IndexBuffer { get; init; } = null!;

        public uint IndexCount { get; init; }

        public int MaterialIndex { get; init; }

        public DeviceBuffer? WireVertexBuffer { get; private set; }

        public uint WireVertexCount { get; private set; }

        public void EnsureWireframe(GraphicsDevice gd)
        {
            if (WireVertexBuffer != null)
                return;

            var wire = GeometryBuilder.BuildWireframe(Source, GeometryBuilder.WireColor);
            if (wire.Length == 0)
                return;

            WireVertexBuffer = gd.ResourceFactory.CreateBuffer(
                new BufferDescription(ColorVertex.SizeInBytes * (uint)wire.Length, BufferUsage.VertexBuffer));
            gd.UpdateBuffer(WireVertexBuffer, 0u, wire);
            WireVertexCount = (uint)wire.Length;
        }

        public void Dispose()
        {
            VertexBuffer?.Dispose();
            IndexBuffer?.Dispose();
            WireVertexBuffer?.Dispose();
        }
    }

    public sealed class MaterialDraw : IDisposable
    {
        public MaterialDraw(ResourceSet set)
        {
            Set = set;
        }

        public ResourceSet Set { get; }

        public void Dispose() => Set?.Dispose();
    }
}
