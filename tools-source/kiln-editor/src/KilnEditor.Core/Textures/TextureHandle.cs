namespace KilnEditor.Core.Textures;

/// <summary>Decoded texture data, ready for the GPU.</summary>
public sealed class TexturePixels
{
    public string FormatName { get; init; } = string.Empty;

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>RGBA8, row-major, top-down.</summary>
    public byte[] Rgba { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// A lazy texture reference owned by a document. Decoding happens on first access and is cached.
/// </summary>
public sealed class TextureHandle
{
    private readonly Func<TexturePixels> _decode;
    private TexturePixels? _pixels;
    private Exception? _error;

    public TextureHandle(string name, Func<TexturePixels> decode)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
    }

    /// <summary>Texture name as stored in the TPF (usually without extension).</summary>
    public string Name { get; }

    public bool IsDecoded => _pixels != null;

    public bool HasFailed => _error != null;

    /// <summary>Decodes the texture, or throws the decoding error if it failed before.</summary>
    public TexturePixels GetPixels()
    {
        if (_pixels != null)
            return _pixels;
        if (_error != null)
            throw new InvalidOperationException($"Texture '{Name}' could not be decoded.", _error);

        try
        {
            _pixels = _decode();
            return _pixels;
        }
        catch (Exception ex)
        {
            _error = ex;
            throw new InvalidOperationException($"Texture '{Name}' could not be decoded.", ex);
        }
    }

    public bool TryGetPixels(out TexturePixels? pixels)
    {
        try
        {
            pixels = GetPixels();
            return true;
        }
        catch
        {
            pixels = null;
            return false;
        }
    }
}
