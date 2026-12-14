using System;

namespace Digiplay;

// Sprite URETEN asset sozlesmesi (marker): bu [Asset] sinifinin importer'i "sprites"
// SpriteTable artifact'i + sayfa piksel artifact'leri yayar (Font glyph'leri, PSD katmanlari,
// ileride Spine). AtlasGroup uyeleri bu tiple referanslanir; atlas builder somut tipi bilmez,
// yalniz tabloyu okur. Alan tipi arayuz oldugundan referans polimorfiktir (somut tip yoldan
// cozulur, bkz. AssetDatabase.LoadAsset). Tek Sprite da kendini ureten onemsiz kaynaktir
// (png dosyasi, "x.psb#id" katmani) — AtlasGroup.sources tek listedir.
public interface ISpriteSource { }

// TEK bolge primitifi: motor genelinde "cizilebilir doku bolgesi" hep budur
// (tekil png, atlas uyesi, ileride glyph). Renderer'lar Texture degil Sprite
// referanslar — atlas uyeligi bir DETAY olur: builder ayni instance'in icini
// yerinde gunceller (Page/X/Y), canli referanslar kirilmaz, frame'de lookup yok.
public sealed class Sprite : IAsset, ISpriteSource
{
    public string Name { get; internal set; }

    // Piksellerin yasadigi doku: tekil png'nin kendisi ya da atlas sayfasi.
    public Texture Page { get; private set; }

    // Sayfadaki kirpilmis bolge (piksel). W==0 = "tum sayfa" modu: bolge/boyut
    // Page'den okunur (async yuklemede pikseller inmeden boyut bilinmez).
    public int X { get; private set; }
    public int Y { get; private set; }
    public int W { get; private set; }
    public int H { get; private set; }
    public int OffX { get; private set; }   // trim ofseti (soldaki/ustteki bosluk)
    public int OffY { get; private set; }
    public int OrigW { get; private set; }  // mantiksal (kirpilmamis) boyut
    public int OrigH { get; private set; }
    public bool Rotated { get; private set; } // rezerve: v1 packer dondurmez

    // 9-slice kenarlari (MANTIKSAL doku pikseli; left/top/right/bottom). Resmin OZELLIGI (Unity Sprite.border):
    // import ayarindan gelir (.meta border -> standalone "border" artifact'i / atlas Region), kullanim basina
    // kopya yok. Stretch modundaki LayoutBox HasBorder ise 3x3 grid cizer. Hicbir renderer bunu yazmaz.
    public int BorderL { get; private set; }
    public int BorderT { get; private set; }
    public int BorderR { get; private set; }
    public int BorderB { get; private set; }
    public bool HasBorder => BorderL > 0 || BorderT > 0 || BorderR > 0 || BorderB > 0;
    public RegionKind Kind { get; private set; }

    public bool IsRegion => W > 0;

    // Normalize UV (sayfa uzayinda, satir 0 = depolama ilk satiri): bind aninda bir kez hesaplanir,
    // yayicilar frame'de bolme yapmaz. Tum-sayfa modu 0..1.
    public float U0 { get; private set; }
    public float V0 { get; private set; }
    public float U1 { get; private set; } = 1f;
    public float V1 { get; private set; } = 1f;

    // Her (yeniden) baglanista artar: sprite'a dayali quad cache'leri (metin) tazelenir.
    public int BindVersion { get; private set; }

    // Mantiksal boyut; tum-sayfa modunda Page boyutu (yukleme bitmeden 0 olabilir).
    public int LogicalWidth => IsRegion ? OrigW : Page?.Width ?? 0;
    public int LogicalHeight => IsRegion ? OrigH : Page?.Height ?? 0;

    // Koddan uretim (test/tooling): tum dokuyu kaplayan sprite.
    public static Sprite FromTexture(Texture t, string name = null)
        => new() { Name = name ?? t?.Name, Page = t };

    // Atlas build/loader: ayni instance yerinde yeniden baglanir (motor-ici +
    // editor InternalsVisibleTo; oyun kodu sprite mutasyonuna kapali).
    internal void BindRegion(Texture page, int x, int y, int w, int h,
        int offX, int offY, int origW, int origH, int bl = 0, int bt = 0, int br = 0, int bb = 0,
        RegionKind kind = RegionKind.Color, int pageW = 0, int pageH = 0)
    {
        Page = page;
        X = x; Y = y; W = w; H = h;
        OffX = offX; OffY = offY;
        OrigW = origW; OrigH = origH;
        Rotated = false;
        BorderL = bl; BorderT = bt; BorderR = br; BorderB = bb;
        Kind = kind;
        int pw = pageW > 0 ? pageW : (page?.Width ?? 0);
        int ph = pageH > 0 ? pageH : (page?.Height ?? 0);
        float iw = pw > 0 ? 1f / pw : 0f;
        float ih = ph > 0 ? 1f / ph : 0f;
        U0 = x * iw; V0 = y * ih;
        U1 = (x + w) * iw; V1 = (y + h) * ih;
        BindVersion++;
    }

    // Atlas uyeligi dusunce kaynak dokuya geri doner (tum-sayfa modu). Border kaynak png'nin kendi
    // degeriyle (standalone artifact) yeniden kurulur; cagiran SetBorder ile yazar.
    internal void BindFull(Texture page)
    {
        Page = page;
        X = Y = W = H = 0;
        OffX = OffY = 0;
        OrigW = OrigH = 0;
        Rotated = false;
        BorderL = BorderT = BorderR = BorderB = 0;
        U0 = V0 = 0f;
        U1 = V1 = 1f;
        BindVersion++;
    }

    // Standalone png'nin border'i (artifact'ten) / editor canli tazeleme. Degismediyse sessiz.
    internal void SetBorder(int l, int t, int r, int b)
    {
        if (BorderL == l && BorderT == t && BorderR == r && BorderB == b)
            return;
        BorderL = l; BorderT = t; BorderR = r; BorderB = b;
        BindVersion++;
    }
}
