using System.Numerics;
using KilnEditor.Core.Documents;
using SharpGLTF.Schema2;
using SoulsFormats;

namespace KilnEditor.Core.Interchange;

/// <summary>
/// Imports glTF 2.0 geometry into a new FLVER2 document. This is a static bind-pose import:
/// positions, normals, first UV channel, triangle indices, material names and base-colour
/// texture paths. Skinning, animation, blend shapes and MTD/shader setup are out of scope.
/// </summary>
public static class GltfImporter
{
    /// <summary>DS1 Remastered's FLVER2 version.</summary>
    private const int FlverVersion = 0x2000D;

    public static FlverDocument ImportDocument(string gltfOrGlbPath)
    {
        var model = ModelRoot.Load(gltfOrGlbPath);

        var document = FlverDocument.CreateEmpty();
        var flver = document.Source;
        flver.Header.Version = FlverVersion;
        flver.Header.Unicode = true;

        // Standard DS1 vertex layout: position, normal and the first UV set.
        flver.BufferLayouts.Add(new FLVER2.BufferLayout
        {
            new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Normal, 0),
            new FLVER.LayoutMember(FLVER.LayoutType.Float2, FLVER.LayoutSemantic.UV, 0),
        });

        var materialIndexByGltf = new Dictionary<Material, int>();
        foreach (var material in model.LogicalMaterials)
        {
            var flverMaterial = new FLVER2.Material(material.Name, "MTE_Standard_mtl", 0);
            var path = BaseColorPath(material);
            if (!string.IsNullOrEmpty(path))
            {
                flverMaterial.Textures.Add(new FLVER2.Texture
                {
                    Type = "g_Diffuse",
                    Path = path,
                });
            }

            materialIndexByGltf[material] = flver.Materials.Count;
            flver.Materials.Add(flverMaterial);
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var hasVertices = false;

        foreach (var mesh in model.LogicalMeshes)
        {
            foreach (var primitive in mesh.Primitives)
            {
                var positions = primitive.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (positions is null || positions.Count == 0)
                    continue;

                var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var uvs = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var rawIndices = primitive.GetIndices();
                var indices = rawIndices is null
                    ? Array.Empty<int>()
                    : rawIndices.Select(i => (int)i).ToArray();
                if (indices.Length < 3)
                    continue;

                // FLVER2 face sets normally emit triangle strips; a plain list is written with
                // TriangleStrip = false and SoulsFormats handles the index size on write.
                for (var i = 0; i < indices.Length; i++)
                    indices[i] = Math.Clamp(indices[i], 0, positions.Count - 1);

                var vertices = new List<FLVER.Vertex>(positions.Count);
                for (var i = 0; i < positions.Count; i++)
                {
                    // Undo the exporter's Z mirror to get back into FLVER space.
                    var position = GltfConventions.Mirror(positions[i]);
                    var normal = GltfConventions.Mirror(
                        normals is not null && i < normals.Count ? normals[i] : Vector3.UnitY);
                    var vertex = new FLVER.Vertex(uvCapacity: 1)
                    {
                        Position = position,
                        Normal = normal,
                    };
                    var uv = uvs is not null && i < uvs.Count ? uvs[i] : Vector2.Zero;
                    vertex.UVs.Add(new Vector3(uv.X, uv.Y, 0));
                    vertices.Add(vertex);

                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                    hasVertices = true;
                }

                var materialIndex = primitive.Material is not null &&
                                    materialIndexByGltf.TryGetValue(primitive.Material, out var mapped)
                    ? mapped
                    : 0;

                var flverMesh = new FLVER2.Mesh
                {
                    Dynamic = 1,
                    MaterialIndex = materialIndex,
                    DefaultBoneIndex = -1,
                    Vertices = vertices,
                };
                flverMesh.FaceSets.Add(new FLVER2.FaceSet
                {
                    Indices = indices.ToList(),
                    TriangleStrip = false,
                    CullBackfaces = true,
                });
                flverMesh.VertexBuffers.Add(new FLVER2.VertexBuffer(0));
                flver.Meshes.Add(flverMesh);
            }
        }

        if (!hasVertices)
            throw new InvalidDataException("The glTF file has no triangle primitives to import.");

        flver.Header.BoundingBoxMin = min;
        flver.Header.BoundingBoxMax = max;

        document.NotifyBulkChanged();
        return document;
    }

    /// <summary>Imports a glTF/glb file and writes a standalone .flver.</summary>
    public static void Import(string gltfOrGlbPath, string outputFlverPath)
    {
        var document = ImportDocument(gltfOrGlbPath);
        document.Save(outputFlverPath);
    }

    private static string? BaseColorPath(Material material)
    {
        if (material.FindChannel("BaseColor") is not { } channel)
            return null;

        var name = channel.Texture?.PrimaryImage?.Name;
        if (string.IsNullOrWhiteSpace(name))
            name = material.Name;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        return Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));
    }
}
