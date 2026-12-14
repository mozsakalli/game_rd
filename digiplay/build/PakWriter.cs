using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Digiplay.Build;

// DPK3 ikili .pak yazici (AssetSource.cs PakSource ile %100 birebir uyumlu).
public sealed class PakWriter
{
    sealed class Item
    {
        public string Key;
        public string Guid;
        public byte[] Stored;
        public long RawLen;
        public string[] Deps;
    }

    readonly List<Item> _items = new();

    public void Add(string key, byte[] rawBytes, bool compress = true, string[] deps = null)
    {
        if (string.IsNullOrEmpty(key) || rawBytes == null)
            return;

        byte[] stored = rawBytes;
        if (compress && rawBytes.Length > 64)
        {
            using var ms = new MemoryStream(rawBytes.Length);
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rawBytes, 0, rawBytes.Length);
            var zipped = ms.ToArray();
            if (zipped.Length < rawBytes.Length)
                stored = zipped;
        }

        _items.Add(new Item
        {
            Key = key.Replace('\\', '/'),
            Guid = "",
            Stored = stored,
            RawLen = rawBytes.Length,
            Deps = deps ?? Array.Empty<string>()
        });
    }

    public void Write(string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        // 1) Index boyutunu hesapla (ilk geciste offset=0 ile olc, sonra gercek offsetlerle yaz)
        byte[] indexPlaceholder = BuildIndex(0);
        long dataStart = PakSource.HeaderSize + indexPlaceholder.Length;
        byte[] finalIndex = BuildIndex(dataStart);

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
        w.Write(PakSource.Magic);
        w.Write(_items.Count);
        w.Write(finalIndex.Length);
        w.Write(finalIndex);
        for (int i = 0; i < _items.Count; i++)
            w.Write(_items[i].Stored);
    }

    byte[] BuildIndex(long dataStart)
    {
        using var ms = new MemoryStream(512);
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        long offset = dataStart;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            WriteStr(w, it.Key);
            WriteStr(w, it.Guid);
            w.Write(offset);
            w.Write((long)it.Stored.Length);
            w.Write(it.RawLen);
            w.Write((ushort)it.Deps.Length);
            for (int d = 0; d < it.Deps.Length; d++)
                WriteStr(w, it.Deps[d]);
            offset += it.Stored.Length;
        }
        return ms.ToArray();
    }

    static void WriteStr(BinaryWriter w, string s)
    {
        byte[] b = string.IsNullOrEmpty(s) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(s);
        w.Write((ushort)b.Length);
        if (b.Length > 0) w.Write(b);
    }
}
