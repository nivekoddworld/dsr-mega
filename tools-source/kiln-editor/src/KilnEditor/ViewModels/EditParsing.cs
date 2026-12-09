using System.Globalization;
using System.Numerics;

namespace KilnEditor.ViewModels;

/// <summary>Invariant-culture parsing for the inspector's text fields.</summary>
internal static class EditParsing
{
    public const NumberStyles FloatStyles = NumberStyles.Float;

    public static bool TryInt(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    public static bool TryFloat(string? text, out float value) =>
        float.TryParse(text, FloatStyles, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    public static bool TryVector(string? x, string? y, string? z, out Vector3 value)
    {
        value = default;
        if (!TryFloat(x, out var fx) || !TryFloat(y, out var fy) || !TryFloat(z, out var fz))
            return false;

        value = new Vector3(fx, fy, fz);
        return true;
    }

    public static string Format(float value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}
