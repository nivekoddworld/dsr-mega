using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using Pfim;
using SoulsFormats;
using PfimImage = Pfim.Pfim;

namespace KilnEditor.Core.Textures;

/// <summary>
/// Turns a <see cref="TPF.Texture"/> into RGBA8 pixels. DDS bytes are produced with
/// <see cref="TPF.Texture.Headerize"/> (a no-op for PC textures, which already carry a DDS
/// header) and decoded with Pfim; block formats Pfim cannot produce are handed to
/// BCnEncoder.Net instead.
/// </summary>
/// <remarks>
/// Pfim 0.9.1 hands back 24/32-bit pixels in BGR(A) byte order (its DXT/BC decoders write
/// blue first). The conversion below reorders through the DDS colour masks when they exist,
/// so the resulting <see cref="TexturePixels.Rgba"/> is always true RGBA.
/// </remarks>
public static class TextureDecoder
{
    private const int DdsHeaderSize = 128;

    /// <summary>Decodes a TPF texture. Throws if the texture cannot be decoded.</summary>
    public static TexturePixels Decode(TPF.Texture texture)
    {
        if (texture is null)
            throw new ArgumentNullException(nameof(texture));

        return DecodeDds(GetDdsBytes(texture));
    }

    /// <summary>
    /// Returns full DDS bytes for a TPF texture. PC textures are already DDS; console textures
    /// get a header built by SoulsFormats. The source texture is never modified.
    /// </summary>
    public static byte[] GetDdsBytes(TPF.Texture texture)
    {
        if (texture is null)
            throw new ArgumentNullException(nameof(texture));

        var bytes = texture.Bytes;
        if (bytes is not null && IsDds(bytes))
            return bytes;

        var dds = texture.Headerize();
        if (dds is null || dds.Length < DdsHeaderSize || !IsDds(dds))
        {
            var name = string.IsNullOrEmpty(texture.Name) ? "(unnamed)" : texture.Name;
            throw new InvalidDataException($"TPF texture '{name}' did not produce a DDS file.");
        }

        return dds;
    }

    /// <summary>Decodes a complete DDS file to RGBA8, row-major and top-down.</summary>
    public static TexturePixels DecodeDds(byte[] dds)
    {
        if (dds is null)
            throw new ArgumentNullException(nameof(dds));
        if (!IsDds(dds))
            throw new InvalidDataException("Data is not a DDS file.");

        var info = DdsInfo.Parse(dds);

        // Pfim covers the expected DSR set (DXT1/3/5, BC4, BC5, BC6H, BC7) plus common
        // uncompressed formats. Anything it refuses falls through to BCnEncoder.
        Exception? pfimError = null;
        try
        {
            return DecodeWithPfim(dds, info);
        }
        catch (Exception ex)
        {
            pfimError = ex;
        }

        try
        {
            return DecodeWithBcn(dds, info);
        }
        catch (Exception bcnError)
        {
            Trace.WriteLine($"Texture decode failed ({info.FormatName} {info.Width}x{info.Height}): {pfimError?.Message} / {bcnError.Message}");
            throw new InvalidDataException(
                $"Could not decode DDS ({info.FormatName}, {info.Width}x{info.Height}).",
                new AggregateException(pfimError!, bcnError));
        }
    }

    // ---------------------------------------------------------------------
    // Decoders
    // ---------------------------------------------------------------------

    private static TexturePixels DecodeWithPfim(byte[] dds, in DdsInfo info)
    {
        using var stream = new MemoryStream(dds, writable: false);
        using var image = PfimImage.FromStream(stream, new PfimConfig());
        if (image.Compressed)
            image.Decompress();

        var width = image.Width;
        var height = image.Height;
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("DDS has no pixels.");

        var data = image.Data;
        if (data is null || data.Length == 0)
            throw new InvalidDataException("DDS decoded to an empty buffer.");

        var stride = image.Stride > 0 ? image.Stride : data.Length / height;
        var rgba = new byte[width * height * 4];

        switch (image.Format)
        {
            case Pfim.ImageFormat.Rgba32:
                Convert32(data, stride, rgba, width, height, info.Channels);
                break;

            case Pfim.ImageFormat.Rgb24:
                Convert24(data, stride, rgba, width, height, info.Channels);
                break;

            case Pfim.ImageFormat.Rgb8:
                // Pfim uses Rgb8 for BC4 (single channel, red) and for palettized DDS.
                // DSR TPF models use the BC4 meaning; a palettized pixel format is not supported.
                if (info.IsPalette)
                    throw new NotSupportedException("Palettized DDS textures are not supported.");
                Convert8(data, stride, rgba, width, height);
                break;

            case Pfim.ImageFormat.R5g5b5a1 or Pfim.ImageFormat.R5g6b5 or
                 Pfim.ImageFormat.R5g5b5 or Pfim.ImageFormat.Rgba16:
                Decode16(data, stride, rgba, width, height, info);
                break;

            default:
                throw new NotSupportedException($"Pfim pixel format {image.Format} is not handled.");
        }

        return new TexturePixels
        {
            FormatName = info.FormatName,
            Width = width,
            Height = height,
            Rgba = rgba,
        };
    }

