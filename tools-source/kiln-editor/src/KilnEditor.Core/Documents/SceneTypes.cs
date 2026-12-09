using System.Numerics;

namespace KilnEditor.Core.Documents;

/// <summary>
/// Everything the renderer needs to draw one model. Produced by <see cref="FlverDocument.CreateScene"/>
/// and consumed by <c>KilnEditor.Render</c>; no SoulsFormats or Avalonia types cross this boundary.
/// </summary>
public interface IRenderScene
{
    IReadOnlyList<SceneMesh> Meshes { get; }

    IReadOnlyList<SceneMaterial> Materials { get; }

    IReadOnlyList<SceneBone> Bones { get; }

    IReadOnlyList<SceneDummy> Dummies { get; }

    IReadOnlyList<SceneTexture> Textures { get; }

    SceneBounds Bounds { get; }
}

/// <summary>Axis-aligned bounds in model space.</summary>
public readonly struct SceneBounds
{
    public static readonly SceneBounds Empty = new(new Vector3(-1f), new Vector3(1f), true);

    public SceneBounds(Vector3 min, Vector3 max, bool isEmpty = false)
    {
        Min = min;
        Max = max;
        IsEmpty = isEmpty;
    }

    public Vector3 Min { get; }

    public Vector3 Max { get; }

    public bool IsEmpty { get; }

    public Vector3 Center => (Min + Max) * 0.5f;

    public Vector3 Size => Max - Min;

    public float Radius => IsEmpty ? 1f : MathF.Max(Size.X, MathF.Max(Size.Y, Size.Z)) * 0.5f;

    public static SceneBounds FromPoints(IReadOnlyList<Vector3> points)
    {
        if (points.Count == 0)
            return Empty;

        var min = points[0];
        var max = points[0];
        for (var i = 1; i < points.Count; i++)
        {
            min = Vector3.Min(min, points[i]);
            max = Vector3.Max(max, points[i]);
        }

        return new SceneBounds(min, max);
    }

    public static SceneBounds Union(SceneBounds a, SceneBounds b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        return new SceneBounds(Vector3.Min(a.Min, b.Min), Vector3.Max(a.Max, b.Max));
    }
}

/// <summary>One drawable triangle list in bind pose.</summary>
public sealed class SceneMesh
{
    public string Name { get; init; } = string.Empty;

    public int MaterialIndex { get; init; } = -1;

    public Vector3[] Positions { get; init; } = Array.Empty<Vector3>();

    public Vector3[] Normals { get; init; } = Array.Empty<Vector3>();

    /// <summary>First UV channel, one entry per vertex.</summary>
    public Vector2[] Uv0 { get; init; } = Array.Empty<Vector2>();

    /// <summary>Triangle-list indices, three per triangle.</summary>
    public int[] Indices { get; init; } = Array.Empty<int>();
}

public sealed class SceneMaterial
{
    public string Name { get; init; } = string.Empty;

    public string Mtd { get; init; } = string.Empty;

    /// <summary>Index into <see cref="IRenderScene.Textures"/>, or -1 for an untextured material.</summary>
    public int BaseColorTextureIndex { get; init; } = -1;

    public Vector4 BaseColor { get; init; } = Vector4.One;
}

public sealed class SceneBone
{
    public string Name { get; init; } = string.Empty;

    public int Index { get; init; }

    public int ParentIndex { get; init; } = -1;

    public Vector3 LocalTranslation { get; init; }

    /// <summary>Bind-pose position in model space, accumulated up the parent chain.</summary>
    public Vector3 WorldPosition { get; init; }
}

public sealed class SceneDummy
{
    public string Name { get; init; } = string.Empty;

    public int Index { get; init; }

    public Vector3 Position { get; init; }

    public Vector3 Forward { get; init; } = Vector3.UnitZ;

    public Vector3 Upward { get; init; } = Vector3.UnitY;

    public int ReferenceId { get; init; }

    public int ParentBoneIndex { get; init; } = -1;
}

public sealed class SceneTexture
{
    public string Name { get; init; } = string.Empty;

    public string FormatName { get; init; } = string.Empty;

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>RGBA8, row-major, top-down.</summary>
    public byte[] Rgba { get; init; } = Array.Empty<byte>();
}

/// <summary>Simple mutable container for a renderer input snapshot.</summary>
public sealed class SceneSnapshot : IRenderScene
{
    public IReadOnlyList<SceneMesh> Meshes { get; set; } = Array.Empty<SceneMesh>();

    public IReadOnlyList<SceneMaterial> Materials { get; set; } = Array.Empty<SceneMaterial>();

    public IReadOnlyList<SceneBone> Bones { get; set; } = Array.Empty<SceneBone>();

    public IReadOnlyList<SceneDummy> Dummies { get; set; } = Array.Empty<SceneDummy>();

    public IReadOnlyList<SceneTexture> Textures { get; set; } = Array.Empty<SceneTexture>();

    public SceneBounds Bounds { get; set; } = SceneBounds.Empty;

    public static SceneSnapshot Empty { get; } = new();
}
