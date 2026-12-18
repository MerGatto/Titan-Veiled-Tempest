using System.Buffers.Binary;
using System.IO.Compression;

namespace TerrainGen;

/// Minimal PNG reader/writer: 8 or 16 bit, gray/RGB/RGBA/palette, no interlacing.
public sealed class Image
{
    public int Width, Height, Channels; // channels after decoding: 1, 3 or 4
    public float[] Data;                // row-major, top row first, 0..1 per channel

    public Image(int w, int h, int c) { Width = w; Height = h; Channels = c; Data = new float[w * h * c]; }

    public float this[int x, int y, int c]
    {
        get => Data[(y * Width + x) * Channels + c];
        set => Data[(y * Width + x) * Channels + c] = value;
    }
}

public static class Png
{
    static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public static Image Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        int pos = 8, width = 0, height = 0, bitDepth = 0, colorType = 0;
        byte[] palette = null;
        var idat = new MemoryStream();
        while (pos < file.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(pos));
            string type = System.Text.Encoding.ASCII.GetString(file, pos + 4, 4);
            var body = file.AsSpan(pos + 8, len);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    bitDepth = body[8];
                    colorType = body[9];
                    if (body[12] != 0) throw new NotSupportedException("interlaced PNG");
                    break;
                case "PLTE": palette = body.ToArray(); break;
                case "IDAT": idat.Write(body); break;
            }
            pos += 12 + len;
        }
        int samples = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException() };
        int bytesPerSample = bitDepth == 16 ? 2 : 1;
        if (bitDepth < 8) throw new NotSupportedException("bit depth " + bitDepth);
        int bpp = samples * bytesPerSample;
        int stride = width * bpp;
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        byte[] raw = new byte[(stride + 1) * height];
        z.ReadExactly(raw);

        byte[] prev = new byte[stride], cur = new byte[stride];
        int outChannels = colorType switch { 0 => 1, 4 => 1, 2 => 3, 3 => 3, _ => 4 };
        var img = new Image(width, height, outChannels);
        float max = bitDepth == 16 ? 65535f : 255f;
        for (int y = 0; y < height; y++)
        {
            int filter = raw[y * (stride + 1)];
            Buffer.BlockCopy(raw, y * (stride + 1) + 1, cur, 0, stride);
            Unfilter(filter, cur, prev, bpp);
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < outChannels; c++)
                {
                    float v;
                    if (colorType == 3) v = palette[cur[x] * 3 + c] / 255f;
                    else
                    {
                        int o = x * bpp + c * bytesPerSample;
                        v = (bitDepth == 16 ? (cur[o] << 8 | cur[o + 1]) : cur[o]) / max;
                    }
                    img[x, y, c] = v;
                }
            }
            (prev, cur) = (cur, prev);
        }
        return img;
    }

    static void Unfilter(int filter, byte[] cur, byte[] prev, int bpp)
    {
        for (int i = 0; i < cur.Length; i++)
        {
            int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
            int add = filter switch
            {
                0 => 0,
                1 => a,
                2 => b,
                3 => (a + b) >> 1,
                4 => Paeth(a, b, c),
                _ => throw new InvalidDataException("filter " + filter)
            };
            cur[i] = (byte)(cur[i] + add);
        }
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// Writes 8-bit (or 16-bit) gray, RGB or RGBA depending on img.Channels (1, 3, 4).
    public static void Write(string path, Image img, bool sixteenBit = false)
    {
        int colorType = img.Channels switch { 1 => 0, 3 => 2, 4 => 6, _ => throw new NotSupportedException() };
        int bps = sixteenBit ? 2 : 1;
        int bpp = img.Channels * bps;
        int stride = img.Width * bpp;
        using var fs = File.Create(path);
        fs.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), img.Height);
        ihdr[8] = (byte)(sixteenBit ? 16 : 8);
        ihdr[9] = (byte)colorType;
        WriteChunk(fs, "IHDR", ihdr);

        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] prev = new byte[stride], cur = new byte[stride], line = new byte[stride + 1];
            for (int y = 0; y < img.Height; y++)
            {
                for (int x = 0; x < img.Width; x++)
                    for (int c = 0; c < img.Channels; c++)
                    {
                        float v = Math.Clamp(img[x, y, c], 0f, 1f);
                        int o = x * bpp + c * bps;
                        if (sixteenBit)
                        {
                            int s = (int)MathF.Round(v * 65535f);
                            cur[o] = (byte)(s >> 8); cur[o + 1] = (byte)s;
                        }
                        else cur[o] = (byte)MathF.Round(v * 255f);
                    }
                // Paeth filter on every row: good for smooth images, harmless for flat ones.
                line[0] = 4;
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    line[i + 1] = (byte)(cur[i] - Paeth(a, b, c));
                }
                z.Write(line);
                (prev, cur) = (cur, prev);
            }
        }
        WriteChunk(fs, "IDAT", ms.ToArray());
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, data.Length);
        s.Write(buf);
        byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        uint crc = Crc32(t, 0xFFFFFFFFu);
        crc = Crc32(data, crc) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(buf, crc);
        s.Write(buf);
    }

    static uint[] _crcTable;

    static uint Crc32(byte[] data, uint crc)
    {
        if (_crcTable == null)
        {
            _crcTable = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                _crcTable[n] = c;
            }
        }
        foreach (byte b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
