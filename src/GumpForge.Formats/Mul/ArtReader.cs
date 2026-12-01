using GumpForge.Formats.Uop;

namespace GumpForge.Formats.Mul;

/// <summary>
/// A decoded static item art entry (RGBA8888 pixel data + dimensions).
/// </summary>
public class StaticArtEntry
{
    public int ItemId { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] PixelData { get; init; } = [];
    public bool IsValid => Width > 0 && Height > 0 && PixelData.Length > 0;
}

/// <summary>
/// Reads UO static item art from either artidx.mul + art.mul or artLegacyMUL.uop.
/// Static items are stored at index (0x4000 + itemId).
/// </summary>
public class ArtReader : IDisposable
{
    private const int StaticOffset = 0x4000;
    private const string ArtUopPattern = "build/artlegacymul/{0:D8}.tga";
    private const int MaxArtIndex = 0x14000;

    private readonly Stream? _indexStream;
    private readonly Stream? _dataStream;
    private readonly BinaryReader? _indexReader;
    private readonly BinaryReader? _dataReader;
    private readonly int _entryCount;

    private readonly UopReader? _uopReader;
    private readonly Dictionary<int, ulong> _indexToHash = [];

    public bool IsUop => _uopReader is not null;

    public ArtReader(string indexPath, string dataPath)
    {
        _indexStream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _dataStream = new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _indexReader = new BinaryReader(_indexStream);
        _dataReader = new BinaryReader(_dataStream);
        _entryCount = (int)(_indexStream.Length / 12);
    }

    public ArtReader(string uopPath)
    {
        _uopReader = new UopReader(uopPath);
        for (int i = StaticOffset; i < MaxArtIndex; i++)
        {
            string filename = string.Format(ArtUopPattern, i);
            ulong hash = UopReader.HashFilename(filename);
            if (_uopReader.Entries.ContainsKey(hash))
            {
                _indexToHash[i] = hash;
            }
        }
    }

    public bool HasStaticItem(int itemId)
    {
        int index = StaticOffset + itemId;
        if (_uopReader is not null)
        {
            return _indexToHash.ContainsKey(index);
        }

        if (_indexStream is null || _indexReader is null || index < StaticOffset || index >= _entryCount)
            return false;

        _indexStream.Seek((long)index * 12, SeekOrigin.Begin);
        uint lookup = _indexReader.ReadUInt32();
        uint length = _indexReader.ReadUInt32();
        return lookup != 0xFFFFFFFF && length > 0;
    }

    public StaticArtEntry? ReadStaticItem(int itemId)
    {
        int index = StaticOffset + itemId;
        byte[]? rawData = null;

        if (_uopReader is not null)
        {
            if (!_indexToHash.TryGetValue(index, out ulong hash))
                return null;
            rawData = _uopReader.ReadEntry(hash);
        }
        else if (_indexStream is not null && _indexReader is not null && _dataStream is not null && _dataReader is not null)
        {
            if (index < StaticOffset || index >= _entryCount)
                return null;

            _indexStream.Seek((long)index * 12, SeekOrigin.Begin);
            uint lookup = _indexReader.ReadUInt32();
            uint length = _indexReader.ReadUInt32();
            if (lookup == 0xFFFFFFFF || length == 0 || lookup + length > _dataStream.Length)
                return null;

            _dataStream.Seek(lookup, SeekOrigin.Begin);
            rawData = _dataReader.ReadBytes((int)length);
        }

        if (rawData is null || rawData.Length < 8)
            return null;

        return DecodeStaticArt(rawData, itemId);
    }

    private static StaticArtEntry? DecodeStaticArt(byte[] rawData, int itemId)
    {
        try
        {
            using var ms = new MemoryStream(rawData);
            using var br = new BinaryReader(ms);

            br.ReadUInt32(); // 4-byte header / flags
            int width = br.ReadUInt16();
            int height = br.ReadUInt16();

            if (width <= 0 || height <= 0 || width >= 1024 || height >= 1024)
                return null;

            ushort[] lookups = new ushort[height];
            for (int y = 0; y < height; y++)
            {
                lookups[y] = br.ReadUInt16();
            }

            long dataStart = ms.Position; // 8 + height * 2
            byte[] pixels = new byte[width * height * 4];

            for (int y = 0; y < height; y++)
            {
                long rowPos = dataStart + lookups[y] * 2L;
                if (rowPos >= rawData.Length)
                    continue;

                ms.Seek(rowPos, SeekOrigin.Begin);
                int x = 0;

                while (ms.Position + 4 <= rawData.Length)
                {
                    ushort xOffset = br.ReadUInt16();
                    ushort xRun = br.ReadUInt16();

                    if (xOffset + xRun == 0)
                        break;

                    x += xOffset;
                    for (int r = 0; r < xRun && ms.Position + 2 <= rawData.Length; r++, x++)
                    {
                        ushort color = br.ReadUInt16();
                        if (color != 0 && x >= 0 && x < width)
                        {
                            int idx = (y * width + x) * 4;
                            int r5 = (color >> 10) & 0x1F;
                            int g5 = (color >> 5) & 0x1F;
                            int b5 = color & 0x1F;
                            pixels[idx + 0] = (byte)((r5 << 3) | (r5 >> 2));
                            pixels[idx + 1] = (byte)((g5 << 3) | (g5 >> 2));
                            pixels[idx + 2] = (byte)((b5 << 3) | (b5 >> 2));
                            pixels[idx + 3] = 255;
                        }
                    }
                }
            }

            return new StaticArtEntry
            {
                ItemId = itemId,
                Width = width,
                Height = height,
                PixelData = pixels
            };
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _indexReader?.Dispose();
        _dataReader?.Dispose();
        _indexStream?.Dispose();
        _dataStream?.Dispose();
        _uopReader?.Dispose();
        GC.SuppressFinalize(this);
    }
}
