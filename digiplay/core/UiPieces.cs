using System;

namespace Digiplay;

// Bir atlastaki UI parça bölgesinin tanıtıcısı: doku + bölge orijini (px).
// Parça yerleşimi orijine GÖRELİ ve SABİT (UiPieces sabitleri) — kutu quad'ları
// hangi atlas bağlanırsa bağlansın aynı hesapla UV üretir.
public readonly struct UiAtlas
{
    public readonly Texture Tex;
    public readonly int X, Y; // bölge orijini (atlas px, satır 0 üstte)

    public UiAtlas(Texture tex, int x, int y)
    {
        Tex = tex;
        X = x;
        Y = y;
    }

    // Bölgeye göreli px dikdörtgeni -> normalize UV (CPU satır yönelimi; V takası çağıranda).
    public void Uv(int rx, int ry, int rw, int rh, out float u0, out float v0, out float u1, out float v1)
    {
        float iw = 1f / Tex.Width, ih = 1f / Tex.Height;
        u0 = (X + rx) * iw;
        v0 = (Y + ry) * ih;
        u1 = (X + rx + rw) * iw;
        v1 = (Y + ry + rh) * ih;
    }

    // Düz beyaz örnek noktası (parça ortası — bilinear komşu sızması olmaz).
    public void SolidUv(out float u, out float v)
    {
        u = (X + UiPieces.SolidX + UiPieces.SolidSize * 0.5f) / Tex.Width;
        v = (Y + UiPieces.SolidY + UiPieces.SolidSize * 0.5f) / Tex.Height;
    }
}

// Prosedürel SDF UI parçaları (eski motorun pişmiş FillTexture modelinin SDF hali):
// çeyrek disk köşe (kutu radius'u — fwidth AA ile her ölçekte keskin), geniş-spread
// gölge köşesi (USER.x smoothing ile değişken blur) ve düz beyaz kare. Parçalar
// HER atlas sayfasına ve her font sheet'ine (paketleyicinin yerleşik üreticisi) VE
// sayfasız kullanım için lazy fallback dokusuna AYNI fonksiyonla pişer — kutu +
// metin + ikon aynı doku/shader'ı paylaşır (tek draw). Sayfadaki orijin Texture
// .PiecesX/Y'de taşınır. Değer eşlemesi font SDF'iyle aynı: 0.5 = kenar.
public static unsafe class UiPieces
{
    // Bölgeye göreli parça yerleşimi (px). Aralarda 8px pad (bilinear sızma).
    public const int CornerX = 0, CornerY = 0, CornerSize = 128;
    public const float CornerRadius = 88f;   // px, disk merkezi parçanın (0,0)'ında
    public const float CornerSpread = 64f;   // 0..1 değer bandının px genişliği

    public const int ShadowX = 136, ShadowY = 0, ShadowSize = 128;
    public const float ShadowRadius = 64f;   // R+b haritalamasi 128'e sigsin (b<=r)
    public const float ShadowSpread = 128f;  // genis band: buyuk smoothing'e alan

    public const int SolidX = 272, SolidY = 0, SolidSize = 32;

    // Konusma balonu kuyrugu (Tail) SDF parcasi: 128x128, Fallback 512x128 icine sigar.
    public const int TailX = 312, TailY = 0, TailSize = 128;
    public const float TailMargin = 32f, TailWidth = 32f, TailHeight = 64f, TailSpread = 128f;

    public const int RegionW = 440, RegionH = 128;

    // Parça içeriği değişince artır: paketleyici hash'ine girer (tüm atlas/sheet'ler yeniden pişer).
    public const int BakeVersion = 2;

    // Parçaları R8 tampona pişirir (satır 0 üstte, tampon genişliği atlasW). Bake
    // tarafı (editör paketleyici) ve runtime fallback aynı fonksiyonu kullanır.
    public static void BakeRegion(byte[] atlas, int atlasW, int ox, int oy)
    {
        int atlasH = atlas.Length / atlasW;
        BakeDisc(atlas, atlasW, atlasH, ox + CornerX, oy + CornerY, CornerSize, CornerRadius, CornerSpread);
        BakeDisc(atlas, atlasW, atlasH, ox + ShadowX, oy + ShadowY, ShadowSize, ShadowRadius, ShadowSpread);
        for (int y = 0; y < SolidSize; y++)
            for (int x = 0; x < SolidSize; x++)
                atlas[(oy + SolidY + y) * atlasW + ox + SolidX + x] = 255;
        BakeTail(atlas, atlasW, atlasH, ox + TailX, oy + TailY);
    }

