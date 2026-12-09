using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Render.Scene;

/// <summary>Builds CPU-side line/point geometry for grids and editor overlays.</summary>
internal static class GeometryBuilder
{
    public static readonly uint GridColor = ColorVertex.Pack(58, 62, 70);
    public static readonly uint GridAxisXColor = ColorVertex.Pack(150, 70, 76);
    public static readonly uint GridAxisZColor = ColorVertex.Pack(70, 96, 160);
    public static readonly uint BoneLineColor = ColorVertex.Pack(232, 176, 74);
    public static readonly uint BonePointColor = ColorVertex.Pack(120, 208, 255);
    public static readonly uint WireColor = ColorVertex.Pack(196, 220, 240);

    private static readonly uint DummyForwardColor = ColorVertex.Pack(90, 150, 255);
    private static readonly uint DummyUpColor = ColorVertex.Pack(120, 230, 120);
    private static readonly uint DummySideColor = ColorVertex.Pack(255, 110, 110);

    /// <summary>Ground grid on the XZ plane, with tinted X and Z axes.</summary>
    public static ColorVertex[] BuildGrid(int halfExtent = 10, float step = 1f)
    {
        var vertices = new List<ColorVertex>((halfExtent * 2 + 1) * 4);

        for (var i = -halfExtent; i <= halfExtent; i++)
        {
            var offset = i * step;

            var zAxisVertexColor = i == 0 ? GridAxisZColor : GridColor;
            vertices.Add(new ColorVertex(new Vector3(offset, 0f, -halfExtent * step), zAxisVertexColor));
            vertices.Add(new ColorVertex(new Vector3(offset, 0f, halfExtent * step), zAxisVertexColor));

            var xAxisVertexColor = i == 0 ? GridAxisXColor : GridColor;
            vertices.Add(new ColorVertex(new Vector3(-halfExtent * step, 0f, offset), xAxisVertexColor));
            vertices.Add(new ColorVertex(new Vector3(halfExtent * step, 0f, offset), xAxisVertexColor));
        }

        return vertices.ToArray();
    }

    /// <summary>Parent-to-child bone lines, plus one point per joint.</summary>
    public static void BuildBoneOverlay(
        IReadOnlyList<SceneBone> bones,
        out ColorVertex[] lines,
        out ColorVertex[] points)
    {
        var lineList = new List<ColorVertex>(bones.Count * 2);
        var pointList = new List<ColorVertex>(bones.Count);

        for (var i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            pointList.Add(new ColorVertex(bone.WorldPosition, BonePointColor));

            if (bone.ParentIndex < 0 || bone.ParentIndex >= bones.Count || bone.ParentIndex == i)
                continue;

            lineList.Add(new ColorVertex(bones[bone.ParentIndex].WorldPosition, BoneLineColor));
            lineList.Add(new ColorVertex(bone.WorldPosition, BoneLineColor));
        }

        lines = lineList.ToArray();
        points = pointList.ToArray();
    }

    /// <summary>Three small axes per dummy: Forward, Upward and their cross product.</summary>
    public static ColorVertex[] BuildDummyOverlay(IReadOnlyList<SceneDummy> dummies, float axisLength)
    {
        var vertices = new List<ColorVertex>(dummies.Count * 6);
        if (axisLength <= 0f)
            axisLength = 0.1f;

        foreach (var dummy in dummies)
        {
            var forward = Normalize(dummy.Forward, Vector3.UnitZ);
            var up = dummy.Upward - forward * Vector3.Dot(dummy.Upward, forward);
            if (up.LengthSquared() < 1e-10f)
                up = Vector3.UnitY - forward * Vector3.Dot(Vector3.UnitY, forward);
            up = Normalize(up, Vector3.UnitY);
            var side = Normalize(Vector3.Cross(forward, up), Vector3.UnitX);

            AddAxis(vertices, dummy.Position, forward, DummyForwardColor, axisLength);
            AddAxis(vertices, dummy.Position, up, DummyUpColor, axisLength);
            AddAxis(vertices, dummy.Position, side, DummySideColor, axisLength);
        }

        return vertices.ToArray();
    }

    /// <summary>Triangle edges as a line list, for the wireframe overlay.</summary>
    public static ColorVertex[] BuildWireframe(SceneMesh mesh, uint color)
    {
        var positions = mesh.Positions;
        var indices = mesh.Indices;
        if (positions.Length == 0 || indices.Length < 3)
            return Array.Empty<ColorVertex>();

        var triangleCount = indices.Length / 3;
        var vertices = new List<ColorVertex>(triangleCount * 6);

        for (var t = 0; t < triangleCount; t++)
        {
            var i0 = indices[t * 3];
            var i1 = indices[t * 3 + 1];
            var i2 = indices[t * 3 + 2];
            if ((uint)i0 >= (uint)positions.Length ||
                (uint)i1 >= (uint)positions.Length ||
                (uint)i2 >= (uint)positions.Length)
                continue;

            var p0 = positions[i0];
            var p1 = positions[i1];
            var p2 = positions[i2];

            vertices.Add(new ColorVertex(p0, color));
            vertices.Add(new ColorVertex(p1, color));
            vertices.Add(new ColorVertex(p1, color));
            vertices.Add(new ColorVertex(p2, color));
            vertices.Add(new ColorVertex(p2, color));
            vertices.Add(new ColorVertex(p0, color));
        }

        return vertices.ToArray();
    }

    /// <summary>Fallback smooth normals for meshes that arrive without normals.</summary>
    public static Vector3[] ComputeNormals(Vector3[] positions, int[] indices)
    {
        var normals = new Vector3[positions.Length];

        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var i0 = indices[t];
            var i1 = indices[t + 1];
            var i2 = indices[t + 2];
            if ((uint)i0 >= (uint)positions.Length ||
                (uint)i1 >= (uint)positions.Length ||
                (uint)i2 >= (uint)positions.Length)
                continue;

            var face = Vector3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]);
            normals[i0] += face;
            normals[i1] += face;
            normals[i2] += face;
        }

        for (var i = 0; i < normals.Length; i++)
            normals[i] = Normalize(normals[i], Vector3.UnitY);

        return normals;
    }

    private static void AddAxis(List<ColorVertex> vertices, Vector3 origin, Vector3 direction, uint color, float length)
    {
        vertices.Add(new ColorVertex(origin, color));
        vertices.Add(new ColorVertex(origin + direction * length, color));
    }

    private static Vector3 Normalize(Vector3 value, Vector3 fallback)
    {
        var lengthSquared = value.LengthSquared();
        return lengthSquared > 1e-12f && float.IsFinite(lengthSquared)
            ? value / MathF.Sqrt(lengthSquared)
            : fallback;
    }
}
