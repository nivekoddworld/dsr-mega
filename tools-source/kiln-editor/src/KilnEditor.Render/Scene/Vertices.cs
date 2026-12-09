using System.Numerics;
using System.Runtime.InteropServices;

namespace KilnEditor.Render.Scene;

/// <summary>Mesh vertex uploaded to the GPU: position, normal, first UV channel.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MeshVertex
{
    public const uint SizeInBytes = 32;

    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 Uv;

    public MeshVertex(Vector3 position, Vector3 normal, Vector2 uv)
    {
        Position = position;
        Normal = normal;
        Uv = uv;
    }
}

/// <summary>Overlay vertex: world position plus an 8-bit-per-channel colour.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ColorVertex
{
    public const uint SizeInBytes = 16;

    public Vector3 Position;
    public uint Color;

    public ColorVertex(Vector3 position, uint color)
    {
        Position = position;
        Color = color;
    }

    public static uint Pack(Vector4 color)
    {
        var r = ToByte(color.X);
        var g = ToByte(color.Y);
        var b = ToByte(color.Z);
        var a = ToByte(color.W);
        return r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
    }

    public static uint Pack(byte r, byte g, byte b, byte a = 255) =>
        r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);

    private static byte ToByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
}