    // Parca disina SDF devami (apron): koordinat 0 / size sinirlarinda bilinear
    // komsu pad'in sifirlarini karistirip kutu quad dikislerini gorunur yapiyordu.
    const int Apron = 4;

    // Çeyrek disk SDF: merkez parçanın (0,0) pikseli, 0.5 = kenar (piksel merkezi örneklenir).
    // Apron disk formülünün doğal devamı (kare simetri) — sınırda bilinear birebir doğru.
    static void BakeDisc(byte[] atlas, int atlasW, int atlasH, int px, int py, int size, float radius, float spread)
    {
        for (int y = -Apron; y < size + Apron; y++)
        {
            int ay = py + y;
            if (ay < 0 || ay >= atlasH)
                continue;
            int row = ay * atlasW;
            for (int x = -Apron; x < size + Apron; x++)
            {
                int ax = px + x;
                if (ax < 0 || ax >= atlasW)
                    continue;
                float d = MathF.Sqrt((x + 0.5f) * (x + 0.5f) + (y + 0.5f) * (y + 0.5f));
                float v = Math.Clamp(0.5f + (radius - d) / spread, 0f, 1f);
                atlas[row + ax] = (byte)(v * 255f + 0.5f);
            }
        }
    }

    // Kuyruk (Tail) SDF parcasi: ust isin + icbukey yay + sol isin (core.upm UIPieces.BakeTail paritesi).
    // 0.5 = kenar, icerisi pozitif, egim 1/TailSpread per texel.
    static void BakeTail(byte[] atlas, int atlasW, int atlasH, int px, int py)
    {
        float T = TailWidth, H = TailHeight, M = TailMargin;
        float rc = (T * T + H * H) / (2f * T);
        float cx = T - rc, cy = H;
        float kx = rc - T;
        for (int y = -Apron; y < TailSize + Apron; y++)
        {
            int ay = py + y;
            if (ay < 0 || ay >= atlasH)
                continue;
            int row = ay * atlasW;
            for (int x = -Apron; x < TailSize + Apron; x++)
            {
                int ax = px + x;
                if (ax < 0 || ax >= atlasW)
                    continue;
                float lx = x + 0.5f - M, ly = y + 0.5f - M;
                float dTop = lx >= 0f ? MathF.Abs(ly) : MathF.Sqrt(lx * lx + ly * ly);
                float dLeft = ly >= H ? MathF.Abs(lx - T) : MathF.Sqrt((lx - T) * (lx - T) + (ly - H) * (ly - H));
                float vx = lx - cx, vy = ly - cy, len = MathF.Sqrt(vx * vx + vy * vy);
                bool onArc = vy <= 0f && vx > 0f && -vy * kx <= H * vx;
                float d = MathF.Min(dTop, dLeft);
                if (onArc) d = MathF.Min(d, MathF.Abs(len - rc));
                bool inside = ly >= 0f && (lx >= T || (ly <= H && lx >= cx && len >= rc));
                float v = Math.Clamp(0.5f + (inside ? d : -d) / TailSpread, 0f, 1f);
                atlas[row + ax] = (byte)(v * 255f + 0.5f);
            }
        }
    }

    // Sayfasız kutular için paylaşılan doku (lazy; içerik atlas bölgesiyle birebir).
    static Texture _fallbackTex;

    // Varsayılan UI fontu: ilk yüklenen font otomatik atanır (elle de set edilebilir).
    // Font'suz LayoutBox parçaları bu fontun sayfasından örneklenir — sahnedeki
    // metinli kutularla texview aynı kalır, hepsi tek instanced draw'a merge olur.
    public static Font DefaultFont;

    public static UiAtlas Fallback
    {
        get
        {
            if (_fallbackTex == null)
            {
                // RGBA: tum sayfalarla ayni format/shader (SDF degeri dort kanala kopyali -> median == a).
                const int w = 512, h = 128;
                byte[] r8 = new byte[w * h];
                BakeRegion(r8, w, 0, 0);
                byte[] rgba = new byte[w * h * 4];
                for (int i = 0; i < r8.Length; i++)
                    rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = rgba[i * 4 + 3] = r8[i];
                _fallbackTex = Texture.FromRgba(w, h, rgba);
                _fallbackTex.Name = "ui#pieces";
                _fallbackTex.Persistent = true;
                _fallbackTex.PiecesX = 0;
                _fallbackTex.PiecesY = 0;
            }
            return new UiAtlas(_fallbackTex, 0, 0);
        }
    }