    private static TexturePixels DecodeWithBcn(byte[] dds, in DdsInfo info)
    {
        if (info.BcFormat is null)
            throw new NotSupportedException($"BCnEncoder has no decoder for {info.FormatName}.");

        var offset = info.DataOffset;
        if (offset >= dds.Length)
            throw new InvalidDataException("DDS has no block data.");

        var width = info.Width;
        var height = info.Height;
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("DDS has no pixels.");

        var blockBytes = info.BcFormat.Value is CompressionFormat.Bc1 or CompressionFormat.Bc1WithAlpha or CompressionFormat.Bc4
            ? 8
            : 16;
        var blocksWide = (width + 3) / 4;
        var blocksHigh = (height + 3) / 4;
        var needed = Math.Min(blocksWide * blocksHigh * blockBytes, dds.Length - offset);
        var blocks = dds.AsSpan(offset, needed).ToArray();

        var colors = new BcDecoder().DecodeRaw(blocks, width, height, info.BcFormat.Value);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < colors.Length; i++)
        {
            rgba[i * 4 + 0] = colors[i].r;
            rgba[i * 4 + 1] = colors[i].g;
            rgba[i * 4 + 2] = colors[i].b;
            rgba[i * 4 + 3] = colors[i].a;
        }

        return new TexturePixels
        {
            FormatName = info.FormatName,
            Width = width,
            Height = height,
            Rgba = rgba,
        };
    }

    // ---------------------------------------------------------------------
    // Pixel munging
    // ---------------------------------------------------------------------

    private static void Convert32(byte[] src, int srcStride, byte[] dst, int width, int height, ChannelMap map)
    {
        var srcRowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var srcOffset = y * srcStride;
            if (srcOffset + srcRowBytes > src.Length)
                throw new InvalidDataException("DDS data ended before the last row.");

            var dstOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                dst[dstOffset + 0] = src[srcOffset + map.R];
                dst[dstOffset + 1] = src[srcOffset + map.G];
                dst[dstOffset + 2] = src[srcOffset + map.B];
                dst[dstOffset + 3] = map.A >= 0 ? src[srcOffset + map.A] : (byte)255;
                srcOffset += 4;
                dstOffset += 4;
            }
        }
    }

    private static void Convert24(byte[] src, int srcStride, byte[] dst, int width, int height, ChannelMap map)
    {
        var srcRowBytes = width * 3;
        var maxIndex = Math.Max(map.R, Math.Max(map.G, map.B));
        if (maxIndex > 2)
            throw new InvalidDataException("DDS 24-bit pixel format has a mask outside the pixel.");

        for (var y = 0; y < height; y++)
        {
            var srcOffset = y * srcStride;
            if (srcOffset + srcRowBytes > src.Length)
                throw new InvalidDataException("DDS data ended before the last row.");

            var dstOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                dst[dstOffset + 0] = src[srcOffset + map.R];
                dst[dstOffset + 1] = src[srcOffset + map.G];
                dst[dstOffset + 2] = src[srcOffset + map.B];
                dst[dstOffset + 3] = 255;
                srcOffset += 3;
                dstOffset += 4;
            }
        }
    }

    private static void Convert8(byte[] src, int srcStride, byte[] dst, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var srcOffset = y * srcStride;
            if (srcOffset + width > src.Length)
                throw new InvalidDataException("DDS data ended before the last row.");

            var dstOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                dst[dstOffset + 0] = src[srcOffset + x];
                dst[dstOffset + 1] = 0;
                dst[dstOffset + 2] = 0;
                dst[dstOffset + 3] = 255;
                dstOffset += 4;
            }
        }
    }

    private static void Decode16(byte[] src, int srcStride, byte[] dst, int width, int height, in DdsInfo info)
    {
        var srcRowBytes = width * 2;
        var r = info.MaskInfo(info.RMask);
        var g = info.MaskInfo(info.GMask);
        var b = info.MaskInfo(info.BMask);
        var a = info.MaskInfo(info.AMask);
        var masksUsable = r.Bits > 0 && g.Bits > 0 && b.Bits > 0;
        if (!masksUsable)
            throw new NotSupportedException("DDS 16-bit pixel format has no usable colour masks.");

        for (var y = 0; y < height; y++)
        {
            var srcOffset = y * srcStride;
            if (srcOffset + srcRowBytes > src.Length)
                throw new InvalidDataException("DDS data ended before the last row.");

            var dstOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(srcOffset, 2));
                srcOffset += 2;

                dst[dstOffset + 0] = ExpandTo8(value, r);
                dst[dstOffset + 1] = ExpandTo8(value, g);
                dst[dstOffset + 2] = ExpandTo8(value, b);
                dst[dstOffset + 3] = a.Bits > 0 ? ExpandTo8(value, a) : (byte)255;
                dstOffset += 4;
            }
        }
    }

    private static byte ExpandTo8(ushort value, in MaskInfo mask)
    {
        if (mask.Bits >= 8)
            return (byte)((value & mask.Mask) >> mask.Shift);

        var raw = (int)((value & mask.Mask) >> mask.Shift);
        return (byte)(raw * 255 / ((1 << mask.Bits) - 1));
    }

    private static bool IsDds(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == (byte)'D' && bytes[1] == (byte)'D' && bytes[2] == (byte)'S' && bytes[3] == (byte)' ';

    // ---------------------------------------------------------------------
    // DDS metadata
    // ---------------------------------------------------------------------

    /// <summary>Which byte of a 4-byte source pixel holds R, G, B and A; A is -1 for opaque.</summary>
    private readonly record struct ChannelMap(int R, int G, int B, int A);

    private readonly record struct MaskInfo(uint Mask, int Shift, int Bits);

    private readonly record struct DdsInfo(
        int Width,
        int Height,
        string FormatName,
        int DataOffset,
        CompressionFormat? BcFormat,
        bool IsPalette,
        uint RMask,
        uint GMask,
        uint BMask,
        uint AMask)
    {
        /// <summary>
        /// Source byte order of the decoded pixels. Pfim's DXT/BC decoders write BGR(A)
        /// regardless of any header, and its uncompressed path emits BGR(A) for the usual
        /// A8R8G8B8 masks; the masks settle it exactly when they are present.
        /// </summary>
        public ChannelMap Channels
        {
            get
            {
                if (BcFormat is not null)
                    return new ChannelMap(2, 1, 0, 3);

                if (RMask != 0 && GMask != 0 && BMask != 0)
                {
                    // Pfim swaps bytes 0 and 2 when R lives in a lower byte than G.
                    var swizzled = RMask < GMask;
                    return new ChannelMap(
                        SourceByte(RMask, swizzled),
                        SourceByte(GMask, swizzled),
                        SourceByte(BMask, swizzled),
                        AMask == 0 ? -1 : SourceByte(AMask, swizzled));
                }

                // No masks (DX10 implied formats, block formats): Pfim normalises these to
                // BGR(A) as well, so read them the same way.
                return new ChannelMap(2, 1, 0, 3);
            }
        }

        public MaskInfo MaskInfo(uint mask) =>
            mask == 0
                ? default
                : new MaskInfo(mask, BitOperations.TrailingZeroCount(mask), BitOperations.PopCount(mask));

        private static int SourceByte(uint mask, bool swizzled)
        {
            var index = BitOperations.TrailingZeroCount(mask) / 8;
            if (swizzled)
            {
                if (index == 0) index = 2;
                else if (index == 2) index = 0;
            }

            return index;
        }

        public static DdsInfo Parse(byte[] dds)
        {
            if (dds.Length < DdsHeaderSize)
                throw new InvalidDataException("DDS file is too small.");

            var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(12, 4));
            var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(16, 4));
            var pfFlags = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(80, 4));
            var rMask = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(92, 4));
            var gMask = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(96, 4));
            var bMask = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(100, 4));
            var aMask = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(104, 4));
            var fourCc = Encoding.ASCII.GetString(dds, 84, 4);

            var offset = DdsHeaderSize;
            var formatName = fourCc.TrimEnd('\0');
            var isDx10 = fourCc == "DX10";
            CompressionFormat? bc = fourCc switch
            {
                "DXT1" => CompressionFormat.Bc1,
                "DXT2" or "DXT3" => CompressionFormat.Bc2,
                "DXT4" or "DXT5" => CompressionFormat.Bc3,
                "ATI1" or "BC4U" => CompressionFormat.Bc4,
                "ATI2" or "BC5U" => CompressionFormat.Bc5,
                _ => null,
            };

            if (isDx10)
            {
                if (dds.Length < DdsHeaderSize + 20)
                    throw new InvalidDataException("DDS DX10 header is truncated.");

                var dxgi = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(DdsHeaderSize, 4));
                offset += 20;
                (formatName, bc) = MapDxgi(dxgi);
            }

            return new DdsInfo(width, height, formatName, offset, bc, (pfFlags & 0x20) != 0,
                rMask, gMask, bMask, aMask);
        }

        private static (string Name, CompressionFormat? Format) MapDxgi(uint dxgi) => dxgi switch
        {
            70 or 71 or 72 => ("BC1", CompressionFormat.Bc1),
            73 or 74 or 75 => ("BC2", CompressionFormat.Bc2),
            76 or 77 or 78 => ("BC3", CompressionFormat.Bc3),
            79 or 80 or 81 => ("BC4", CompressionFormat.Bc4),
            82 or 83 or 84 => ("BC5", CompressionFormat.Bc5),
            94 or 95 => ("BC6H", CompressionFormat.Bc6U),
            96 => ("BC6H", CompressionFormat.Bc6S),
            97 or 98 or 99 => ("BC7", CompressionFormat.Bc7),
            10 or 24 or 88 => ("R16G16B16A16", null),
            27 or 28 or 29 => ("R8G8B8A8", null),
            86 or 87 => ("B8G8R8A8", null),
            _ => ($"DXGI {dxgi}", null),
        };
    }
}
