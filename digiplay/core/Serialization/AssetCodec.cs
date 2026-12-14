using System;
using System.IO;
using System.Text;

namespace Digiplay;

// Sifir-reflection, AOT-uyumlu Font + SpriteTable ikili codec'i.
// DOBJ basligini korur (magic "DOBJ" + string tablosu + tip adi) -> SpriteTable.IsTable() ile %100 uyumlu.
public static class AssetCodec
{
    public const int FormatVersion = 100; // Digiplay kompakt sabit-sema DOBJ surumu

    // AssetDatabase.ObjectDeserializer kancasina tek satirla baglanir.
    public static void Install(AssetDatabase assets)
    {
        if (assets == null)
            return;
        assets.ObjectDeserializer = (key, bytes, into) => Read(bytes, assets, into);
    }

    public static byte[] WriteSpriteTable(SpriteTable t)
    {
        using var ms = new MemoryStream(1024);
        using var w = new BinaryWriter(ms);
        WriteHeader(w, nameof(SpriteTable));
        w.Write(t.SinglePage);
        w.Write(t.Pages.Count);
        for (int i = 0; i < t.Pages.Count; i++)
        {
            var p = t.Pages[i];
            w.Write(p.Artifact ?? "");
            w.Write(p.Width);
            w.Write(p.Height);
            w.Write(p.PiecesX);
            w.Write(p.PiecesY);
        }
        w.Write(t.Regions.Count);
        for (int i = 0; i < t.Regions.Count; i++)
        {
            var r = t.Regions[i];
            w.Write(r.Name ?? "");
            w.Write(r.Page);
            w.Write(r.X); w.Write(r.Y); w.Write(r.W); w.Write(r.H);
            w.Write(r.OffX); w.Write(r.OffY); w.Write(r.OrigW); w.Write(r.OrigH);
            w.Write(r.BorderL); w.Write(r.BorderT); w.Write(r.BorderR); w.Write(r.BorderB);
            w.Write((byte)r.Kind);
            w.Write(r.Pad);
        }
        return ms.ToArray();
    }

    public static byte[] WriteFont(Font f, string fontAssetKey)
    {
        using var ms = new MemoryStream(4096);
        using var w = new BinaryWriter(ms);
        WriteHeader(w, nameof(Font));
        w.Write(f.Ascent);
        w.Write(f.Descent);
        w.Write(f.LineHeight);
        w.Write(f.KernScale);
        w.Write(f.SdfSize);
        w.Write(f.EmSize);
        w.Write(f.Glyphs.Length);
        for (int i = 0; i < f.Glyphs.Length; i++)
        {
            ref readonly var g = ref f.Glyphs[i];
            w.Write(g.Codepoint);
            w.Write(g.Advance);
            w.Write(g.XOff);
            w.Write(g.YOff);
            w.Write(g.W);
            w.Write(g.H);
            w.Write(g.InkL);
            w.Write(g.InkR);
            string sk = g.Sprite != null ? g.Sprite.Name : (g.W > 0 && g.H > 0 ? fontAssetKey + "#" + SpriteTable.GlyphName(g.Codepoint) : "");
            w.Write(sk ?? "");
        }
        w.Write(f.Kern?.Length ?? 0);
        if (f.Kern != null && f.Kern.Length > 0)
            w.Write(f.Kern);
        return ms.ToArray();
    }

    public static object Read(byte[] data, AssetDatabase assets, object into = null)
    {
        if (!ObjectBinary.IsBaked(data))
            return null;
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        if (r.ReadInt32() != ObjectBinary.Magic)
            return null;
        int ver = r.ReadInt32();
        if (ver != FormatVersion)
            return null;
        int nStr = r.ReadInt32();
        var strs = new string[nStr];
        for (int i = 0; i < nStr; i++)
        {
            int len = r.ReadUInt16();
            strs[i] = len > 0 ? Encoding.UTF8.GetString(r.ReadBytes(len)) : "";
        }
        int ti = r.ReadInt32();
        string typeName = ti >= 0 && ti < nStr ? strs[ti] : null;
        if (typeName == nameof(SpriteTable))
            return ReadSpriteTable(r, into as SpriteTable);
        if (typeName == nameof(Font))
            return ReadFont(r, assets, into as Font);
        return null;
    }

    static SpriteTable ReadSpriteTable(BinaryReader r, SpriteTable into)
    {
        var t = into ?? new SpriteTable();
        t.Pages.Clear();
        t.Regions.Clear();
        t.SinglePage = r.ReadBoolean();
        int np = r.ReadInt32();
        for (int i = 0; i < np; i++)
        {
            t.Pages.Add(new SpriteTable.Page
            {
                Artifact = r.ReadString(),
                Width = r.ReadInt32(),
                Height = r.ReadInt32(),
                PiecesX = r.ReadInt32(),
                PiecesY = r.ReadInt32()
            });
        }
        int nr = r.ReadInt32();
        for (int i = 0; i < nr; i++)
        {
            t.Regions.Add(new SpriteTable.Region
            {
                Name = r.ReadString(),
                Page = r.ReadInt32(),
                X = r.ReadInt32(), Y = r.ReadInt32(), W = r.ReadInt32(), H = r.ReadInt32(),
                OffX = r.ReadInt32(), OffY = r.ReadInt32(), OrigW = r.ReadInt32(), OrigH = r.ReadInt32(),
                BorderL = r.ReadInt32(), BorderT = r.ReadInt32(), BorderR = r.ReadInt32(), BorderB = r.ReadInt32(),
                Kind = (RegionKind)r.ReadByte(),
                Pad = r.ReadInt32()
            });
        }
        return t;
    }

    static Font ReadFont(BinaryReader r, AssetDatabase assets, Font into)
    {
        var f = into ?? new Font();
        f.Ascent = r.ReadSingle();
        f.Descent = r.ReadSingle();
        f.LineHeight = r.ReadSingle();
        f.KernScale = r.ReadSingle();
        f.SdfSize = r.ReadSingle();
        f.EmSize = r.ReadSingle();
        int ng = r.ReadInt32();
        var glyphs = new Font.Glyph[ng];
        for (int i = 0; i < ng; i++)
        {
            var g = new Font.Glyph
            {
                Codepoint = r.ReadInt32(),
                Advance = r.ReadSingle(),
                XOff = r.ReadSingle(),
                YOff = r.ReadSingle(),
                W = r.ReadSingle(),
                H = r.ReadSingle(),
                InkL = r.ReadSingle(),
                InkR = r.ReadSingle()
            };
            string sk = r.ReadString();
            if (!string.IsNullOrEmpty(sk) && assets != null)
                g.Sprite = assets.LoadSprite(sk);
            glyphs[i] = g;
        }
        f.Glyphs = glyphs;
        int kl = r.ReadInt32();
        f.Kern = kl > 0 ? r.ReadBytes(kl) : Array.Empty<byte>();
        return f;
    }

    static void WriteHeader(BinaryWriter w, string typeName)
    {
        w.Write(ObjectBinary.Magic);
        w.Write(FormatVersion);
        w.Write(1); // nStr
        var tb = Encoding.UTF8.GetBytes(typeName);
        w.Write((ushort)tb.Length);
        w.Write(tb);
        w.Write(0); // typeNameStr index
    }
}