    // Ortak UI shader'i: USER.x = smoothing (0 = fwidth keskin), USER.y =
    // kenar merkezi (0 = 0.5; ISARET = mesafe kaynagi, asagi bak), USER.z > 0 = ic
    // kenar bandi (border RINGI icin; alpha dista 0 - kenarda 1 - USER.z'de tekrar 0;
    // USER.x > 0 ile birlikte: dis kenar fwidth KESKIN, ic band smoothing'li = IC GOLGE),
    // USER.w > 0 = ham rampa (alpha = d dogrudan; radyal gradient), USER.w < 0 =
    // DOKULU gecis (duz sprite: SAMPLE * color — ayni sayfadaki ikon kutu/metinle
    // tek draw'a girer).
    // Keskin yol (USER.x == 0) TMP_SDF ile ayni: kenar etrafinda TAM 1 ekran px
    // LINEER rampa (saturate((d-c)/fwidth + 0.5)). Eski smoothstep(c∓fwidth) 2 px
    // genislik + S-egrisi veriyordu -> metin yumusak/bulanik gorunuyordu.
    // Acik smoothing (golge blur) smoothstep'te kalir — orada yumusaklik amac.
    //
    // TEK VARYANT, sayfalar hep RGBA8 (MTSDF font + duz sprite + UiPieces): d = median(r,g,b) (keskin kose),
    // USER.y < 0 ise d = .a (gercek SDF; golge/kontur gibi kenardan uzak okumalar — msdf median'i kenardan
    // uzakta guvenilir degildir). Kenar merkezi |USER.y|. Tek kanal SDF iceren bolgeler (UiPieces) dort kanala
    // kopyali -> median == a, her iki okuma da dogru. Metin yayicilari golge/konturda -c yazar.
    public const string Fragment =
        "VEC4 fs_main(VEC2 uv, VEC4 color) {\n" +
        "  if (USER.w < 0.0) return SAMPLE(tex, uv) * color;\n" +
        "  VEC4 t = SAMPLE(tex, uv);\n" +
        "  FLOAT d = USER.y < 0.0 ? t.a : max(min(t.r, t.g), min(max(t.r, t.g), t.b));\n" +
        "  if (USER.w > 0.0) return VEC4(color.rgb, d * color.a);\n" +
        "  FLOAT c = USER.y != 0.0 ? abs(USER.y) : 0.5;\n" +
        "  FLOAT a;\n" +
        "  if (USER.x > 0.0) {\n" +
        "    FLOAT s = USER.x;\n" +
        "    if (USER.z > 0.0) {\n" +
        "      FLOAT w = max(FWIDTH(d), 1e-5);\n" +
        "      a = SATURATE((d - c) / w + 0.5) * (1.0 - smoothstep(USER.z - s, USER.z + s, d));\n" +
        "    } else a = smoothstep(c - s, c + s, d);\n" +
        "  } else {\n" +
        "    FLOAT w = max(FWIDTH(d), 1e-5);\n" +
        "    a = SATURATE((d - c) / w + 0.5);\n" +
        "    if (USER.z > 0.0) a *= 1.0 - SATURATE((d - USER.z) / w + 0.5);\n" +
        "  }\n" +
        "  return VEC4(color.rgb, a * color.a);\n}"; // duz renk; premultiply wrapper'da

    // Dokulu gecis modunun USER degeri (LayoutBox sprite yolu).
    public static readonly Vec4 TexturedUser = new(0f, 0f, 0f, -1f);

    static Shader _shader;
    public static Shader UiShader => _shader ??= Shader.CreateEffect(Fragment);

    static Material _material;

    // Fallback dokulu paylasilan materyal (LayoutBox kullanir; blend = kanon default).
    public static Material SharedMaterial => _material ??= new Material
    {
        MainTexture = Fallback.Tex,
        Shader = UiShader,
        SortMode = SortMode.Transparent,
    };

    static Material _textured;

    // Dokulu kutu materyali: doku VE shader cizim aninda sayfaya gore atanir
    // (paylasilan materyal deseni — TexView DrawMesh aninda yakalanir).
    public static Material TexturedMaterial => _textured ??= new Material
    {
        MainTexture = Fallback.Tex,
        Shader = UiShader,
        SortMode = SortMode.Transparent,
    };

