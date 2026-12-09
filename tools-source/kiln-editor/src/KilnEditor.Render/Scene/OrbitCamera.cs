using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Render.Scene;

/// <summary>
/// Orbit camera in a Y-up, right-handed world. The projection maps depth to 0..1 (the native
/// range of both Vulkan and D3D11) and keeps Y pointing up on screen for all backends.
/// </summary>
internal sealed class OrbitCamera
{
    private const float MinDistance = 1e-4f;
    private const float MaxPitch = 1.5533f; // 89 degrees

    public Vector3 Target { get; private set; }

    /// <summary>Rotation around the world Y axis, radians.</summary>
    public float Yaw { get; private set; }

    /// <summary>Elevation above the target, radians, clamped to +/-89 degrees.</summary>
    public float Pitch { get; private set; }

    public float Distance { get; private set; } = 6f;

    public float FieldOfView { get; set; } = 0.8f;

    public float NearPlane { get; private set; } = 0.05f;

    public float FarPlane { get; private set; } = 500f;

    public Vector3 Position
    {
        get
        {
            var dir = Direction;
            return Target + dir * Distance;
        }
    }

    private Vector3 Direction
    {
        get
        {
            var cosPitch = MathF.Cos(Pitch);
            return new Vector3(
                cosPitch * MathF.Sin(Yaw),
                MathF.Sin(Pitch),
                cosPitch * MathF.Cos(Yaw));
        }
    }

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    public Matrix4x4 ViewProjection => Matrix4x4.Multiply(View, CreateProjection(FieldOfView, _aspect, NearPlane, FarPlane));

    private float _aspect = 1f;

    public void SetAspect(float aspect)
    {
        if (float.IsFinite(aspect) && aspect > 0f)
            _aspect = aspect;
    }

    public void Orbit(float deltaX, float deltaY)
    {
        Yaw += deltaX * 0.01f;
        Pitch = Math.Clamp(Pitch + deltaY * 0.01f, -MaxPitch, MaxPitch);

        if (Yaw > MathF.PI * 2f) Yaw -= MathF.PI * 2f;
        if (Yaw < -MathF.PI * 2f) Yaw += MathF.PI * 2f;
    }

    /// <summary>Pan in pixels; moves the target in the camera plane so geometry follows the cursor.</summary>
    public void Pan(float deltaX, float deltaY, int viewportHeight)
    {
        var height = Math.Max(1, viewportHeight);
        var worldPerPixel = 2f * Distance * MathF.Tan(FieldOfView * 0.5f) / height;

        var forward = -Direction;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        if (right.LengthSquared() < 1e-8f)
            right = Vector3.UnitX;
        var up = Vector3.Normalize(Vector3.Cross(right, forward));

        Target += (-right * deltaX + up * deltaY) * worldPerPixel;
    }

    public void Zoom(float delta)
    {
        // Mouse wheels report +/-1 (Avalonia) or +/-120 (Win32); accept both.
        var notches = MathF.Abs(delta) > 10f ? delta / 120f : delta;
        var factor = MathF.Pow(0.88f, notches);
        Distance = Math.Clamp(Distance * factor, MinDistance, 1e6f);
    }

    public void Reset()
    {
        Yaw = 0.6f;
        Pitch = 0.35f;
        Target = Vector3.Zero;
        Distance = 6f;
        UpdatePlanes(1f);
    }

    public void Frame(SceneBounds bounds, float aspect)
    {
        SetAspect(aspect);

        if (bounds.IsEmpty)
        {
            Reset();
            return;
        }

        var radius = MathF.Max(bounds.Radius, 1e-3f);
        Target = bounds.Center;
        Yaw = 0.6f;
        Pitch = 0.35f;
        Distance = radius / MathF.Sin(FieldOfView * 0.5f) * 1.35f;
        UpdatePlanes(radius);
    }

    private void UpdatePlanes(float radius)
    {
        NearPlane = MathF.Max(Distance * 0.002f, radius * 0.002f);
        FarPlane = Distance + radius * 32f + 1f;
        if (FarPlane <= NearPlane)
            FarPlane = NearPlane + 1f;
    }

    /// <summary>Right-handed projection whose depth range is 0..1, row-vector convention.</summary>
    public static Matrix4x4 CreateProjection(float fieldOfView, float aspect, float near, float far)
    {
        if (!float.IsFinite(aspect) || aspect <= 0f)
            aspect = 1f;

        var yScale = 1f / MathF.Tan(fieldOfView * 0.5f);
        var xScale = yScale / aspect;
        var range = far / (near - far);

        return new Matrix4x4(
            xScale, 0f, 0f, 0f,
            0f, yScale, 0f, 0f,
            0f, 0f, range, -1f,
            0f, 0f, near * range, 0f);
    }
}
