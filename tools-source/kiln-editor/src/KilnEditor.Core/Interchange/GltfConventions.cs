using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Interchange;

/// <summary>
/// Axis and transform conventions shared by the glTF exporter and importer.
/// </summary>
/// <remarks>
/// FLVER models are authored for a left-handed viewpoint: X right, Y up, Z into the screen, and
/// triangles wind clockwise when seen from the front. glTF is right-handed with counter-clockwise
/// front faces. Mirroring Z converts both at once (a mirror reverses winding), so positions and
/// normals are stored as <c>(x, y, -z)</c> and triangle indices are used verbatim in both
/// directions. The conversion is its own inverse, so export → import is lossless.
/// </remarks>
internal static class GltfConventions
{
    /// <summary>S = diag(1, 1, -1, 1). S is its own inverse.</summary>
    public static readonly Matrix4x4 MirrorZ = Matrix4x4.CreateScale(1f, 1f, -1f);

    public static Vector3 Mirror(Vector3 value) => new(value.X, value.Y, -value.Z);

    /// <summary>Conjugates a row-vector local transform: M' = S * M * S.</summary>
    public static Matrix4x4 Mirror(Matrix4x4 value) => MirrorZ * value * MirrorZ;

    /// <summary>Builds an FLVER bone's local transform the same way <c>FLVER.Bone.ComputeLocalTransform</c> does.</summary>
    public static Matrix4x4 BoneLocalMatrix(Vector3 translation, Vector3 rotation, Vector3 scale) =>
        Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateRotationX(rotation.X)
        * Matrix4x4.CreateRotationZ(rotation.Z)
        * Matrix4x4.CreateRotationY(rotation.Y)
        * Matrix4x4.CreateTranslation(translation);

    /// <summary>
    /// Splits a local transform into FLVER translation / rotation (XZY euler radians) / scale.
    /// Inverse of <see cref="BoneLocalMatrix"/>; mirrors <paramref name="matrix"/> first when
    /// <paramref name="fromGltfSpace"/> is true.
    /// </summary>
    public static (Vector3 Translation, Vector3 Rotation, Vector3 Scale) DecomposeBone(
        Matrix4x4 matrix, bool fromGltfSpace)
    {
        if (fromGltfSpace)
            matrix = Mirror(matrix);

        var translation = matrix.Translation;

        var sx = new Vector3(matrix.M11, matrix.M12, matrix.M13).Length();
        var sy = new Vector3(matrix.M21, matrix.M22, matrix.M23).Length();
        var sz = new Vector3(matrix.M31, matrix.M32, matrix.M33).Length();
        if (sx < 1e-8f) sx = 1f;
        if (sy < 1e-8f) sy = 1f;
        if (sz < 1e-8f) sz = 1f;
        var scale = new Vector3(sx, sy, sz);

        // Remove scale, leaving R = Rx(a) * Rz(c) * Ry(b) in row-vector order.
        var m11 = matrix.M11 / sx;
        var m12 = matrix.M12 / sx;
        var m13 = matrix.M13 / sx;
        var m21 = matrix.M21 / sy;
        var m22 = matrix.M22 / sy;
        var m23 = matrix.M23 / sy;
        var m31 = matrix.M31 / sz;
        var m32 = matrix.M32 / sz;
        var m33 = matrix.M33 / sz;

        // R.M12 = -sin(c); R.M22 = cos(a)cos(c); R.M32 = -sin(a)cos(c);
        // R.M11 = cos(c)cos(b); R.M13 = -cos(c)sin(b).
        var c = MathF.Asin(Math.Clamp(-m12, -1f, 1f));
        var cosC = MathF.Cos(c);
        float a, b;
        if (MathF.Abs(cosC) > 1e-5f)
        {
            a = MathF.Atan2(-m32, m22);
            b = MathF.Atan2(-m13, m11);
        }
        else
        {
            // Gimbal lock: c is +/- 90 degrees, so only a+b (or a-b) is determined. Pick a = 0.
            // With a = 0 the matrix row is [sin(c)cos(b), 0, -sin(c)sin(b)].
            a = 0f;
            b = m12 > 0f ? MathF.Atan2(m23, -m21) : MathF.Atan2(-m23, m21);
        }

        return (translation, new Vector3(a, b, c), scale);
    }
}
