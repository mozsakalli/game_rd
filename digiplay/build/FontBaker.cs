using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Digiplay.Build;

// TTF/OTF -> prebaked MTSDF Font + SpriteTable + PNG sheet (digiplay_native.dll msdfgen ile).
// Mevcut FontImporter.cs bake sabitleriyle birebir (BakePad=6, PixelDistScale=21, Angle=3.0).
public static unsafe class FontBaker
{
    const int SheetMaxSize = 2048;
    const int GlyphPad = 1;
    const int BakePad = 6;
    const float BakePixelDistScale = 21f;
    const double MsdfAngleThreshold = 3.0;

    public const string DefaultCharset = "32-126,160-383"; // ASCII + Latin-1 + Turkce

    public sealed class Result
    {
        public byte[] FontBytes;
        public byte[] TableBytes;
        public byte[] SheetPng;
        public int SheetWidth;
        public int SheetHeight;
        public int GlyphCount;
    }

    public static Result Bake(string ttfPath, string assetKey, float sdfSize = 32f, string charset = DefaultCharset, IEnumerable<int> extraCodepoints = null)
    {
        if (!File.Exists(ttfPath))
            throw new FileNotFoundException("Font file not found", ttfPath);

        sdfSize = Math.Clamp(sdfSize, 8f, 128f);
        var codepoints = ParseCharset(charset, extraCodepoints);
        byte[] ttf = File.ReadAllBytes(ttfPath);

        IntPtr font, msdf;
        fixed (byte* p = ttf)
        {
            font = Sokol.SdfFontOpen(p, ttf.Length);
            msdf = font != IntPtr.Zero ? Sokol.MsdfFontOpen(p, ttf.Length) : IntPtr.Zero;
        }
        if (font == IntPtr.Zero || msdf == IntPtr.Zero)
        {
            if (font != IntPtr.Zero) Sokol.SdfFontClose(font);
            throw new InvalidOperationException("Failed to open font for MTSDF baking: " + ttfPath);
        }

        try
        {
            float* m5 = stackalloc float[5];
            Sokol.SdfFontMetrics(font, sdfSize, m5);

            int maxDim = (int)(sdfSize * 3f) + BakePad * 4;
            var scratch = new byte[maxDim * maxDim * 4];
            var glyphs = new List<Font.Glyph>(codepoints.Count);
            var regions = new List<RegionSource>(codepoints.Count);
            var bakedCps = new List<int>(codepoints.Count);
            float* g5 = stackalloc float[5];

            void BakeList(List<int> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    int cp = list[i];
                    if (cp != ' ' && !Sokol.MsdfFontHasGlyph(msdf, cp))
                        continue;

                    int ok;
                    fixed (byte* sb = scratch)
                        ok = Sokol.MsdfFontGlyph(msdf, cp, sdfSize, BakePad, BakePixelDistScale, MsdfAngleThreshold, sb, scratch.Length, g5);

                    if (ok == 0 && cp != ' ')
                        continue;

                    float adv = g5[0], xoff = g5[1], yoff = g5[2];
                    int gw = (int)g5[3], gh = (int)g5[4];
                    if (cp == ' ' && adv <= 0f)
                    {
                        fixed (byte* sb = scratch)
                            Sokol.SdfFontGlyph(font, ' ', sdfSize, sb, scratch.Length, g5);
                        adv = g5[0];
                        gw = gh = 0;
                    }

                    float inkL = 0f, inkR = 0f;
                    if (gw > 0 && gh > 0)
                    {
                        var px = new byte[gw * gh * 4];
                        Buffer.BlockCopy(scratch, 0, px, 0, px.Length);
                        MeasureInk(px, gw, gh, xoff, out inkL, out inkR);

                        string gKey = assetKey + "#" + SpriteTable.GlyphName(cp);
                        var reg = RegionSource.FromBuffer(gKey, RegionKind.Sdf, px, 4, gw, 0, 0, gw, gh);
                        reg.Pad = GlyphPad;
                        reg.Unit = 0; // tum glyph'ler tek sayfada
                        regions.Add(reg);
                    }

                    bakedCps.Add(cp);
                    glyphs.Add(new Font.Glyph
                    {
                        Codepoint = cp,
                        Advance = adv,
                        XOff = xoff,
                        YOff = yoff,
                        W = gw,
                        H = gh,
                        InkL = inkL,
                        InkR = inkR
                    });
                }
            }

            BakeList(codepoints);

            // Ikon/sembol fontlari (Digitoy-Icon.ttf gibi) Latin araliginda glif icermez; PUA + sembol araliklarini tara.
            if (regions.Count == 0)
            {
                var extra = new List<int>(256);
                for (int cp = 0xE000; cp <= 0xF8FF; cp++)
                    if (Sokol.MsdfFontHasGlyph(msdf, cp)) extra.Add(cp);
                for (int cp = 0x2000; cp <= 0x2BFF; cp++)
                    if (Sokol.MsdfFontHasGlyph(msdf, cp)) extra.Add(cp);
                BakeList(extra);
            }

            // Kerning tablosu
            int n = bakedCps.Count;
            var kernShorts = new short[n * n];
            var cpArr = bakedCps.ToArray();
            fixed (int* pCp = cpArr)
            fixed (short* pK = kernShorts)
                Sokol.SdfFontKernTable(font, pCp, n, pK);

            var kernBytes = new byte[kernShorts.Length * 2];
            Buffer.BlockCopy(kernShorts, 0, kernBytes, 0, kernBytes.Length);

            var pages = RegionPacker.Pack(regions, SheetMaxSize, channels: 4, uiPieces: true, out string packErr);
            if (pages == null || pages.Count == 0)
                throw new InvalidOperationException("Failed to pack font sheet: " + (packErr ?? ttfPath));

            var table = new SpriteTable { SinglePage = true };
            var p0 = pages[0];
            table.Pages.Add(new SpriteTable.Page
            {
                Artifact = "sheet",
                Width = p0.Width,
                Height = p0.Height,
                PiecesX = p0.PiecesX,
                PiecesY = p0.PiecesY
            });
            for (int i = 0; i < p0.Placed.Count; i++)
            {
                var pl = p0.Placed[i];
                table.Regions.Add(new SpriteTable.Region
                {
                    Name = pl.Src.Name,
                    Page = 0,
                    X = pl.X, Y = pl.Y, W = pl.Src.W, H = pl.Src.H,
                    OffX = pl.Src.OffX, OffY = pl.Src.OffY, OrigW = pl.Src.OrigW, OrigH = pl.Src.OrigH,
                    BorderL = pl.Src.BorderL, BorderT = pl.Src.BorderT, BorderR = pl.Src.BorderR, BorderB = pl.Src.BorderB,
                    Kind = pl.Src.Kind,
                    Pad = pl.Src.Pad
                });
            }

            int unitsPerEm = ReadUnitsPerEm(ttf);
            var fontObj = new Font
            {
                Ascent = m5[0],
                Descent = m5[1],
                LineHeight = m5[2],
                KernScale = m5[3],
                SdfSize = m5[4],
                EmSize = unitsPerEm > 0 ? unitsPerEm * m5[3] : 0f,
                Glyphs = glyphs.ToArray(),
                Kern = kernBytes
            };

            return new Result
            {
                FontBytes = AssetCodec.WriteFont(fontObj, assetKey),
                TableBytes = AssetCodec.WriteSpriteTable(table),
                SheetPng = pages[0].EncodePng(),
                SheetWidth = pages[0].Width,
                SheetHeight = pages[0].Height,
                GlyphCount = glyphs.Count
            };
        }
        finally
        {
            Sokol.MsdfFontClose(msdf);
            Sokol.SdfFontClose(font);
        }
    }

    // 'head' tablosundan unitsPerEm (FontImporter.cs ile birebir).
    static int ReadUnitsPerEm(byte[] ttf)
    {
        static uint U32(byte[] b, int o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        static ushort U16(byte[] b, int o) => (ushort)(b[o] << 8 | b[o + 1]);
        if (ttf.Length < 12) return 0;
        int off = 0;
        if (U32(ttf, 0) == 0x74746366)
        {
            off = (int)U32(ttf, 12);
            if (off < 0 || off + 12 > ttf.Length) return 0;
        }
        int numTables = U16(ttf, off + 4);
        for (int i = 0; i < numTables; i++)
        {
            int rec = off + 12 + i * 16;
            if (rec + 16 > ttf.Length) return 0;
            if (U32(ttf, rec) != 0x68656164) continue;
            int tab = (int)U32(ttf, rec + 8);
            return tab >= 0 && tab + 20 <= ttf.Length ? U16(ttf, tab + 18) : 0;
        }
        return 0;
    }

    static void MeasureInk(byte[] rgba, int w, int h, float xoff, out float inkL, out float inkR)
    {
        int minX = w, maxX = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (rgba[row + x * 4 + 3] >= 128)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                }
            }
        }
        if (maxX < minX) { inkL = inkR = 0f; return; }
        inkL = xoff + minX;
        inkR = xoff + maxX + 1;
    }

    public static List<int> ParseCharset(string spec, IEnumerable<int> extraCodepoints = null)
    {
        var set = new SortedSet<int> { ' ', '?' };
        if (extraCodepoints != null)
            foreach (int cp in extraCodepoints)
                if (cp >= 32) set.Add(cp);
        if (string.IsNullOrWhiteSpace(spec))
            return new List<int>(set);

        var parts = spec.Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            int dash = p.IndexOf('-', 1);
            if (dash > 0 && TryCp(p.Substring(0, dash), out int a) && TryCp(p.Substring(dash + 1), out int b))
            {
                if (a > b) (a, b) = (b, a);
                for (int cp = a; cp <= b; cp++) set.Add(cp);
            }
            else if (TryCp(p, out int single))
            {
                set.Add(single);
            }
            else
            {
                foreach (var rune in p.EnumerateRunes())
                    set.Add(rune.Value);
            }
        }
        return new List<int>(set);
    }

    static bool TryCp(string s, out int cp)
    {
        s = s.Trim();
        if (s.StartsWith("U+", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp);
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out cp);
    }
}