    // ShadowOuterOnly varyanti: temel UiShader'a DOKUNMAZ, normal kutulara 0 maliyet.
    // Yalniz shadowOuterOnly=true olan kutunun golge quad'larinda kullanilir: mevcut
    // LOCALUV (kutu merkezine gore px, y-up) ve FXP (hw, hh, pack(rTL,rTR), pack(rBL,rBR))
    // kanallariyla kutunun kendi rounded-rect'ini golgeden cikarir (ekstra attribute YOK).
    public const string ShadowCutFragment =
        "VEC4 fs_main(VEC2 uv, VEC4 color) {\n" +
        "  VEC4 t = SAMPLE(tex, uv);\n" +
        "  FLOAT d = t.a;\n" +
        "  FLOAT c = USER.y != 0.0 ? abs(USER.y) : 0.5;\n" +
        "  FLOAT a;\n" +
        "  if (USER.x > 0.0) {\n" +
        "    a = smoothstep(c - USER.x, c + USER.x, d);\n" +
        "  } else {\n" +
        "    FLOAT w = max(FWIDTH(d), 1e-5);\n" +
        "    a = SATURATE((d - c) / w + 0.5);\n" +
        "  }\n" +
        "  FLOAT rPair = LOCALUV.y > 0.0 ? FXP.z : FXP.w;\n" +
        "  FLOAT rHi = floor(rPair / 4096.0);\n" +
        "  FLOAT rLo = rPair - rHi * 4096.0;\n" +
        "  FLOAT r = (LOCALUV.x < 0.0 ? rHi : rLo) * 0.25;\n" +
        "  VEC2 q = abs(LOCALUV) - FXP.xy + r;\n" +
        "  FLOAT dist = min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;\n" +
        "  FLOAT cov = SATURATE(0.5 - dist / max(FWIDTH(dist), 1e-5));\n" +
        "  return VEC4(color.rgb, a * (1.0 - cov) * color.a);\n" +
        "}";

    static Shader _shadowCutShader;
    public static Shader ShadowCutShader => _shadowCutShader ??= Shader.CreateEffect(ShadowCutFragment);

    static Material _shadowCutMaterial;
    internal static Material ShadowCutMaterialFor(Texture tex)
    {
        var m = _shadowCutMaterial ??= new Material
        {
            MainTexture = Fallback.Tex,
            Shader = ShadowCutShader,
            SortMode = SortMode.Transparent,
        };
        m.MainTexture = tex;
        return m;
    }

    // Iki kose yaricapini 0.25px hassasiyetle tek float32'ye (24-bit mantissa) kayipsiz paketler (0..1023.75 px).
    internal static float PackRadiusPair(float rLeft, float rRight)
    {
        float hi = MathF.Min(MathF.Round(MathF.Max(rLeft, 0f) * 4f), 4095f);
        float lo = MathF.Min(MathF.Round(MathF.Max(rRight, 0f) * 4f), 4095f);
        return hi * 4096f + lo;
    }

    // Image Fill rounded-rect kirpma varyanti: tek doku (2. sampler YOK), sifir branch,
    // ~8 ALU. LOCALUV = ic kutu merkezine gore px (y-up), FXP = (hw, hh, pack(TL,TR), pack(BL,BR)).
    public const string ImageClipFragment =
        "VEC4 fs_main(VEC2 uv, VEC4 color) {\n" +
        "  VEC4 c = SAMPLE(tex, uv) * color;\n" +
        "  FLOAT rPair = LOCALUV.y > 0.0 ? FXP.z : FXP.w;\n" +
        "  FLOAT rHi = floor(rPair / 4096.0);\n" +
        "  FLOAT rLo = rPair - rHi * 4096.0;\n" +
        "  FLOAT r = (LOCALUV.x < 0.0 ? rHi : rLo) * 0.25;\n" +
        "  VEC2 q = abs(LOCALUV) - FXP.xy + r;\n" +
        "  FLOAT dist = min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;\n" +
        "  FLOAT cov = SATURATE(0.5 - dist / max(FWIDTH(dist), 1e-5));\n" +
        "  return VEC4(c.rgb, c.a * cov);\n" +
        "}";

    static Shader _imageClipShader;
    public static Shader ImageClipShader => _imageClipShader ??= Shader.CreateEffect(ImageClipFragment);

    static Material _imageClipMaterial;
    internal static Material ImageClipMaterialFor(Texture tex)
    {
        var m = _imageClipMaterial ??= new Material
        {
            MainTexture = Fallback.Tex,
            Shader = ImageClipShader,
            SortMode = SortMode.Transparent,
        };
        m.MainTexture = tex;
        return m;
    }
}
