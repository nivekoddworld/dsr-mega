using System.Numerics;
using System.Runtime.InteropServices;
using KilnEditor.Core.Documents;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace KilnEditor.Core.Interchange;

/// <summary>Exports the current document as glTF 2.0 (glb with embedded textures by default).</summary>
public static class GltfExporter
{
    public static void Export(FlverDocument document, string path)
    {
        var model = BuildModel(document);
        var settings = new WriteSettings
        {
            ImageWriting = ResourceWriteMode.BufferView,
            MergeBuffers = true,
        };

        if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            model.SaveGLB(path, settings);
        else
            model.SaveGLTF(path, settings);
    }

    public static byte[] ExportToGlbBytes(FlverDocument document)
    {
        var model = BuildModel(document);
        return model.WriteGLB(new WriteSettings
        {
            ImageWriting = ResourceWriteMode.BufferView,
            MergeBuffers = true,
        }).ToArray();
    }

    private static ModelRoot BuildModel(FlverDocument document)
    {
        var scene = document.CreateScene();
        var model = ModelRoot.CreateModel();
        model.Asset.Generator = "Kiln Editor";
        var rootScene = model.UseScene(0);

        // One glTF material per FLVER material, with an embedded PNG when there is a
        // decoded base-colour texture.
        var materials = new Material[scene.Materials.Count];
        for (var i = 0; i < scene.Materials.Count; i++)
        {
            var source = scene.Materials[i];
            var material = model.CreateMaterial(string.IsNullOrWhiteSpace(source.Name) ? $"Material{i}" : source.Name);
            material.InitializePBRMetallicRoughness();
            material.DoubleSided = true;

            if (material.FindChannel("BaseColor") is { } channel)
            {
#pragma warning disable CS0618 // Parameter is the canonical way to set a channel's RGBA factor here.
                channel.Parameter = source.BaseColor;
#pragma warning restore CS0618
                if (source.BaseColorTextureIndex >= 0 && source.BaseColorTextureIndex < scene.Textures.Count)
                {
                    var texture = scene.Textures[source.BaseColorTextureIndex];
                    if (texture.Rgba.Length > 0)
                    {
                        var image = model.CreateImage(SafeName(texture.Name, $"texture{i}"));
                        image.Content = new MemoryImage(PngEncoder.Encode(texture.Rgba, texture.Width, texture.Height));
                        channel.SetTexture(0, model.UseTexture(image));
                    }
                }
            }

            materials[i] = material;
        }

        foreach (var source in scene.Meshes)
        {
            if (source.Positions.Length == 0 || source.Indices.Length == 0)
                continue;

            var gltfMesh = model.CreateMesh(SafeName(source.Name, "mesh"));
            var primitive = gltfMesh.CreatePrimitive();

            // FLVER is left-handed and glTF is right-handed; mirroring Z also corrects winding.
            var gltfPositions = source.Positions.Select(GltfConventions.Mirror).ToArray();
            SetVertexAccessor(model, primitive, "POSITION", gltfPositions, 12, AttributeFormat.Float3);
            if (source.Normals.Length == source.Positions.Length)
            {
                var gltfNormals = source.Normals.Select(GltfConventions.Mirror).ToArray();
                SetVertexAccessor(model, primitive, "NORMAL", gltfNormals, 12, AttributeFormat.Float3);
            }
            if (source.Uv0.Length == source.Positions.Length)
                SetVertexAccessor(model, primitive, "TEXCOORD_0", source.Uv0, 8, AttributeFormat.Float2);

            var indices = new uint[source.Indices.Length];
            for (var i = 0; i < indices.Length; i++)
                indices[i] = (uint)Math.Max(0, source.Indices[i]);

            var indexBytes = MemoryMarshal.AsBytes(indices.AsSpan()).ToArray();
            var indexInfo = new MemoryAccessInfo(
                "INDICES", 0, indices.Length, 0, DimensionType.SCALAR, EncodingType.UNSIGNED_INT, false);
            var indexAccessor = model.CreateAccessor();
            indexAccessor.SetIndexData(new MemoryAccessor(new ArraySegment<byte>(indexBytes), indexInfo));
            primitive.SetIndexAccessor(indexAccessor);

            if (source.MaterialIndex >= 0 && source.MaterialIndex < materials.Length)
                primitive.Material = materials[source.MaterialIndex];

            rootScene.CreateNode(gltfMesh.Name).Mesh = gltfMesh;
        }

        return model;
    }

    private static void SetVertexAccessor<T>(
        ModelRoot model, MeshPrimitive primitive, string key, T[] values, int stride, AttributeFormat format)
        where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
        var info = new MemoryAccessInfo(key, 0, values.Length, stride, format);
        var accessor = model.CreateAccessor(key);
        accessor.SetVertexData(new MemoryAccessor(new ArraySegment<byte>(bytes), info));
        primitive.SetVertexAccessor(key, accessor);
    }

    private static string SafeName(string? name, string fallback) =>
        string.IsNullOrWhiteSpace(name) ? fallback : name.Replace('\\', '_').Replace('/', '_');
}
