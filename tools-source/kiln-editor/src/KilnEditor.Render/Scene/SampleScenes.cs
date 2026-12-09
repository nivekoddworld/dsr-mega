using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Render.Scene;

/// <summary>
/// Hard-coded demo content so the viewport can be shown and self-tested before a document is
/// open: a textured cube, a solid tetrahedron, three bones and two dummies.
/// </summary>
public static class SampleScenes
{
    /// <summary>A test model matching <see cref="IRenderScene"/>.</summary>
    public static IRenderScene CreateCubeScene() => new SceneSnapshot
    {
        Meshes = new[] { CreateCube(), CreateTetrahedron() },
        Materials = new[]
        {
            new SceneMaterial
            {
                Name = "CheckerCube",
                Mtd = "demo",
                BaseColorTextureIndex = 0,
                BaseColor = Vector4.One,
            },
            new SceneMaterial
            {
                Name = "SolidTeal",
                Mtd = "demo",
                BaseColorTextureIndex = -1,
                BaseColor = new Vector4(0.25f, 0.72f, 0.62f, 1f),
            },
        },
        Textures = new[] { CreateCheckerTexture(64, 8) },
        Bones = new[]
        {
            new SceneBone { Name = "Root", Index = 0, ParentIndex = -1, WorldPosition = new Vector3(0f, -1f, 0f) },
            new SceneBone { Name = "Spine", Index = 1, ParentIndex = 0, WorldPosition = new Vector3(0f, 0f, 0f) },
            new SceneBone { Name = "Head", Index = 2, ParentIndex = 1, WorldPosition = new Vector3(0f, 1f, 0f) },
        },
        Dummies = new[]
        {
            new SceneDummy
            {
                Name = "Dummy_A",
                Index = 0,
                Position = new Vector3(-1.4f, 0f, 1.4f),
                Forward = Vector3.UnitZ,
                Upward = Vector3.UnitY,
                ReferenceId = 100,
            },
            new SceneDummy
            {
                Name = "Dummy_B",
                Index = 1,
                Position = new Vector3(1.4f, 0.4f, -1.4f),
                Forward = Vector3.Normalize(new Vector3(1f, 0f, -1f)),
                Upward = Vector3.UnitY,
                ReferenceId = 200,
            },
        },
        Bounds = new SceneBounds(new Vector3(-2.2f, -1f, -2.2f), new Vector3(2.4f, 1f, 2.2f)),
    };

    private static SceneMesh CreateCube()
    {
        var h = 1f;
        var positions = new List<Vector3>(24);
        var normals = new List<Vector3>(24);
        var uvs = new List<Vector2>(24);
        var indices = new List<int>(36);

        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(-h, -h, h), new Vector3(h, -h, h), new Vector3(h, h, h), new Vector3(-h, h, h),
            new Vector3(0f, 0f, 1f));
        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(h, -h, -h), new Vector3(-h, -h, -h), new Vector3(-h, h, -h), new Vector3(h, h, -h),
            new Vector3(0f, 0f, -1f));
        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(-h, -h, -h), new Vector3(-h, -h, h), new Vector3(-h, h, h), new Vector3(-h, h, -h),
            new Vector3(-1f, 0f, 0f));
        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(h, -h, h), new Vector3(h, -h, -h), new Vector3(h, h, -h), new Vector3(h, h, h),
            new Vector3(1f, 0f, 0f));
        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(-h, h, h), new Vector3(h, h, h), new Vector3(h, h, -h), new Vector3(-h, h, -h),
            new Vector3(0f, 1f, 0f));
        AddQuad(
            positions, normals, uvs, indices,
            new Vector3(-h, -h, -h), new Vector3(h, -h, -h), new Vector3(h, -h, h), new Vector3(-h, -h, h),
            new Vector3(0f, -1f, 0f));

        return new SceneMesh
        {
            Name = "Cube",
            MaterialIndex = 0,
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Uv0 = uvs.ToArray(),
            Indices = indices.ToArray(),
        };
    }

    private static SceneMesh CreateTetrahedron()
    {
        var offset = new Vector3(1.9f, -0.25f, 0f);
        var positions = new[]
        {
            new Vector3(0f, 0.75f, 0f),
            new Vector3(0.62f, -0.35f, 0.62f),
            new Vector3(-0.62f, -0.35f, 0.62f),
            new Vector3(0f, -0.35f, -0.75f),
        };

        var indices = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 1, 1, 3, 2 };

        for (var i = 0; i < positions.Length; i++)
            positions[i] += offset;

        return new SceneMesh
        {
            Name = "Tetrahedron",
            MaterialIndex = 1,
            Positions = positions,
            Normals = GeometryBuilder.ComputeNormals(positions, indices),
            Uv0 = new[] { Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero },
            Indices = indices,
        };
    }

    private static SceneTexture CreateCheckerTexture(int size, int cell)
    {
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dark = ((x / cell) + (y / cell)) % 2 == 0;
                var i = (y * size + x) * 4;
                rgba[i + 0] = dark ? (byte)184 : (byte)70;
                rgba[i + 1] = dark ? (byte)146 : (byte)112;
                rgba[i + 2] = dark ? (byte)84 : (byte)168;
                rgba[i + 3] = 255;
            }
        }

        return new SceneTexture
        {
            Name = "Checker",
            FormatName = "A8R8G8B8",
            Width = size,
            Height = size,
            Rgba = rgba,
        };
    }

    private static void AddQuad(
        List<Vector3> positions,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<int> indices,
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        Vector3 p3,
        Vector3 normal)
    {
        var baseIndex = positions.Count;
        positions.Add(p0);
        positions.Add(p1);
        positions.Add(p2);
        positions.Add(p3);

        for (var i = 0; i < 4; i++)
            normals.Add(normal);

        uvs.Add(new Vector2(0f, 1f));
        uvs.Add(new Vector2(1f, 1f));
        uvs.Add(new Vector2(1f, 0f));
        uvs.Add(new Vector2(0f, 0f));

        indices.Add(baseIndex);
        indices.Add(baseIndex + 1);
        indices.Add(baseIndex + 2);
        indices.Add(baseIndex);
        indices.Add(baseIndex + 2);
        indices.Add(baseIndex + 3);
    }
}
