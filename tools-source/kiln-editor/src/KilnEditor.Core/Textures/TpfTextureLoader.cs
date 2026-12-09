using System.Diagnostics;
using SoulsFormats;

namespace KilnEditor.Core.Textures;

/// <summary>
/// Builds lazy <see cref="TextureHandle"/> lists from TPF containers. Nothing is decoded here;
/// each handle decodes its texture on first access and caches the result.
/// </summary>
public static class TpfTextureLoader
{
    /// <summary>Appends every texture in <paramref name="tpf"/> to <paramref name="target"/>.</summary>
    public static void Append(ICollection<TextureHandle> target, TPF tpf)
    {
        if (target is null)
            throw new ArgumentNullException(nameof(target));
        if (tpf is null)
            return;

        for (var i = 0; i < tpf.Textures.Count; i++)
        {
            var texture = tpf.Textures[i];
            var name = string.IsNullOrEmpty(texture.Name) ? $"Texture {i}" : texture.Name;
            target.Add(new TextureHandle(name, () => TextureDecoder.Decode(texture)));
        }
    }

    /// <summary>
    /// Reads a TPF (optionally DCX-compressed) from bytes and appends its textures. A broken
    /// container is skipped rather than failing the whole load.
    /// </summary>
    public static bool TryAppend(ICollection<TextureHandle> target, byte[] tpfBytes, string sourceName)
    {
        if (target is null)
            throw new ArgumentNullException(nameof(target));
        if (tpfBytes is null || tpfBytes.Length == 0)
            return false;

        try
        {
            Append(target, TPF.Read(tpfBytes));
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Skipping TPF '{sourceName}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Reads a TPF file (optionally DCX-compressed) and appends its textures.</summary>
    public static bool TryAppendFile(ICollection<TextureHandle> target, string path)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            Append(target, TPF.Read(path));
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Skipping TPF '{path}': {ex.Message}");
            return false;
        }
    }
}
