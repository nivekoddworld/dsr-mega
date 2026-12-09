using KilnEditor.Core.Textures;
using SoulsFormats;

namespace KilnEditor.Core.Documents;

/// <summary>
/// Reads a FLVER2 out of a loose file, a DCX-compressed loose file, or a BND3/BND4 binder
/// (.partsbnd / .chrbnd included), and collects the textures that belong to it.
/// </summary>
internal static class FlverDocumentLoader
{
    private const string Flver2Format = "FLVER2";
    private const string Bnd3Format = "BND3";
    private const string Bnd4Format = "BND4";

    /// <summary>The parts of a loaded document the <see cref="FlverDocument"/> needs.</summary>
    internal sealed record LoadedDocument(
        FLVER2 Flver,
        string SourcePath,
        FlverContainerKind ContainerKind,
        string ContainerFormat,
        ISoulsFile? Container,
        BinderFile? ContainerEntry,
        IReadOnlyList<TextureHandle> Textures);

    public static LoadedDocument Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A file path is required.", nameof(path));

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Model file not found: {fullPath}", fullPath);

        // Binders first: SoulsFile.IsRead decompresses DCX for us.
        if (BND3.IsRead(fullPath, out BND3? bnd3))
            return FromBinder(fullPath, bnd3, bnd3.Files, FlverContainerKind.Bnd3, Bnd3Format);

        if (BND4.IsRead(fullPath, out BND4? bnd4))
            return FromBinder(fullPath, bnd4, bnd4.Files, FlverContainerKind.Bnd4, Bnd4Format);

        // FLVER0 is deliberately out of scope.
        if (FLVER0.Is(fullPath))
        {
            throw new NotSupportedException(
                $"'{Path.GetFileName(fullPath)}' is a FLVER0 model. Kiln Editor supports FLVER2 only " +
                "(Dark Souls 1 Remastered / Dark Souls 2 and later); FLVER0 is not supported.");
        }

        FLVER2 flver;
        try
        {
            flver = FLVER2.Read(fullPath);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                $"'{Path.GetFileName(fullPath)}' is not a FLVER2 file or a BND3/BND4 binder.", ex);
        }

        var textures = LoadLooseTextures(fullPath);
        return new LoadedDocument(flver, fullPath, FlverContainerKind.LooseFlver, Flver2Format, null, null, textures);
    }

    private static LoadedDocument FromBinder(
        string path,
        ISoulsFile container,
        IReadOnlyList<BinderFile> files,
        FlverContainerKind kind,
        string format)
    {
        BinderFile? entry = null;
        foreach (var file in files)
        {
            if (file.Name is not null && file.Bytes is not null &&
                file.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))
            {
                entry = file;
                break;
            }
        }

        if (entry is null)
        {
            throw new InvalidDataException(
                $"'{Path.GetFileName(path)}' is a {format} binder but contains no .flver entry " +
                $"({files.Count} file(s): {DescribeEntries(files)}).");
        }

        FLVER2 flver;
        try
        {
            flver = FLVER2.Read(entry.Bytes);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                $"Could not read the FLVER entry '{entry.Name}' from '{Path.GetFileName(path)}'.", ex);
        }

        var textures = LoadBinderTextures(path, files);
        return new LoadedDocument(flver, path, kind, format, container, entry, textures);
    }

    /// <summary>Merges the texture lists of every .tpf / .tpf.dcx entry in the binder.</summary>
    private static IReadOnlyList<TextureHandle> LoadBinderTextures(string path, IReadOnlyList<BinderFile> files)
    {
        var textures = new List<TextureHandle>();
        foreach (var file in files)
        {
            if (file.Name is null || file.Bytes is null)
                continue;
            if (!IsTpf(file.Name))
                continue;

            var source = $"{Path.GetFileName(path)}:{file.Name}";
            TpfTextureLoader.TryAppend(textures, file.Bytes, source);
        }

        return textures.Count == 0 ? Array.Empty<TextureHandle>() : textures;
    }

    /// <summary>Loose FLVER: look for a same-stem .tpf / .tpf.dcx beside the model.</summary>
    private static IReadOnlyList<TextureHandle> LoadLooseTextures(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
            return Array.Empty<TextureHandle>();

        var fileName = Path.GetFileName(path);
        if (fileName.EndsWith(".dcx", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^4];

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrEmpty(stem))
            return Array.Empty<TextureHandle>();

        var textures = new List<TextureHandle>();
        foreach (var extension in new[] { ".tpf", ".tpf.dcx" })
        {
            var candidate = Path.Combine(directory, stem + extension);
            if (TpfTextureLoader.TryAppendFile(textures, candidate))
                break;
        }

        return textures.Count == 0 ? Array.Empty<TextureHandle>() : textures;
    }

    private static bool IsTpf(string name) =>
        name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".tpf.dcx", StringComparison.OrdinalIgnoreCase);

    private static string DescribeEntries(IReadOnlyList<BinderFile> files)
    {
        if (files.Count == 0)
            return "empty";

        var names = new List<string>(Math.Min(files.Count, 8));
        for (var i = 0; i < files.Count && i < 8; i++)
            names.Add(files[i].Name ?? "(unnamed)");

        var suffix = files.Count > 8 ? ", ..." : string.Empty;
        return string.Join(", ", names) + suffix;
    }
}
