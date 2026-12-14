using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Digiplay.Build;

// Tek renkli UI ikonlarini (shared/icons/*.svg) bos TTF kabugu olmadan dogrudan
// tek bir MTSDF sprite atlasina (__icons.sprites + __icons.sheet.png) pisirir.
// Runtime'da LoadSprite("shared/icons/facebook.svg") -> RegionKind.Sdf -> MSDF shader + CSS color tint.
public static unsafe class IconAtlasBaker
{
    public const string AtlasKey = "__icons";
    const int SheetMaxSize = 1024;
    const int GlyphPad = 1;
    const int BakePad = 6;
    const float BakePixelDistScale = 21f;
    const double MsdfAngleThreshold = 3.0;
    const float DefaultSdfSize = 48f;

    public static bool IsIconSvg(string assetKey)
        => assetKey != null
        && assetKey.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
        && (assetKey.StartsWith("shared/icons/", StringComparison.OrdinalIgnoreCase)
            || assetKey.Contains("/icons/", StringComparison.OrdinalIgnoreCase));

    public static int BakeIfChanged(Dictionary<string, AssetInfo> assets, string artifactsDir, bool releaseMode)
    {
        var icons = new List<AssetInfo>();
        foreach (var kv in assets)
        {
            var a = kv.Value;
            if (a.Kind == AssetKind.Sprite && IsIconSvg(a.Key))
            {
                if (releaseMode && a.UsedBy.Count == 0) continue;
                icons.Add(a);
            }
        }
        if (icons.Count == 0)
            return 0;

        icons.Sort((x, y) => string.CompareOrdinal(x.Key, y.Key));
        string outBase = Path.Combine(artifactsDir, AtlasKey);
        string tablePath = outBase + ".sprites";
        string sheetPath = outBase + ".sheet.png";
        string stampPath = outBase + ".stamp";

        var stampSb = new StringBuilder();
        stampSb.Append("v3:");
        for (int i = 0; i < icons.Count; i++)
        {
            var fi = new FileInfo(icons[i].FullPath);
            stampSb.Append(icons[i].Key).Append('=').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append(';');
        }
        string curStamp = stampSb.ToString();
        if (File.Exists(tablePath) && File.Exists(sheetPath) && File.Exists(stampPath)
            && File.ReadAllText(stampPath) == curStamp)
            return 0;

        int maxDim = (int)(DefaultSdfSize * 3f) + BakePad * 4;
        var scratch = new byte[maxDim * maxDim * 4];
        var regions = new List<RegionSource>(icons.Count);
        float* g5 = stackalloc float[5];

        for (int i = 0; i < icons.Count; i++)
        {
            var icon = icons[i];
            byte[] svgBytes = File.ReadAllBytes(icon.FullPath);
            int ok;
            fixed (byte* ps = svgBytes)
            fixed (byte* pb = scratch)
                ok = Sokol.MsdfSvgGlyph(ps, svgBytes.Length, DefaultSdfSize, 1f, -1f, 0f, 0f,
                    BakePad, BakePixelDistScale, MsdfAngleThreshold, pb, scratch.Length, g5);

            int gw = (int)g5[3], gh = (int)g5[4];
            if (ok == 0 || gw <= 0 || gh <= 0)
            {
                Log.Warn("build", $"MSDF icon bake failed: '{icon.Key}'");
                continue;
            }
            var px = new byte[gw * gh * 4];
            Buffer.BlockCopy(scratch, 0, px, 0, px.Length);
            var reg = RegionSource.FromBuffer(icon.Key, RegionKind.Sdf, px, 4, gw, 0, 0, gw, gh);
            reg.Pad = GlyphPad;
            reg.Unit = 0;
            regions.Add(reg);
        }

        if (regions.Count == 0)
            return 0;

        var pages = RegionPacker.Pack(regions, SheetMaxSize, channels: 4, uiPieces: false, out string packErr);
        if (pages == null || pages.Count == 0)
            throw new InvalidOperationException("Failed to pack MSDF icon atlas: " + packErr);

        var p0 = pages[0];
        var table = new SpriteTable { SinglePage = true };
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
                OrigW = pl.Src.W, OrigH = pl.Src.H,
                Kind = RegionKind.Sdf,
                Pad = pl.Src.Pad
            });
        }

        File.WriteAllBytes(tablePath, AssetCodec.WriteSpriteTable(table));
        File.WriteAllBytes(sheetPath, PngWriter.Encode(p0.Pixels, p0.Width, p0.Height, flip: false));
        File.WriteAllText(stampPath, curStamp);
        Log.Info("build", $"Baked MSDF icon atlas ({regions.Count} icons, {p0.Width}x{p0.Height})");
        return regions.Count;
    }
}
