using System;
using System.Collections.Generic;

namespace Digiplay;

public enum LayoutMode { None = 0, Horizontal = 1, Vertical = 2 }
public enum LayoutAlign { Start = 0, Center = 1, End = 2 }
// Cocugun capraz eksende KENDI hizasi (CSS align-self): Auto = parent'in alignChildren'i;
// Stretch = capraz boyut parent'in capraz alanini doldurur (margin dusulur, min/max clamp).
public enum LayoutAlignSelf { Auto = 0, Start = 1, Center = 2, End = 3, Stretch = 4 }
// Ana eksende cocuk GRUBUNUN dagilimi (CSS justify-content). Yalniz grow'lu
// cocuk yokken anlamli: grow varsa kalan alan zaten cocuklara dagitilir.
// SpaceBetween = ilk/son kenara yapisik, kalan esit aralara; SpaceAround = her
// cocugun iki yaninda esit pay (kenarlarda yarim); SpaceEvenly = tum araliklar esit.
public enum LayoutJustify { Start = 0, Center = 1, End = 2, SpaceBetween = 3, SpaceAround = 4, SpaceEvenly = 5 }

// Eksen basina tasma davranisi (CSS overflow benzeri; Grow = mevcut varsayilan):
// Grow    = icerik kutuyu buyutur (preferred = max(authored, icerik)).
// Visible = kutu authored boyutta kalir, tasan icerik CIZILIR (CSS visible).
// Hidden  = kutu authored boyutta kalir, tasan icerik KIRPILIR (CSS hidden).
// Wrap    = flex-wrap: layout ANA ekseninde sigmayan cocuk sonraki satira/kolona
//           gecer; ana eksen authored boyutta kalir, capraz eksen (Grow ise)
//           satir toplamina buyur. Capraz eksende veya layout=None'da anlamsiz
//           (Visible gibi davranir). Kelime-kutusu richtext'in yerlesim temeli.
// Scroll   = Hidden + icerik ofseti (scrollOffset): cocuklar ana/capraz eksende kaydirilir,
//           kutu authored boyutta; jest/atalet ScrollView component'inde. Icerik olcusu
//           (ScrollMax) arrange'da hesaplanir; penceredeki cocuklar dis kalirsa cizilmez/tiklanmaz.
public enum OverflowMode { Grow = 0, Visible = 1, Hidden = 2, Wrap = 3, Scroll = 4 }

// Kutu arkaplan sprite'inin yerlesimi (CSS object-fit / background-repeat):
// Stretch = kutuya gerilir (9-slice yalniz bu modda), Contain = oran korunur, kutuya
// sigacak sekilde kuculur ve ortalanir, Cover = oran korunur, kutuyu doldurur, tasan
// kisim uv'den kirpilir, Tile = mantiksal boyutunda sol-ustten doser (CPU grid,
// TileCap'i asarsa karo buyutulur — shader/doku tekrar modu gerekmez, atlas uyesi olur).
public enum SpriteFit { Stretch = 0, Contain = 1, Cover = 2, Tile = 3 }
public enum SpriteFillMethod { None = 0, Horizontal = 1, Vertical = 2 }
public enum ImageFillMode { Stretch = 0, Cover = 1, Contain = 2, Custom = 3, Tile = 4 }
public enum TailCorner { None = 0, TopLeft = 1, TopRight = 2, BottomRight = 3, BottomLeft = 4 }
public enum ShineEdge { Top = 0, Bottom = 1 }
public enum LightHeightUnit { Px = 0, Fraction = 1 }

public unsafe partial class LayoutBox : Node
{
    // --- serilesen veri (backing alanlar; degisim property'lerden kirletir) ---
    [SerializeField, Category("Size & Anchor")] bool fitScreen;
    [SerializeField, Category("Size & Anchor")] float width, height; // point-anchor: boyut; stretch: delta
    [SerializeField, Category("Size & Anchor")] Vec2 pivot = new(0.5f, 0.5f);
    [SerializeField, Category("Size & Anchor")] Vec2 anchorMin = new(0.5f, 0.5f);
    [SerializeField, Category("Size & Anchor")] Vec2 anchorMax = new(0.5f, 0.5f);
    [SerializeField, Category("Size & Anchor")] Vec2 anchoredPos;           // pivot'un anchor noktasina gore ofseti
    [SerializeField, Category("Size & Anchor")] float grow;           // >0: parent grubun kalan alanindan agirlikli pay
    // >0: ana eksende tasma varsa agirlikli kucul (CSS flex-shrink; basis = preferred). Tek tur
    // dagitim (min'e takilan cocugun artigi yeniden dagitilmaz — bilincli yaklasim). grow'lu
    // cocuk shrink'e girmez (zaten leftover'dan pay alir). Wrap'te yok sayilir.
    [SerializeField, Category("Size & Anchor")] float shrink;
    // Dis bosluk (CSS margin; left, top, right, bottom). Flex'te ana eksen toplamina ve capraz
    // hizaya girer; stretch anchor'da kenarlardan dusulur; nokta anchor'da yok sayilir (absolute).
    [SerializeField, Category("Size & Anchor"), Labels("L", "T", "R", "B")] Vec4 margin;
    // Boyut sinirlari (0 = yok): olcum ve arrange'daki HER boyut yazimi tek clamp'ten gecer.
    [SerializeField, Category("Size & Anchor")] float minWidth, maxWidth, minHeight, maxHeight;
    [SerializeField, Category("Size & Anchor")] LayoutAlignSelf alignSelf;    // capraz eksende kendi hizam (Auto = parent'inki)
    [SerializeField, Category("Size & Anchor")] bool ignoreLayout;            // grup beni dizmesin (anchor'la yerlesirim)
    [SerializeField, Category("Children")] LayoutMode layout;            // cocuk dizme modu
    [SerializeField, Category("Children")] float spacing;
    [SerializeField, Category("Children"), Labels("L", "T", "R", "B")] Vec4 padding; // left, top, right, bottom
    [SerializeField, Category("Children")] LayoutAlign alignChildren = LayoutAlign.Start;
    [SerializeField, Category("Children")] LayoutJustify justifyChildren = LayoutJustify.Start;
    [SerializeField, Category("Children")] bool reverse;
    [SerializeField, Category("Children")] OverflowMode overflowX;   // Grow degilse icerik bu ekseni buyutmez
    [SerializeField, Category("Children")] OverflowMode overflowY;
    // Scroll ekseninde icerik kaydirmasi (pozitif = icerik yukari/sola kayar; CSS scrollLeft/Top).
    // Doc'taki deger = baslangic; runtime ScrollView yazar. Degisim boyutu etkilemez ->
    // MarkDirty degil, yalniz ArrangeChildren (alt agac FinishChild ile atlanir).
    [SerializeField, Category("Children")] Vec2 scrollOffset;

    // --- stil (StyleBox) ---
    [SerializeField, Category("Fill")] Gradient fill = new(Color.Transparent);
    [SerializeField, Category("Fill"), Labels("L", "T", "R", "B")] Vec4 border; // left, top, right, bottom
    [SerializeField, Category("Fill")] Gradient borderFill = new(Color.Transparent);
    [SerializeField, Category("Fill"), Labels("TL", "TR", "BR", "BL")] Vec4 radius; // top-left, top-right, bottom-right, bottom-left

    // --- doku (opsiyonel arkaplan resmi; sprite.HasBorder ise Stretch'te 9-slice — kenar resmin import ayari) ---
    [SerializeField, Category("Fill")] Sprite sprite;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] SpriteFit spriteFit;
    // Sprite'i yatay/dikey aynala (scale -1 yerine; layout/cocuklar etkilenmez). Mantiksal uzayda ayna:
    // trim kutusu ve 9-slice kenarlari da yer degistirir, uv ters hesaplanir.
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] bool spriteFlipX;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] bool spriteFlipY;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] bool spriteFillCenter = true;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] SpriteFillMethod spriteFillMethod;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] float spriteFillAmount = 1f;
    [SerializeField, Category("Fill"), ShowIf(nameof(sprite))] bool spriteFillFromEnd;

    // --- gorsel dolgu (Image Fill: CSS background-image — border/radius/shadow/shine/light ile birlesir) ---
    [SerializeField, Category("Fill")] Sprite fillImage;
    [SerializeField, Category("Fill"), ShowIf(nameof(fillImage))] ImageFillMode fillImageMode = ImageFillMode.Cover;
    [SerializeField, Category("Fill"), ShowIf(nameof(fillImage))] Color fillImageTint = Color.White;
    [SerializeField, Category("Fill"), ShowIf(nameof(fillImage))] Vec2 fillImageSize;
    [SerializeField, Category("Fill"), ShowIf(nameof(fillImage))] Vec2 fillImagePosition;
    [SerializeField, Category("Fill"), ShowIf(nameof(fillImage))] Vec2 fillImageOffset;

    float padLeft { get => padding.x; set => padding.x = value; }
    float padTop { get => padding.y; set => padding.y = value; }
    float padRight { get => padding.z; set => padding.z = value; }
    float padBottom { get => padding.w; set => padding.w = value; }
    float borderLeft { get => border.x; set => border.x = value; }
    float borderTop { get => border.y; set => border.y = value; }
    float borderRight { get => border.z; set => border.z = value; }
    float borderBottom { get => border.w; set => border.w = value; }
    float radiusTL { get => radius.x; set => radius.x = value; }
    float radiusTR { get => radius.y; set => radius.y = value; }
    float radiusBR { get => radius.z; set => radius.z = value; }
    float radiusBL { get => radius.w; set => radius.w = value; }

    // --- golge (alpha > 0 ise kutunun altina yumusak kopya cizilir) ---
    [SerializeField, Category("Shadow")] Color shadowColor = Color.Transparent;
    [SerializeField, Category("Shadow")] Vec2 shadowOffset = new(0, 4);
    [SerializeField, Category("Shadow")] float shadowBlur = 8f;   // falloff yari genisligi (dunya px)
    [SerializeField, Category("Shadow")] float shadowGrow;        // kutuyu her yonde genislet (spread)
    [SerializeField, Category("Shadow")] bool shadowOuterOnly;    // true: kutunun kendi rounded-rect'i golgeden cikarilir

    // --- ic golge (alpha > 0 ise dolgu ustune, border altina kenardan iceri sonen band) ---
    [SerializeField, Category("Shadow")] Color innerShadowColor = Color.Transparent;
    [SerializeField, Category("Shadow")] float innerShadowBlur = 8f;  // bandin derinligi (dunya px)
    [SerializeField, Category("Shadow")] Vec2 innerShadowOffset;      // y-down px; (0,0) = simetrik

    // --- isik/gloss (alpha > 0 ise ust-ortaya asili yumusak radyal parlama; EmitRadial, +4 quad) ---
    [SerializeField, Category("Shadow")] Color lightColor = Color.Transparent;
    [SerializeField, Category("Shadow")] float lightWidth = 0.9f;        // kutu genisligi orani
    [SerializeField, Category("Shadow")] float lightHeight = 24f;        // Px modunda dunya px, Fraction modunda kutu yuksekligi orani
    [SerializeField, Category("Shadow")] LightHeightUnit lightHeightUnit = LightHeightUnit.Px;
    [SerializeField, Category("Shadow")] Vec2 lightOffset = new(0, 2);   // x: merkezden kayma, y: ust kenardan asagi

    // --- parlama bandi / shine (ust veya alt kenardan iceri sonen, koselere kirpilmis bant) ---
    [SerializeField, Category("Shadow")] Color shineColor = Color.Transparent;
    [SerializeField, Category("Shadow")] ShineEdge shineEdge = ShineEdge.Top;
    [SerializeField, Category("Shadow")] float shineHeight = 0.5f;       // kutu yuksekligi orani (0..1)
    [SerializeField, Category("Shadow")] float shineEndAlpha;            // bandin ic ucundaki alfa carpani (0..1)

    // --- geometri / sekil (Shear = yatay egim, Taper = trapez, Tail = konusma balonu kuyrugu) ---
    [SerializeField, Category("Fill")] float shear;                      // derece; + = ust kenar saga yatar
    [SerializeField, Category("Fill")] Vec2 taper;                       // x = ust daralma (0..0.95), y = alt daralma
    [SerializeField, Category("Fill")] TailCorner tail;                  // konusma balonu kuyrugu kosesi
    [SerializeField, Category("Fill")] float tailSize = 16f;             // kuyruk yuksekligi (px)

    // --- bagimsiz border FX (Node.Effects/FxParams govdeye, bunlar yalniz border halkasina gider) ---
    List<PixelEffect> _borderEffects;
    public List<PixelEffect> BorderEffects => _borderEffects ??= new();
    public Vec4 BorderFxParams;

    // --- cozulmus durum (Yoga dogrudan bu inline struct'lar uzerinde kosar; 0 heap alloc) ---
    internal FlexStyle _flex = FlexStyle.Default;
    internal FlexLayoutState _fl = FlexLayoutState.CreateDefault();
    float _rw, _rh;
    float _placedX, _placedY;   // layout'un son yazdigi lokal pozisyon
    bool _hasPlaced;            // false = pozisyon authored (bagimsiz kutu)
    internal bool _dirty = true;
    internal bool _queued;
    // Son cozumde beni dizen ebeveyn kutu (ResolveTop/ApplyFlexChildren yazar). Cizim
    // yolu (klip zinciri) her frame GetComponent ile ata aramak yerine bunu izler;
    // reparent/overflow degisimi relayout tetikledigi icin hep guncel.
    LayoutBox _parentBox;

    // --- stil geometri durumu ---
    // Cizim sirasi icin ozel bir sey YOK: Scene.Render hiyerarsi DFS'iyle submit eder,
    // ayni katmanda parent < cocuk kendiliginden; katman = Renderer._effectiveOrder.

    // --- public API (property'ler _flex'e yazar ve kirletir) ---
    public bool FitScreen { get => fitScreen; set { if (fitScreen != value) { fitScreen = value; MarkDirty(); } } }
    public override float Width { get => width; set { width = value; _flex.Width = value > 0f ? FlexValue.Px(value) : FlexValue.Auto; MarkDirty(); } }
    public override float Height { get => height; set { height = value; _flex.Height = value > 0f ? FlexValue.Px(value) : FlexValue.Auto; MarkDirty(); } }
    public FlexValue WidthVal { get => _flex.Width; set { if (_flex.Width != value) { _flex.Width = value; width = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue HeightVal { get => _flex.Height; set { if (_flex.Height != value) { _flex.Height = value; height = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue BasisVal { get => _flex.Basis; set { if (_flex.Basis != value) { _flex.Basis = value; MarkDirty(); } } }
    public Vec2 Pivot { get => pivot; set { if (pivot.x != value.x || pivot.y != value.y) { pivot = value; MarkDirty(); } } }
    public Vec2 AnchorMin { get => anchorMin; set { if (anchorMin.x != value.x || anchorMin.y != value.y) { anchorMin = value; MarkDirty(); } } }
    public Vec2 AnchorMax { get => anchorMax; set { if (anchorMax.x != value.x || anchorMax.y != value.y) { anchorMax = value; MarkDirty(); } } }
    public Vec2 AnchoredPos { get => anchoredPos; set { if (anchoredPos.x != value.x || anchoredPos.y != value.y) { anchoredPos = value; MarkDirty(); } } }
    public float Grow { get => _flex.Grow; set { if (_flex.Grow != value) { grow = value; _flex.Grow = value; MarkDirty(); } } }
    public float Shrink { get => _flex.Shrink; set { if (_flex.Shrink != value) { shrink = value; _flex.Shrink = value; MarkDirty(); } } }
    public Vec4 Margin
    {
        get => margin;
        set
        {
            margin = value;
            _flex.Margin.Left = FlexValue.Px(value.x);
            _flex.Margin.Top = FlexValue.Px(value.y);
            _flex.Margin.Right = FlexValue.Px(value.z);
            _flex.Margin.Bottom = FlexValue.Px(value.w);
            MarkDirty();
        }
    }
    public float MarginLeft { get => margin.x; set { margin.x = value; _flex.Margin.Left = FlexValue.Px(value); MarkDirty(); } }
    public float MarginTop { get => margin.y; set { margin.y = value; _flex.Margin.Top = FlexValue.Px(value); MarkDirty(); } }
    public float MarginRight { get => margin.z; set { margin.z = value; _flex.Margin.Right = FlexValue.Px(value); MarkDirty(); } }
    public float MarginBottom { get => margin.w; set { margin.w = value; _flex.Margin.Bottom = FlexValue.Px(value); MarkDirty(); } }
    public float MarginAll { get => margin.x; set => Margin = new Vec4(value, value, value, value); }
    public FlexValue MarginLeftVal { get => _flex.Margin.Left; set { if (_flex.Margin.Left != value) { _flex.Margin.Left = value; margin.x = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue MarginTopVal { get => _flex.Margin.Top; set { if (_flex.Margin.Top != value) { _flex.Margin.Top = value; margin.y = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue MarginRightVal { get => _flex.Margin.Right; set { if (_flex.Margin.Right != value) { _flex.Margin.Right = value; margin.z = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue MarginBottomVal { get => _flex.Margin.Bottom; set { if (_flex.Margin.Bottom != value) { _flex.Margin.Bottom = value; margin.w = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public float MinWidth { get => minWidth; set { minWidth = value; _flex.MinWidth = value > 0f ? FlexValue.Px(value) : FlexValue.Undefined; MarkDirty(); } }
    public float MaxWidth { get => maxWidth; set { maxWidth = value; _flex.MaxWidth = value > 0f ? FlexValue.Px(value) : FlexValue.Undefined; MarkDirty(); } }
    public float MinHeight { get => minHeight; set { minHeight = value; _flex.MinHeight = value > 0f ? FlexValue.Px(value) : FlexValue.Undefined; MarkDirty(); } }
    public float MaxHeight { get => maxHeight; set { maxHeight = value; _flex.MaxHeight = value > 0f ? FlexValue.Px(value) : FlexValue.Undefined; MarkDirty(); } }
    public FlexValue MinWidthVal { get => _flex.MinWidth; set { if (_flex.MinWidth != value) { _flex.MinWidth = value; MarkDirty(); } } }
    public FlexValue MaxWidthVal { get => _flex.MaxWidth; set { if (_flex.MaxWidth != value) { _flex.MaxWidth = value; MarkDirty(); } } }
    public FlexValue MinHeightVal { get => _flex.MinHeight; set { if (_flex.MinHeight != value) { _flex.MinHeight = value; MarkDirty(); } } }
    public FlexValue MaxHeightVal { get => _flex.MaxHeight; set { if (_flex.MaxHeight != value) { _flex.MaxHeight = value; MarkDirty(); } } }
    public LayoutAlignSelf AlignSelf
    {
        get => alignSelf;
        set
        {
            alignSelf = value;
            _flex.AlignSelf = value switch
            {
                LayoutAlignSelf.Start => FlexAlign.FlexStart,
                LayoutAlignSelf.Center => FlexAlign.Center,
                LayoutAlignSelf.End => FlexAlign.FlexEnd,
                LayoutAlignSelf.Stretch => FlexAlign.Stretch,
                _ => FlexAlign.Auto,
            };
            MarkDirty();
        }
    }
    public FlexAlign AlignSelfVal { get => _flex.AlignSelf; set { if (_flex.AlignSelf != value) { _flex.AlignSelf = value; MarkDirty(); } } }
    public FlexAlign AlignItems { get => _flex.AlignItems; set { if (_flex.AlignItems != value) { _flex.AlignItems = value; MarkDirty(); } } }
    public FlexAlign AlignContent { get => _flex.AlignContent; set { if (_flex.AlignContent != value) { _flex.AlignContent = value; MarkDirty(); } } }
    public FlexJustify JustifyContent { get => _flex.JustifyContent; set { if (_flex.JustifyContent != value) { _flex.JustifyContent = value; MarkDirty(); } } }
    public FlexDirection FlexDir { get => _flex.Direction; set { if (_flex.Direction != value) { _flex.Direction = value; MarkDirty(); } } }
    public FlexWrap FlexWrap { get => _flex.Wrap; set { if (_flex.Wrap != value) { _flex.Wrap = value; MarkDirty(); } } }
    public FlexPosition PositionType { get => _flex.PositionType; set { if (_flex.PositionType != value) { _flex.PositionType = value; MarkDirty(); } } }
    public FlexBoxSizing BoxSizing { get => _flex.BoxSizing; set { if (_flex.BoxSizing != value) { _flex.BoxSizing = value; MarkDirty(); } } }
    public FlexValue InsetLeft { get => _flex.Position.Left; set { if (_flex.Position.Left != value) { _flex.Position.Left = value; MarkDirty(); } } }
    public FlexValue InsetTop { get => _flex.Position.Top; set { if (_flex.Position.Top != value) { _flex.Position.Top = value; MarkDirty(); } } }
    public FlexValue InsetRight { get => _flex.Position.Right; set { if (_flex.Position.Right != value) { _flex.Position.Right = value; MarkDirty(); } } }
    public FlexValue InsetBottom { get => _flex.Position.Bottom; set { if (_flex.Position.Bottom != value) { _flex.Position.Bottom = value; MarkDirty(); } } }
    public float RowGap { get => _flex.RowGap; set { if (_flex.RowGap != value) { _flex.RowGap = value; MarkDirty(); } } }
    public float ColumnGap { get => _flex.ColumnGap; set { if (_flex.ColumnGap != value) { _flex.ColumnGap = value; MarkDirty(); } } }
    public float AspectRatio { get => _flex.AspectRatio; set { if (!(_flex.AspectRatio == value || (float.IsNaN(_flex.AspectRatio) && float.IsNaN(value)))) { _flex.AspectRatio = value; MarkDirty(); } } }
    public int Order { get => _flex.Order; set { if (_flex.Order != value) { _flex.Order = value; ParentBox()?.MarkDirty(); MarkDirty(); } } }
    public FlexValue TranslateX { get => _flex.TranslateX; set { if (_flex.TranslateX != value) { _flex.TranslateX = value; MarkDirty(); } } }
    public FlexValue TranslateY { get => _flex.TranslateY; set { if (_flex.TranslateY != value) { _flex.TranslateY = value; MarkDirty(); } } }
    public bool IgnoreLayout { get => ignoreLayout; set { if (ignoreLayout != value) { ignoreLayout = value; ParentBox()?.MarkDirty(); MarkDirty(); } } }
    public override bool Visible
    {
        get => base.Visible;
        set
        {
            if (base.Visible == value)
                return;
            base.Visible = value;
            if (!ignoreLayout)
            {
                // Gizli cocuk onceki sweep'te atlandigi icin _dirty=true kalmis olabilir -> parent'i acikca kirlet.
                _dirty = true;
                _fl.ComputedFlexBasis = float.NaN;
                ParentBox()?.MarkDirty();
                QueueSweep();
            }
            else if (value) { _dirty = true; QueueSweep(); }
        }
    }
    void SyncFlexDirection()
    {
        _flex.Direction = layout == LayoutMode.Vertical
            ? (reverse ? FlexDirection.ColumnReverse : FlexDirection.Column)
            : (reverse ? FlexDirection.RowReverse : FlexDirection.Row);
    }
    public LayoutMode Layout { get => layout; set { if (layout != value) { layout = value; SyncFlexDirection(); MarkDirty(); } } }
    public float Spacing { get => spacing; set { spacing = value; _flex.RowGap = value; _flex.ColumnGap = value; MarkDirty(); } }
    public Vec4 Padding
    {
        get => padding;
        set
        {
            padding = value;
            _flex.Padding.Left = FlexValue.Px(value.x);
            _flex.Padding.Top = FlexValue.Px(value.y);
            _flex.Padding.Right = FlexValue.Px(value.z);
            _flex.Padding.Bottom = FlexValue.Px(value.w);
            MarkDirty();
        }
    }
    public float PadLeft { get => padLeft; set { padLeft = value; _flex.Padding.Left = FlexValue.Px(value); MarkDirty(); } }
    public float PadTop { get => padTop; set { padTop = value; _flex.Padding.Top = FlexValue.Px(value); MarkDirty(); } }
    public float PadRight { get => padRight; set { padRight = value; _flex.Padding.Right = FlexValue.Px(value); MarkDirty(); } }
    public float PadBottom { get => padBottom; set { padBottom = value; _flex.Padding.Bottom = FlexValue.Px(value); MarkDirty(); } }
    public FlexValue PadLeftVal { get => _flex.Padding.Left; set { if (_flex.Padding.Left != value) { _flex.Padding.Left = value; padLeft = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue PadTopVal { get => _flex.Padding.Top; set { if (_flex.Padding.Top != value) { _flex.Padding.Top = value; padTop = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue PadRightVal { get => _flex.Padding.Right; set { if (_flex.Padding.Right != value) { _flex.Padding.Right = value; padRight = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public FlexValue PadBottomVal { get => _flex.Padding.Bottom; set { if (_flex.Padding.Bottom != value) { _flex.Padding.Bottom = value; padBottom = value.Unit == FlexUnit.Point ? value.Value : 0f; MarkDirty(); } } }
    public LayoutAlign AlignChildren
    {
        get => alignChildren;
        set
        {
            alignChildren = value;
            _flex.AlignItems = value switch
            {
                LayoutAlign.Center => FlexAlign.Center,
                LayoutAlign.End => FlexAlign.FlexEnd,
                _ => FlexAlign.FlexStart,
            };
            MarkDirty();
        }
    }
    public LayoutJustify JustifyChildren
    {
        get => justifyChildren;
        set
        {
            justifyChildren = value;
            _flex.JustifyContent = value switch
            {
                LayoutJustify.Center => FlexJustify.Center,
                LayoutJustify.End => FlexJustify.FlexEnd,
                LayoutJustify.SpaceBetween => FlexJustify.SpaceBetween,
                LayoutJustify.SpaceAround => FlexJustify.SpaceAround,
                LayoutJustify.SpaceEvenly => FlexJustify.SpaceEvenly,
                _ => FlexJustify.FlexStart,
            };
            MarkDirty();
        }
    }
    public bool Reverse { get => reverse; set { if (reverse != value) { reverse = value; SyncFlexDirection(); MarkDirty(); } } }
    public OverflowMode OverflowX { get => overflowX; set { if (overflowX != value) { overflowX = value; if (value == OverflowMode.Wrap) _flex.Wrap = FlexWrap.Wrap; MarkDirty(); } } }
    public OverflowMode OverflowY { get => overflowY; set { if (overflowY != value) { overflowY = value; if (value == OverflowMode.Wrap) _flex.Wrap = FlexWrap.Wrap; MarkDirty(); } } }
    public OverflowMode Overflow { get => overflowX; set { OverflowX = value; OverflowY = value; } }

    // --- scroll ---
    public bool ScrollsX => overflowX == OverflowMode.Scroll;
    public bool ScrollsY => overflowY == OverflowMode.Scroll;
    // Icerik - gorunur alan (>= 0); arrange'da yazilir. Ofsetin dogal araligi [0, ScrollMax].
    public Vec2 ScrollMax { get { ResolveIfDirty(); return _scrollMax; } }
    Vec2 _scrollMax;

    // Clamp'siz yazim (overscroll/yay ScrollView'de). Boyut degismez: Yoga tekrar kosmaz,
    // yalniz cocuklarin pozisyonuna yeni ofset yazilir.
    public Vec2 ScrollOffset
    {
        get => scrollOffset;
        set
        {
            if (scrollOffset.x == value.x && scrollOffset.y == value.y)
                return;
            scrollOffset = value;
            if (!_dirty && Stage != null && !_destroyed)
                ApplyScrollPositions();
        }
    }

    // Border layout'u (CSS border-box) etkiler -> degisimde MarkDirty; diger stil alanlari kirletmez.
    public Gradient Fill { get => fill; set => fill = value; }
    public Vec4 Border { get => border; set { if (border.x != value.x || border.y != value.y || border.z != value.z || border.w != value.w) { border = value; MarkDirty(); } } }
    public float BorderLeft { get => borderLeft; set { if (borderLeft != value) { borderLeft = value; MarkDirty(); } } }
    public float BorderTop { get => borderTop; set { if (borderTop != value) { borderTop = value; MarkDirty(); } } }
    public float BorderRight { get => borderRight; set { if (borderRight != value) { borderRight = value; MarkDirty(); } } }
    public float BorderBottom { get => borderBottom; set { if (borderBottom != value) { borderBottom = value; MarkDirty(); } } }
    public float BorderWidth { get => borderLeft; set => Border = new Vec4(value, value, value, value); }
    public Gradient BorderFill { get => borderFill; set => borderFill = value; }
    public Vec4 Radius { get => radius; set => radius = value; }
    public float RadiusTL { get => radiusTL; set => radiusTL = value; }
    public float RadiusTR { get => radiusTR; set => radiusTR = value; }
    public float RadiusBR { get => radiusBR; set => radiusBR = value; }
    public float RadiusBL { get => radiusBL; set => radiusBL = value; }
    public float CornerRadius { get => radiusTL; set { radiusTL = radiusTR = radiusBR = radiusBL = value; } }

    public Sprite Sprite { get => sprite; set { if (!ReferenceEquals(sprite, value)) { sprite = value; MarkDirty(); } } }
    public SpriteFit SpriteFit { get => spriteFit; set => spriteFit = value; }
    public bool SpriteFlipX { get => spriteFlipX; set => spriteFlipX = value; }
    public bool SpriteFlipY { get => spriteFlipY; set => spriteFlipY = value; }
    public bool SpriteFillCenter { get => spriteFillCenter; set => spriteFillCenter = value; }
    public SpriteFillMethod SpriteFillMethod { get => spriteFillMethod; set => spriteFillMethod = value; }
    public float SpriteFillAmount { get => spriteFillAmount; set => spriteFillAmount = Math.Clamp(value, 0f, 1f); }
    public bool SpriteFillFromEnd { get => spriteFillFromEnd; set => spriteFillFromEnd = value; }

    public Sprite FillImage { get => fillImage; set => fillImage = value; }
    public ImageFillMode FillImageMode { get => fillImageMode; set => fillImageMode = value; }
    public Color FillImageTint { get => fillImageTint; set => fillImageTint = value; }
    public Vec2 FillImageSize { get => fillImageSize; set => fillImageSize = value; }
    public Vec2 FillImagePosition { get => fillImagePosition; set => fillImagePosition = value; }
    public Vec2 FillImageOffset { get => fillImageOffset; set => fillImageOffset = value; }

    public Color ShadowColor { get => shadowColor; set => shadowColor = value; }
    public Vec2 ShadowOffset { get => shadowOffset; set => shadowOffset = value; }
    public float ShadowBlur { get => shadowBlur; set => shadowBlur = value; }
    public float ShadowGrow { get => shadowGrow; set => shadowGrow = value; }
    public bool ShadowOuterOnly { get => shadowOuterOnly; set => shadowOuterOnly = value; }

    public Color InnerShadowColor { get => innerShadowColor; set => innerShadowColor = value; }
    public float InnerShadowBlur { get => innerShadowBlur; set => innerShadowBlur = value; }
    public Vec2 InnerShadowOffset { get => innerShadowOffset; set => innerShadowOffset = value; }

    public Color LightColor { get => lightColor; set => lightColor = value; }
    public float LightWidth { get => lightWidth; set => lightWidth = value; }
    public float LightHeight { get => lightHeight; set => lightHeight = value; }
    public LightHeightUnit LightHeightUnit { get => lightHeightUnit; set => lightHeightUnit = value; }
    public Vec2 LightOffset { get => lightOffset; set => lightOffset = value; }

    public Color ShineColor { get => shineColor; set => shineColor = value; }
    public ShineEdge ShineEdge { get => shineEdge; set => shineEdge = value; }
    public float ShineHeight { get => shineHeight; set => shineHeight = value; }
    public float ShineEndAlpha { get => shineEndAlpha; set => shineEndAlpha = value; }

    public float Shear { get => shear; set => shear = value; }
    public Vec2 Taper { get => taper; set => taper = value; }
    public TailCorner Tail { get => tail; set => tail = value; }
    public float TailSize { get => tailSize; set => tailSize = value; }

    // Cozulmus rect: okumak COZER (lazy pull) — ilk frame dahil hep guncel.
    public float RectWidth { get { ResolveIfDirty(); return _rw; } }
    public float RectHeight { get { ResolveIfDirty(); return _rh; } }

    // Kutunun dunya-uzayi merkezi (2D; rotation/scale dahil).
    public Vec2 WorldCenter
    {
        get
        {
            ResolveIfDirty();
            float lx = (0.5f - pivot.x) * _rw, ly = (0.5f - pivot.y) * _rh;
            ref var m = ref GetWorldMatrix();
            return new Vec2(
                m.m[0] * lx + m.m[4] * ly + m.m[12],
                m.m[1] * lx + m.m[5] * ly + m.m[13]);
        }
    }

    // Rect pivot'a gore kayiktir: lokal merkez = pivot ofseti.
    public override bool GetLocalBounds(out Vec2 center, out Vec2 halfSize)
    {
        ResolveIfDirty();
        center = new Vec2((0.5f - pivot.x) * _rw, (0.5f - pivot.y) * _rh);
        halfSize = new Vec2(_rw * 0.5f, _rh * 0.5f);
        return true;
    }

    // Pick: rect vurusu + ata Hidden/Scroll klibi (kirpilan parca tiklanmaz: cizim = tiklama).
    // Klip yalniz vurusta hesaplanir (down aninda, zincir yuruyusu).
    public override bool HitTest(in Ray ray, out float distance, out Vec3 point)
    {
        if (!base.HitTest(in ray, out distance, out point))
            return false;
        ref var wm = ref GetWorldMatrix();
        ComputeClip(in wm);
        if (!_hasClip)
            return true;
        if (!Mat4.Inverse(ref wm, out var inv))
            return true;
        var lp = Mat4.TransformPoint(ref inv, point);
        return lp.x >= _clX0 && lp.x <= _clX1 && lp.y >= _clY0 && lp.y <= _clY1;
    }

    public override void OnEnter()
    {
        HookFonts();
        MarkDirty();
        ApplyStyle();
    }

    public override void OnExit()
    {
        UnhookFonts();
        ParentBox()?.MarkDirty();
    }

    public override void OnValidate()
    {
        ResolveFont();
        MarkDirty();
        ValidateStyle();
    }

    // Kirlet + zinciri yukari kirlet (autosize etkisi) + sweep kuyruguna gir.
    // INVARIANT: dirty kutu => tum ata kutulari dirty (cozum hep zincir tepesinden).
    public void MarkDirty()
    {
        var b = this;
        while (b != null)
        {
            b._fl.ComputedFlexBasis = float.NaN;
            if (b._dirty)
            {
                // Zincir zaten yukari dogru kirli olsa da flex-basis'i temizle.
                b = b.ParentBox();
                continue;
            }
            b._dirty = true;
            b = b.ParentBox();
        }
        QueueSweep();
    }

    internal void QueueSweep()
    {
        if (_queued)
            return;
        var s = Stage;
        if (s == null)
            return;
        _queued = true;
        s.Layout.Queue(this);
    }

    protected internal override void OnParentChanged() => MarkDirty();
    protected internal override void OnChildrenChanged() => MarkDirty();

    // Dogrudan ebeveyn dugumdeki aktif kutu (katilik kurali: atlama yok).
    internal LayoutBox ParentBox()
        => Parent is LayoutBox b && b.Visible && !b._destroyed ? b : null;

    Camera FitCamera()
    {
        var s = Stage;
        if (s == null) return null;
#if !DE_AOT
        if (s.SeparateOverlayCamera)
            for (var n = Parent; n != null; n = n.Parent)
                if (ReferenceEquals(n, s.HostOverlay)) return s.OverlayCamera;
#endif
        return s.Camera;
    }

    // fitScreen / kok %100 kaynagi: Stage kamerasinin gorus rect'i.
    bool FitRect(out float x, out float y, out float w, out float h)
    {
        var s = Stage;
        var cam = FitCamera();
        if (s == null || cam == null) { x = y = w = h = 0; return false; }
        if (!cam.GetWorldRect(out x, out y, out w, out h))
        { x = 0; y = 0; w = s.ViewportWidth; h = s.ViewportHeight; }
        return true;
    }

    bool WantsViewportW()
    {
        if (fitScreen) return true;
        if (ParentBox() != null) return false;
        if (_flex.Width.Unit == FlexUnit.Percent || alignSelf == LayoutAlignSelf.Stretch) return true;
        return this is UiView && FirstChild is LayoutBox fc &&
               (fc._flex.Width.Unit == FlexUnit.Percent || fc.alignSelf == LayoutAlignSelf.Stretch);
    }

    bool WantsViewportH()
    {
        if (fitScreen) return true;
        if (ParentBox() != null) return false;
        if (_flex.Height.Unit == FlexUnit.Percent || _flex.Grow > 0f) return true;
        return this is UiView && FirstChild is LayoutBox fc &&
               (fc._flex.Height.Unit == FlexUnit.Percent || fc._flex.Grow > 0f);
    }

    internal bool TracksViewport => WantsViewportW() || WantsViewportH();

    // Son uygulanan kamera rect surumu — ekran boyutu degismedikce tek int kiyasi (~1ns, 0 alloc).
    int _fitCamVersion = -1;
    float _fitX, _fitY;
    int _lastSpriteW, _lastSpriteH;

    public void ResolveIfDirty()
    {
        if (TracksViewport)
        {
            var cam = FitCamera();
            if (cam != null && cam.RectVersion != _fitCamVersion)
                _dirty = true;
        }
        if (!_dirty)
        {
            // Temiz kutu, kirli atanin altinda olabilir (ata buyuyunce stretch
            // cocuk da degisir): son cozumun ebeveyn zincirinde kirli ata ara.
            LayoutBox dirtyTop = null;
            for (var p = _parentBox; p != null && p.Visible && !p._destroyed; p = p._parentBox)
                if (p._dirty)
                    dirtyTop = p;
            dirtyTop?.ResolveTop();
            return;
        }
        var top = this;
        for (var p = ParentBox(); p != null; p = p.ParentBox())
            if (p._dirty)
                top = p;
        top.ResolveTop();
    }

    // Zincir tepesi: Yoga cozucusunu kokten kosturur, sonucu alt agaca yazar.
    void ResolveTop()
    {
        var parent = ParentBox();
        _parentBox = parent;
        bool vw = WantsViewportW();
        bool vh = WantsViewportH();
        float availW = float.NaN, availH = float.NaN;
        float fx = 0f, fy = 0f;
        bool hasFit = false;

        if (vw || vh)
        {
            var cam = FitCamera();
            if (cam != null) _fitCamVersion = cam.RectVersion;
            if (FitRect(out fx, out fy, out float fw, out float fh))
            {
                hasFit = true;
                _fitX = fx;
                _fitY = fy;
                if (vw) availW = fw;
                if (vh) availH = fh;
            }
        }

        if (!hasFit && parent != null)
        {
            PlaceInParent(parent);
            FlexSolver.CalculateLayout(this, _rw, _rh);
            ApplyFlexChildren();
            return;
        }

        FlexSolver.CalculateLayout(this, availW, availH);
        _rw = float.IsNaN(_fl.DimWidth) ? 0f : _fl.DimWidth;
        _rh = float.IsNaN(_fl.DimHeight) ? 0f : _fl.DimHeight;
        _dirty = false;

        if (hasFit && (fitScreen || (vw && vh)))
            SetPos(fx + pivot.x * _rw, fy + pivot.y * _rh);
        else if (!hasFit)
            _hasPlaced = false;

        ApplyFlexChildren();
    }

    static float ResolveTranslate(FlexValue v, float selfSize) => v.Unit switch
    {
        FlexUnit.Point => v.Value,
        FlexUnit.Percent => v.Value * 0.01f * selfSize,
        _ => 0f,
    };

    // Yoga cozumunun urettigi rect ve pozisyonlari alt agaca uygular (0 alloc).
    void ApplyFlexChildren()
    {
        float offX = ScrollsX ? scrollOffset.x : 0f;
        float offY = ScrollsY ? scrollOffset.y : 0f;
        float tlx = -pivot.x * _rw - offX;
        float tly = -pivot.y * _rh - offY;

        for (var t = FirstChild; t != null; t = t.NextSibling)
        {
            var b = BoxOf(t);
            if (b == null)
                continue;
            b._parentBox = this;
            if (b.ignoreLayout)
            {
                // Eski anchor tabanli dekor/arkaplan kutusu: Yoga disi, anchor'la yerlesir.
                b.PlaceInParent(this);
                FlexSolver.CalculateLayout(b, b._rw, b._rh);
                b._dirty = false;
                b.ApplyFlexChildren();
                continue;
            }
            b._rw = float.IsNaN(b._fl.DimWidth) ? 0f : b._fl.DimWidth;
            b._rh = float.IsNaN(b._fl.DimHeight) ? 0f : b._fl.DimHeight;
            b._dirty = false;
            float tx = ResolveTranslate(b._flex.TranslateX, b._rw);
            float ty = ResolveTranslate(b._flex.TranslateY, b._rh);
            b.SetPos(tlx + b._fl.PosLeft + b.pivot.x * b._rw + tx, tly + b._fl.PosTop + b.pivot.y * b._rh + ty);
            b.ApplyFlexChildren();
        }

        if (ScrollsX || ScrollsY)
            MeasureScrollContent(offX, offY);
    }

    // ScrollOffset degisince Yoga'yi yeniden kosturmadan yalniz cocuk pozisyonlarini kaydirir.
    void ApplyScrollPositions()
    {
        float offX = ScrollsX ? scrollOffset.x : 0f;
        float offY = ScrollsY ? scrollOffset.y : 0f;
        float tlx = -pivot.x * _rw - offX;
        float tly = -pivot.y * _rh - offY;

        for (var t = FirstChild; t != null; t = t.NextSibling)
        {
            var b = BoxOf(t);
            if (b == null || b.ignoreLayout)
                continue;
            float tx = ResolveTranslate(b._flex.TranslateX, b._rw);
            float ty = ResolveTranslate(b._flex.TranslateY, b._rh);
            b.SetPos(tlx + b._fl.PosLeft + b.pivot.x * b._rw + tx, tly + b._fl.PosTop + b.pivot.y * b._rh + ty);
        }
        MeasureScrollContent(offX, offY);
    }

    // min/max (0 = yok) — yalniz legacy IgnoreLayout anchor yerlesimi icin.
    float ClampW(float w) => maxWidth > 0 && w > maxWidth ? maxWidth : (w < minWidth ? minWidth : w);
    float ClampH(float h) => maxHeight > 0 && h > maxHeight ? maxHeight : (h < minHeight ? minHeight : h);

    // Anchor yerlesimi (yalniz IgnoreLayout = true olan eski dekor kutulari icin).
    void PlaceInParent(LayoutBox parent)
    {
        float pw = parent._rw, ph = parent._rh;
        float tlx = -parent.pivot.x * pw, tly = -parent.pivot.y * ph;

        float w, x;
        if (anchorMin.x == anchorMax.x)
        {
            w = ClampW(width > 0f ? width : (sprite != null && sprite.LogicalWidth > 1 ? sprite.LogicalWidth : 0f));
            x = tlx + anchorMin.x * pw + anchoredPos.x;
        }
        else
        {
            w = ClampW((anchorMax.x - anchorMin.x) * pw + width - margin.x - margin.z);
            x = tlx + anchorMin.x * pw + anchoredPos.x + margin.x + pivot.x * w;
        }

        float h, y;
        if (anchorMin.y == anchorMax.y)
        {
            h = ClampH(height > 0f ? height : (sprite != null && sprite.LogicalHeight > 1 ? sprite.LogicalHeight : 0f));
            y = tly + anchorMin.y * ph + anchoredPos.y;
        }
        else
        {
            h = ClampH((anchorMax.y - anchorMin.y) * ph + height - margin.y - margin.w);
            y = tly + anchorMin.y * ph + anchoredPos.y + margin.y + pivot.y * h;
        }

        _rw = w;
        _rh = h;
        SetPos(x, y);
    }

    void SetPos(float x, float y)
    {
        _placedX = x;
        _placedY = y;
        _hasPlaced = true;
        X = x;
        Y = y;
    }

    // Icerik olcusu = katilan cocuklarin sag/alt kenar max'i (margin dahil) + pad; ofset
    // geri eklenir (pozisyonlar kaydirilmis). Yalniz scroll kutusunda, cocuk basina 4 flop.
    void MeasureScrollContent(float offX, float offY)
    {
        float tlx = -pivot.x * _rw, tly = -pivot.y * _rh;
        float right = tlx, bottom = tly;
        for (var t = FirstChild; t != null; t = t.NextSibling)
        {
            var b = BoxOf(t);
            if (b == null || b.ignoreLayout)
                continue;
            float mr = b._flex.Margin.Right.Unit == FlexUnit.Point ? b._flex.Margin.Right.Value : 0f;
            float mb = b._flex.Margin.Bottom.Unit == FlexUnit.Point ? b._flex.Margin.Bottom.Value : 0f;
            right = MathF.Max(right, b._placedX + (1f - b.pivot.x) * b._rw + mr);
            bottom = MathF.Max(bottom, b._placedY + (1f - b.pivot.y) * b._rh + mb);
        }
        float pr = _flex.Padding.Right.Unit == FlexUnit.Point ? _flex.Padding.Right.Value : 0f;
        float pb = _flex.Padding.Bottom.Unit == FlexUnit.Point ? _flex.Padding.Bottom.Value : 0f;
        float contentW = right - tlx + pr + offX, contentH = bottom - tly + pb + offY;
        _scrollMax = new Vec2(ScrollsX ? MathF.Max(0f, contentW - _rw) : 0f,
                              ScrollsY ? MathF.Max(0f, contentH - _rh) : 0f);
    }

    // Layout'a katilan cocuk kutu: gorunur ve yikilmamis LayoutBox.
    static LayoutBox BoxOf(Node n)
        => n is LayoutBox b && b.Visible && !b._destroyed ? b : null;

    // --- StyleBox cizimi (SDF parca quad-emitter) ---

    // --- overflow klip penceresi (her Encode basinda kurulur) ---
    // Ata kutularin Hidden eksenlerinden gelen kirpma, BU kutunun lokal uzayina
    // cevrilmis pencere. Kirpma GEOMETRIK: EmitQuad quad'i pencereye kirpar, UV +
    // dikey gradient orantili remap edilir — scissor yok, batch kirilmasi yok,
    // her kamerada dogru. SINIR: donmus (rotation'li) kutu/ata eksen-hizali
    // varsayimi bozar — o halkada klip sessizce devre disi kalir.
    bool _hasClip;
    float _clX0, _clY0, _clX1, _clY1;
    // .fx LOCALUV penceresi icin kutunun lokal dikdortgeni (Encode basinda yazilir).
    float _fxX0, _fxY1, _fxInvW, _fxInvH;

    // --- gradient baglami ---
    // EmitLayer/EncodeTextured LINEAR gradient'li katman cizerken kurar: EmitQuad aktifken
    // cagiranin c0/c1'ini YOK SAYAR, 4 kose rengini kutu bandina gore kendisi ornekler
    // (capraz yon = tint0..3 bilinear, ek quad yok) ve ara duraklarda quad'i durak
    // cizgisinde boler (GPU lineer interpolasyonu duragi atlamasin). Golge/isik/radial/
    // metin yollari baglami kullanmaz (kendi renklerini verir).
    bool _gcActive;
    Gradient _gc;
    float _gcX0, _gcY0, _gcInvW, _gcInvH;

    void BeginGradient(in Gradient g)
    {
        _gcActive = g.type == GradientType.Linear;
        _gc = g;
    }

    void EndGradient() => _gcActive = false;

    // Kutu-lokal noktanin gradient eksenindeki konumu (0..1 disina tasabilir, At clamp'ler).
    float GradT(float x, float y)
    {
        float tx = (x - _gcX0) * _gcInvW, ty = (y - _gcY0) * _gcInvH;
        switch (_gc.direction)
        {
            case GradientDirection.Horizontal: return tx;
            case GradientDirection.Diagonal: return (tx + ty) * 0.5f;
            case GradientDirection.DiagonalReverse: return (1f - tx + ty) * 0.5f;
            default: return ty;
        }
    }

    void ComputeClip(in Mat4 wm)
    {
        _hasClip = false;
        // Kendi uzayimiz eksen-hizali degilse dunya penceresi lokale cevrilemez.
        if (MathF.Abs(wm.m[1]) > 1e-4f || MathF.Abs(wm.m[4]) > 1e-4f
            || wm.m[0] == 0 || wm.m[5] == 0)
            return;
        float wx0 = float.MinValue, wy0 = float.MinValue;
        float wx1 = float.MaxValue, wy1 = float.MaxValue;
        // Cozumun yazdigi ebeveyn zinciri: GetComponent yok, yalniz bayrak kiyasi.
        // Devre disi/yok edilmis ata (ParentBox'in dislayacagi) zinciri keser.
        for (var p = _parentBox; p != null && p.Visible && !p._destroyed; p = p._parentBox)
        {
            bool hx = p.overflowX == OverflowMode.Hidden || p.overflowX == OverflowMode.Scroll;
            bool hy = p.overflowY == OverflowMode.Hidden || p.overflowY == OverflowMode.Scroll;
            if (!hx && !hy)
                continue;
            ref var pm = ref p.GetWorldMatrix();
            if (MathF.Abs(pm.m[1]) > 1e-4f || MathF.Abs(pm.m[4]) > 1e-4f)
                continue; // donmus ata kirpamaz (bilinen sinir)
            float lx0 = -p.pivot.x * p._rw, ly0 = -p.pivot.y * p._rh;
            float ax = pm.m[0] * lx0 + pm.m[12], bx = pm.m[0] * (lx0 + p._rw) + pm.m[12];
            float ay = pm.m[5] * ly0 + pm.m[13], by = pm.m[5] * (ly0 + p._rh) + pm.m[13];
            if (hx) { wx0 = MathF.Max(wx0, MathF.Min(ax, bx)); wx1 = MathF.Min(wx1, MathF.Max(ax, bx)); }
            if (hy) { wy0 = MathF.Max(wy0, MathF.Min(ay, by)); wy1 = MathF.Min(wy1, MathF.Max(ay, by)); }
            _hasClip = true;
        }
        if (!_hasClip)
            return;
        // Dunya penceresi -> lokal uzay (eksen-hizali: yalniz olcek+tasima;
        // negatif olcekte min/max takasi). Sinirsiz eksen inf'e tasar — zararsiz.
        float inv0 = 1f / wm.m[0], inv5 = 1f / wm.m[5];
        float lxA = (wx0 - wm.m[12]) * inv0, lxB = (wx1 - wm.m[12]) * inv0;
        float lyA = (wy0 - wm.m[13]) * inv5, lyB = (wy1 - wm.m[13]) * inv5;
        _clX0 = MathF.Min(lxA, lxB); _clX1 = MathF.Max(lxA, lxB);
        _clY0 = MathF.Min(lyA, lyB); _clY1 = MathF.Max(lyA, lyB);
    }

    // Kendi Hidden ekseni metni kirpmadan once klip penceresini acar (ata yoksa sinirsiz).
    void EnsureClip()
    {
        if (_hasClip)
            return;
        _hasClip = true;
        _clX0 = _clY0 = float.MinValue;
        _clX1 = _clY1 = float.MaxValue;
    }

    bool HasBorder => borderFill.Visible
        && (borderLeft > 0 || borderTop > 0 || borderRight > 0 || borderBottom > 0);

    bool HasShadow => shadowColor.a > 0;
    bool HasInnerShadow => innerShadowColor.a > 0 && innerShadowBlur > 0;
    bool HasLight => lightColor.a > 0 && lightWidth > 0 && lightHeight > 0;
    bool HasShine => shineColor.a > 0 && shineHeight > 0f;
    bool HasFillImage => fillImage != null && fillImageTint.a > 0;

    bool HasStyle
        => sprite != null || fill.Visible || HasFillImage || HasBorder || HasShadow || HasInnerShadow || HasShine || HasLight;

    // Kutu SDF parcalari icerigin yasadigi SAYFADAN orneklenir: metin varsa fontun
    // sayfasi, ikon varsa sprite'in sayfasi (atlas sayfalari UiPieces tasir), yoksa
    // DefaultFont — kutu + metin + ikon ayni texview'i paylasip tek instanced
    // draw'a merge olur. Hic sayfa yoksa lazy fallback dokusu.
    UiAtlas PiecesAtlas(out Material mat) => PiecesAtlas(out mat, Effects);

    UiAtlas PiecesAtlas(out Material mat, List<PixelEffect> fx)
    {
        // Metin ya da acik font adi yoksa fontu one alma: ikonlu kutu sprite sayfasiyla tek draw kalsin.
        var f = !string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(font) ? Font : null;
        if (f?.Page != null && f.Page.HasPieces)
        {
            mat = f.Material.ForBlend(BlendMode).ForEffects(fx);
            return f.Pieces;
        }
        var page = sprite?.Page;
        if (page != null && page.HasPieces)
        {
            var baseMat = UiPieces.TexturedMaterial;
            baseMat.MainTexture = page;
            baseMat.Shader = UiPieces.UiShader;
            mat = baseMat.ForBlend(BlendMode).ForEffects(fx);
            return new UiAtlas(page, page.PiecesX, page.PiecesY);
        }
        f = UiPieces.DefaultFont;
        if (f?.Page != null && f.Page.HasPieces)
        {
            mat = f.Material.ForBlend(BlendMode).ForEffects(fx);
            return f.Pieces;
        }
        mat = UiPieces.SharedMaterial.ForBlend(BlendMode).ForEffects(fx);
        return UiPieces.Fallback;
    }

    // Cizim = instanced quad emisyonu (SDF parca modeli): dolgu katmani + border
    // RING katmani (USER.z ic kenar bandi) — ortusme yok, yari saydam fill+border
    // cift blend olmaz. Ayni materyali paylasan bitisik quad'lar RenderQueue'da
    // tek instanced draw'a merge olur (sprite yoluyla ayni mekanizma).
    public override void Encode(RenderQueue queue)
    {
        // Suruilen pozisyon dis yazima kapali: layout'un son yazdigi deger her
        // frame geri basilir (Unity driven-property davranisi; runtime dahil).
        if (_hasPlaced)
        {
            X = _placedX;
            Y = _placedY;
        }
        SyncStyle(); // HasStyle kontrolunden ONCE: asset yeni dolgu vermis olabilir
        // Async PNG decode tamamlaninca dogal boyutlu <img> kutusunu otomatik tazele
        if (sprite != null && (width <= 0f || height <= 0f))
        {
            int sw = sprite.LogicalWidth, sh = sprite.LogicalHeight;
            if (sw != _lastSpriteW || sh != _lastSpriteH)
            {
                _lastSpriteW = sw; _lastSpriteH = sh;
                MarkDirty();
            }
        }
        _everEncoded = true;
        if (!HasStyle && !HasText)
            return;
        ResolveIfDirty();
        if (_rw <= 0 || _rh <= 0)
            return;

        Mat4 wm = GetWorldMatrix(); // kopya: lokal fonksiyonlar ref yakalayamaz
        ComputeClip(in wm);
        int layer = _effectiveOrder;  // ayni layer'da parent < cocuk (Scene DFS submit sirasi)
        float x0 = -pivot.x * _rw, y0 = -pivot.y * _rh;
        float x1 = x0 + _rw, y1 = y0 + _rh;
        // Kutu duzeyi culling: ata klibinin tamamen disindaysa (golge payi dahil) hicbir
        // parca/glyph dolasilmaz — scroll listesinde gorunmeyen oge bedava. 4 kiyas.
        if (_hasClip)
        {
            float ex = 0f, ey = 0f;
            if (HasShadow)
            {
                ex = shadowBlur + shadowGrow + MathF.Abs(shadowOffset.x);
                ey = shadowBlur + shadowGrow + MathF.Abs(shadowOffset.y);
            }
            if (x1 + ex <= _clX0 || x0 - ex >= _clX1 || y1 + ey <= _clY0 || y0 - ey >= _clY1)
                return;
        }
        _fxX0 = x0; _fxY1 = y1; _fxInvW = 1f / _rw; _fxInvH = 1f / _rh;
        _gcX0 = x0; _gcY0 = y0; _gcInvW = _fxInvW; _gcInvH = _fxInvH;

        // Kutu geometri warp (Shear + Taper): yalniz kutu katmanlarina uygulanir, metin dik kalir (TextSkew ayri).
        Mat4 bwm = wm;
        ApplyWarp(ref bwm, x0, y0, x1, y1);
        ResolveTail();

        if (HasShadow)
            EmitShadow(queue, bwm, x0, y0, x1, y1, layer); // ayni layer'da ilk = altta

        if (sprite != null)
        {
            EncodeTextured(queue, in bwm, x0, y0, x1, y1, layer);
            if (HasLight)
                EmitLight(queue, bwm, x0, y0, x1, layer);
            if (HasText)
                EncodeText(queue, in wm, x0, y0, layer); // submit sirasi: kutunun ustunde
            return;
        }

        bool hasFill = fill.Visible && sprite == null;
        // Ic kutu (border'in ic kenari; border yoksa kutunun kendisi): dolgu + ic golge buraya.
        float ix0 = x0, iy0 = y0, ix1 = x1, iy1 = y1;
        float irTL = radiusTL, irTR = radiusTR, irBR = radiusBR, irBL = radiusBL;
        float bl = 0f, bt = 0f, br = 0f, bb = 0f;
        if (HasBorder)
        {
            // Karsilikli kenarlarin toplami kutuya sigmali (CSS border cakisma kurali).
            bl = borderLeft; bt = borderTop; br = borderRight; bb = borderBottom;
            float sx = bl + br > _rw ? _rw / (bl + br) : 1f;
            float sy = bt + bb > _rh ? _rh / (bt + bb) : 1f;
            bl *= sx; br *= sx; bt *= sy; bb *= sy;
            EmitLayer(queue, bwm, x0, y0, x1, y1,
                radiusTL, radiusTR, radiusBR, radiusBL, bl, bt, br, bb, isBorder: true, layer);
            ix0 += bl; iy0 += bt; ix1 -= br; iy1 -= bb;
            irTL = MathF.Max(radiusTL - MathF.Max(bl, bt), 0);
            irTR = MathF.Max(radiusTR - MathF.Max(br, bt), 0);
            irBR = MathF.Max(radiusBR - MathF.Max(br, bb), 0);
            irBL = MathF.Max(radiusBL - MathF.Max(bl, bb), 0);
        }
        float tailInset = TailBorderInset(bl, bt, br, bb);
        if (hasFill)
        {
            EmitLayer(queue, bwm, ix0, iy0, ix1, iy1, irTL, irTR, irBR, irBL, 0, 0, 0, 0, isBorder: false, layer,
                tailInset: tailInset);
            if (fill.type == GradientType.Radial)
                EmitRadial(queue, bwm, ix0, iy0, ix1, iy1, fill.color, layer);
        }
        if (HasFillImage)
            EmitFillImage(queue, in bwm, ix0, iy0, ix1, iy1, irTL, irTR, irBR, irBL, layer);
        if (HasInnerShadow)
        {
            float b = innerShadowBlur;
            EmitLayer(queue, bwm, ix0, iy0, ix1, iy1, irTL, irTR, irBR, irBL, b, b, b, b, isBorder: false, layer,
                innerBlur: b, innerOffset: innerShadowOffset, tailInset: tailInset);
        }
        if (HasShine)
            EmitShine(queue, bwm, ix0, iy0, ix1, iy1, irTL, irTR, irBR, irBL, layer);
        if (HasLight)
            EmitLight(queue, bwm, x0, y0, x1, layer);

        if (HasText)
            EncodeText(queue, in wm, x0, y0, layer); // submit sirasi: kutunun ustunde
    }

    // Shear (yatay egim) ve Taper (2D projektif trapez homografisi): tek Mat4 — 0 ekstra vertex/draw/shader.
    void ApplyWarp(ref Mat4 m, float x0, float y0, float x1, float y1)
    {
        float tTop = Math.Clamp(taper.x, 0f, 0.95f);
        float tBot = Math.Clamp(taper.y, 0f, 0.95f);
        bool hasShear = MathF.Abs(shear) > 1e-4f;
        bool hasTaper = tTop > 1e-4f || tBot > 1e-4f;
        if (!hasShear && !hasTaper)
            return;
        float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f;
        if (hasShear)
        {
            float k = -MathF.Tan(Math.Clamp(shear, -75f, 75f) * (MathF.PI / 180f));
            Mat4 s = default;
            s.Identity();
            s.m[4] = k;
            s.m[12] = -k * cy;
            Mat4.Multiply(ref m, ref s, out var r);
            m = r;
        }
        if (hasTaper)
        {
            float hh = (y1 - y0) * 0.5f;
            if (hh <= 0f)
                return;
            float invT = 1f / (1f - tTop), invB = 1f / (1f - tBot);
            float wy = (invB - invT) / (2f * hh);
            float w0 = 0.5f * (invT + invB) - wy * cy;
            float yt = y0 * invT, yb = y1 * invB;
            float yy = (yb - yt) / (2f * hh);
            float y0c = 0.5f * (yt + yb) - yy * cy;
            Mat4 tp = default;
            tp.Identity();
            tp.m[4] = cx * wy;
            tp.m[5] = yy;
            tp.m[7] = wy;
            tp.m[12] = cx * (w0 - 1f);
            tp.m[13] = y0c;
            tp.m[15] = w0;
            Mat4.Multiply(ref m, ref tp, out var r);
            m = r;
        }
    }

    // Konusma balonu kuyrugu (Tail) aktif durumu (Encode basinda cozulur; sifir alloc).
    int _tailCorner = -1; // -1 = yok, 0=TL 1=TR 2=BR 3=BL
    float _tailSc;        // dunya px / parca texel

    void ResolveTail()
    {
        if (tail == TailCorner.None || tailSize <= 0f)
        {
            _tailCorner = -1;
            _tailSc = 0f;
            return;
        }
        _tailCorner = (int)tail - 1;
        float maxH = MathF.Min(_rw, _rh);
        float ts = MathF.Min(tailSize, maxH);
        _tailSc = ts / UiPieces.TailHeight;
    }

    float TailBorderInset(float bl, float bt, float br, float bb) => _tailCorner switch
    {
        0 => MathF.Max(bl, bt),
        1 => MathF.Max(br, bt),
        2 => MathF.Max(br, bb),
        3 => MathF.Max(bl, bb),
        _ => 0f,
    };

    float TailIso(float inset) => MathF.Max(0.5f + inset / (_tailSc * UiPieces.TailSpread), 0.02f);
    float TailVal(float px) => px / (_tailSc * UiPieces.TailSpread);
    float TailMaxOut => (UiPieces.TailMargin + 4f) * _tailSc;

    void TailExtents(float inset, float w, float h, float rAdjX, float rAdjY, out float cw, out float ch)
    {
        float sc = _tailSc;
        cw = Math.Clamp((UiPieces.TailSize - UiPieces.TailMargin - UiPieces.TailWidth) * sc - inset, 0f, MathF.Max(w - rAdjX, 0f));
        ch = Math.Clamp((UiPieces.TailSize - UiPieces.TailMargin) * sc - inset, 0f, MathF.Max(h - rAdjY, 0f));
    }

    void EmitTailQuad(RenderQueue q, Material mat, in Mat4 wm, in UiAtlas at,
        float lx0, float ly0, float lx1, float ly1, float inset, float mOut, float cw, float ch,
        Color c0, Color c1, bool gh, in Vec4 user, int layer)
    {
        int k = _tailCorner;
        bool left = k == 0 || k == 3, top = k == 0 || k == 1;
        float sc = _tailSc, M = UiPieces.TailMargin, ts = UiPieces.TailWidth * sc;
        float sx = left ? 1f : -1f, sy = top ? 1f : -1f;
        float ax = left ? lx0 : lx1, ay = top ? ly0 : ly1;
        float tipX = ax - sx * (ts + inset), tipY = ay - sy * inset;
        mOut = MathF.Min(mOut, TailMaxOut);
        float xa = tipX - sx * mOut, xb = ax + sx * cw;
        float ya = tipY - sy * mOut, yb = ay + sy * ch;
        float qx0 = MathF.Min(xa, xb), qx1 = MathF.Max(xa, xb), qy0 = MathF.Min(ya, yb), qy1 = MathF.Max(ya, yb);
        float texW = at.Tex.Width, texH = at.Tex.Height;
        float tbx = at.X + UiPieces.TailX, tby = at.Y + UiPieces.TailY;
        float U(float x) => (tbx + M + sx * (x - tipX) / sc) / texW;
        float V(float y) => (tby + M + sy * (y - tipY) / sc) / texH;
        // EmitQuad: v0 = alt kenar (qy1), v1 = ust kenar (qy0).
        EmitQuad(q, mat, wm, qx0, qy0, qx1, qy1, U(qx0), V(qy1), U(qx1), V(qy0), c0, c1, gh, user, layer);
    }

    // Gloss: ust kenara asili, yatayda ortali radyal parlama (core UIBoxLight muadili; sprite yok, +4 quad).
    void EmitLight(RenderQueue q, Mat4 wm, float x0, float y0, float x1, int layer)
    {
        float w = MathF.Min(_rw * lightWidth, _rw);
        float rawH = lightHeightUnit == LightHeightUnit.Fraction ? lightHeight * _rh : lightHeight;
        float h = Math.Clamp(rawH, 0f, _rh);
        if (w <= 0f || h <= 0f)
            return;
        float cx = (x0 + x1) * 0.5f + lightOffset.x;
        float top = y0 + lightOffset.y;
        EmitRadial(q, wm, cx - w * 0.5f, top, cx + w * 0.5f, top + h, lightColor, layer);
    }

    // Parlama bandi (core UIBoxShine muadili): ust veya alt kenardan iceri shineHeight * h
    // boyunca soner, o kenarin koselerine kirpilir. Ayni sayfa/materyal -> 0 ekstra draw; ~6-8 quad.
    void EmitShine(RenderQueue q, Mat4 wm, float x0, float y0, float x1, float y1,
        float rtl, float rtr, float rbr, float rbl, int layer)
    {
        float w = x1 - x0, h = y1 - y0;
        if (w <= 0f || h <= 0f || shineColor.a == 0)
            return;
        bool fromBottom = shineEdge == ShineEdge.Bottom;
        if (fromBottom) { rtl = rbl; rtr = rbr; }
        float hgt = Math.Clamp(shineHeight * h, 1f, h);
        float k = 1f;
        if (rtl + rtr > w) k = w / (rtl + rtr);
        rtl = Math.Clamp(rtl * k, 0.75f, h);
        rtr = Math.Clamp(rtr * k, 0.75f, h);

        var at = PiecesAtlas(out var mat);
        float texW = at.Tex.Width, texH = at.Tex.Height;
        float ebx = at.X + UiPieces.CornerX, eby = at.Y + UiPieces.CornerY;
        float R = UiPieces.CornerRadius, S = UiPieces.CornerSpread;
        float EU(float px) => (ebx + px) / texW;
        float EV(float py) => (eby + py) / texH;
        float su0 = (at.X + UiPieces.SolidX + 8) / texW, su1 = (at.X + UiPieces.SolidX + 24) / texW;
        float sv0 = (at.Y + UiPieces.SolidY + 24) / texH, sv1 = (at.Y + UiPieces.SolidY + 8) / texH;

        Color top = shineColor;
        Color bot = new(top.r, top.g, top.b, (byte)Math.Clamp((int)(top.a * Math.Clamp(shineEndAlpha, 0f, 1f) + 0.5f), 0, 255));
        Color At(float y) => LerpC(top, bot, Math.Clamp((y - y0) / hgt, 0f, 1f));

        void Quad(float ax0, float ay0, float ax1, float ay1,
            float u0, float v0, float u1, float v1, Color c0, Color c1)
        {
            if (ax1 <= ax0 || ay1 <= ay0)
                return;
            if (fromBottom)
                EmitQuad(q, mat, wm, ax0, y0 + y1 - ay1, ax1, y0 + y1 - ay0,
                    u0, v1, u1, v0, c1, c0, false, default, layer);
            else
                EmitQuad(q, mat, wm, ax0, ay0, ax1, ay1,
                    u0, v0, u1, v1, c0, c1, false, default, layer);
        }

        float yEnd = y0 + hgt;

        // Kose hucreleri (bant radius'tan kisaysa yEnd'de kesilir).
        void Cell(float cx0, float cx1, float r, bool farLeft)
        {
            float m = MathF.Min(AaOut, 0.4f * r);
            float cy1 = MathF.Min(y0 + r, yEnd);
            float pFar = (r + m) * R / r;
            float pCut = (y0 + r - cy1) * R / r;
            if (farLeft) cx0 -= m; else cx1 += m;
            float uNear = EU(0f), uFar = EU(pFar);
            float vFar = EV(pFar), vCut = EV(pCut);
            Quad(cx0, y0 - m, cx1, cy1,
                farLeft ? uFar : uNear, vCut, farLeft ? uNear : uFar, vFar,
                At(y0 - m), At(cy1));
        }
        Cell(x0, x0 + rtl, rtl, true);
        Cell(x1 - rtr, x1, rtr, false);

        // Ust kenar AA seridi.
        if (x1 - rtr > x0 + rtl)
        {
            float m = AaOut, qp = (S * 0.5f) / EdgeIn;
            float yA = y0 - m, yB = MathF.Min(y0 + EdgeIn, yEnd);
            float pyOut = MathF.Min(R + m * qp, 127f);
            float pyIn = R - (yB - y0) * qp;
            float uA = EU(0.35f), uB = EU(1.0f);
            Quad(x0 + rtl, yA, x1 - rtr, yB, uA, EV(pyIn), uB, EV(pyOut), At(yA), At(yB));
        }

        // Yan kenar AA seritleri (bant kose radius'unun altina iniyorsa).
        void VEdge(float ya, float xe, bool outLeft)
        {
            if (yEnd <= ya)
                return;
            float m = AaOut, inTh = EdgeIn, qp = (S * 0.5f) / EdgeIn;
            float pxOut = MathF.Min(R + m * qp, 127f), pxIn = R - inTh * qp;
            float vA = EV(0.35f), vB = EV(1.0f);
            float xA = outLeft ? xe - m : xe - inTh, xB = outLeft ? xe + inTh : xe + m;
            float uOut = EU(pxOut), uIn = EU(pxIn);
            Quad(xA, ya, xB, yEnd, outLeft ? uOut : uIn, vA, outLeft ? uIn : uOut, vB, At(ya), At(yEnd));
        }
        VEdge(y0 + rtl, x0, true);
        VEdge(y0 + rtr, x1, false);

        // Ic dolgu (disjoint — cift blend yok).
        void Solid(float ax0, float ay0, float ax1, float ay1)
            => Quad(ax0, ay0, ax1, ay1, su0, sv0, su1, sv1, At(ay0), At(ay1));

        float iy0 = MathF.Min(y0 + EdgeIn, yEnd);
        float yCell = MathF.Min(y0 + MathF.Max(rtl, rtr), yEnd);
        Solid(x0 + rtl, iy0, x1 - rtr, yCell);
        if (y0 + rtl < yCell)
            Solid(x0 + EdgeIn, y0 + rtl, x0 + rtl, yCell);
        if (y0 + rtr < yCell)
            Solid(x1 - rtr, y0 + rtr, x1 - EdgeIn, yCell);
        if (yCell < yEnd)
            Solid(x0 + EdgeIn, yCell, x1 - EdgeIn, yEnd);
    }

    const float AaOut = 2f;  // sekil disina tasan AA payi (dunya birimi)
    const float EdgeIn = 2f; // kenar seridinin ic kalinligi (SDF degeri 1'e ulasir)

    // Radyal dolgu overlay'i: taban katman (color2 duz) uzerine merkez rengi,
    // alpha = Shadow parcasinin lineer rampasi (1 - d/128) USER.w ham gecis.
    // Elips closest-side: kenar ortalarina teget, sinirinda 0 -> yuvarlak
    // koseler elips disinda, kirpma gerekmez. 4 aynali ceyrek quad, ayni
    // materyal -> kutunun draw'ina merge olur.
    void EmitRadial(RenderQueue q, Mat4 wm, float x0, float y0, float x1, float y1, Color col, int layer)
    {
        if (x1 <= x0 || y1 <= y0 || col.a == 0)
            return;
        var at = PiecesAtlas(out var mat);
        float texW = at.Tex.Width, texH = at.Tex.Height;
        float pbx = at.X + UiPieces.ShadowX, pby = at.Y + UiPieces.ShadowY;
        float uNear = pbx / texW, uFar = (pbx + UiPieces.ShadowSize) / texW;
        float vNear = pby / texH, vFar = (pby + UiPieces.ShadowSize) / texH;
        float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f;
        var user = new Vec4(0f, 0f, 0f, 1f);

        void Quarter(float qx0, float qy0, float qx1, float qy1, bool farLeft, bool farTop)
            => EmitQuad(q, mat, wm, qx0, qy0, qx1, qy1,
                farLeft ? uFar : uNear, farTop ? vNear : vFar,
                farLeft ? uNear : uFar, farTop ? vFar : vNear,
                col, col, false, user, layer);
        Quarter(x0, y0, cx, cy, true, true);
        Quarter(cx, y0, x1, cy, false, true);
        Quarter(cx, cy, x1, y1, false, false);
        Quarter(x0, cy, cx, y1, true, false);
    }

    // Golge: kutunun yumusak kenarli kopyasi (SDF parca + USER smoothing — RT/blur
    // pass YOK). Falloff kenar merkezli ±blur; kose yuvarlagi blur'la buyur
    // (gercek gaussian blur iso-konturu davranisi). Partition EmitLayer'la ayni:
    // 4 kose hucresi (genis parca) + 4 kenar seridi (kesit, USER.x=0.5 tam rampa)
    // + ic dolgu. Ayni materyal — kutunun diger katmanlariyla ayni draw'a merge olur.
    // ShadowOuterOnly gecici kesme durumu (yalniz EmitShadow sirasinda acik; sifir alloc).
    bool _cutOn;
    float _cutCx, _cutCy;
    Vec4 _cutFxp;

    void EmitShadow(RenderQueue q, Mat4 wm, float x0, float y0, float x1, float y1, int layer)
    {
        float bx0 = x0, by0 = y0, bx1 = x1, by1 = y1;
        float g = shadowGrow;
        x0 += shadowOffset.x - g; y0 += shadowOffset.y - g;
        x1 += shadowOffset.x + g; y1 += shadowOffset.y + g;
        float w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0)
            return;
        float b = Math.Clamp(shadowBlur, 0.5f, MathF.Min(w, h) * 0.5f);

        // Kose yumusakligi: rs = max(radius+grow, blur); pair-fit clamp.
        float rtl = MathF.Max(radiusTL + g, b), rtr = MathF.Max(radiusTR + g, b);
        float rbr = MathF.Max(radiusBR + g, b), rbl = MathF.Max(radiusBL + g, b);
        float k = 1f;
        if (rtl + rtr > w) k = MathF.Min(k, w / (rtl + rtr));
        if (rbl + rbr > w) k = MathF.Min(k, w / (rbl + rbr));
        if (rtl + rbl > h) k = MathF.Min(k, h / (rtl + rbl));
        if (rtr + rbr > h) k = MathF.Min(k, h / (rtr + rbr));
        rtl *= k; rtr *= k; rbr *= k; rbl *= k;
        int tailK = _tailCorner;
        float tlx = rtl, tly = rtl, trx = rtr, try_ = rtr, brx = rbr, bry = rbr, blx = rbl, bly = rbl;

        var at = PiecesAtlas(out var mat, null); // golge .fx zincirine girmez (shine golgeyi parlatmasin)
        if (shadowOuterOnly)
        {
            float bw = bx1 - bx0, bh = by1 - by0;
            float crTL = radiusTL, crTR = radiusTR, crBR = radiusBR, crBL = radiusBL;
            float ck = 1f;
            if (crTL + crTR > bw) ck = MathF.Min(ck, bw / (crTL + crTR));
            if (crBL + crBR > bw) ck = MathF.Min(ck, bw / (crBL + crBR));
            if (crTL + crBL > bh) ck = MathF.Min(ck, bh / (crTL + crBL));
            if (crTR + crBR > bh) ck = MathF.Min(ck, bh / (crTR + crBR));
            crTL *= ck; crTR *= ck; crBR *= ck; crBL *= ck;
            _cutOn = true;
            _cutCx = (bx0 + bx1) * 0.5f;
            _cutCy = (by0 + by1) * 0.5f;
            _cutFxp = new Vec4(bw * 0.5f, bh * 0.5f,
                UiPieces.PackRadiusPair(crTL, crTR),
                UiPieces.PackRadiusPair(crBL, crBR));
            mat = UiPieces.ShadowCutMaterialFor(at.Tex).ForBlend(BlendMode);
        }
        try
        {
            float texW = at.Tex.Width, texH = at.Tex.Height;
            float pbx = at.X + UiPieces.ShadowX, pby = at.Y + UiPieces.ShadowY;
            float WR = UiPieces.ShadowRadius;
            float ebx = at.X + UiPieces.CornerX, eby = at.Y + UiPieces.CornerY;
            float R = UiPieces.CornerRadius, S = UiPieces.CornerSpread;
            float CU(float px) => (pbx + px) / texW;
            float CV(float py) => (pby + py) / texH;
            float EU(float px) => (ebx + px) / texW;
            float EV(float py) => (eby + py) / texH;
            float su0 = (at.X + UiPieces.SolidX + 8) / texW, su1 = (at.X + UiPieces.SolidX + 24) / texW;
            float sv0 = (at.Y + UiPieces.SolidY + 24) / texH, sv1 = (at.Y + UiPieces.SolidY + 8) / texH;
            var col = shadowColor;

            void Cell(float cx0, float cy0, float cx1, float cy1, float r, bool farLeft, bool farTop)
            {
                float pFar = MathF.Min((r + b) * WR / r, 127f);
                if (farLeft) cx0 -= b; else cx1 += b;
                if (farTop) cy0 -= b; else cy1 += b;
                float uNear = CU(0f), uFar = CU(pFar);
                float vNear = CV(0f), vFar = CV(pFar);
                var user = new Vec4(b * WR / (r * UiPieces.ShadowSpread), 0.5f, 0f, 0f);
                EmitQuad(q, mat, wm, cx0, cy0, cx1, cy1,
                    farLeft ? uFar : uNear, farTop ? vNear : vFar,
                    farLeft ? uNear : uFar, farTop ? vFar : vNear,
                    col, col, false, user, layer);
            }
            if (tailK >= 0)
            {
                float cw, ch;
                switch (tailK)
                {
                    case 0: TailExtents(-g, w, h, rtr, rbl, out cw, out ch); tlx = cw; tly = ch; break;
                    case 1: TailExtents(-g, w, h, rtl, rbr, out cw, out ch); trx = cw; try_ = ch; break;
                    case 2: TailExtents(-g, w, h, rbl, rtr, out cw, out ch); brx = cw; bry = ch; break;
                    default: TailExtents(-g, w, h, rbr, rtl, out cw, out ch); blx = cw; bly = ch; break;
                }
                EmitTailQuad(q, mat, in wm, in at, x0, y0, x1, y1, -g, b + g, cw, ch, col, col, false,
                    new Vec4(TailVal(b), TailIso(-g), 0f, 0f), layer);
            }
            if (tailK != 0) Cell(x0, y0, x0 + rtl, y0 + rtl, rtl, true, true);
            if (tailK != 1) Cell(x1 - rtr, y0, x1, y0 + rtr, rtr, false, true);
            if (tailK != 2) Cell(x1 - rbr, y1 - rbr, x1, y1, rbr, false, false);
            if (tailK != 3) Cell(x0, y1 - rbl, x0 + rbl, y1, rbl, true, false);

            // Kenar seritleri: keskin parcanin tam rampasi (56..120) ±b'ye gerilir;
            // USER.x=0.5 -> smoothstep(0,1,v) = rampayi dogrudan gecir (gaussian-vari).
            var eu = new Vec4(0.5f, 0f, 0f, 0f);
            float pvOut = EV(R + S * 0.5f), pvIn = EV(R - S * 0.5f);
            float puOut = EU(R + S * 0.5f), puIn = EU(R - S * 0.5f);
            float uA = EU(0.35f), uB = EU(1.0f);
            float vA = EV(0.35f), vB = EV(1.0f);
            if (x1 - trx > x0 + tlx)
                EmitQuad(q, mat, wm, x0 + tlx, y0 - b, x1 - trx, y0 + b, uA, pvIn, uB, pvOut, col, col, false, eu, layer);
            if (x1 - brx > x0 + blx)
                EmitQuad(q, mat, wm, x0 + blx, y1 - b, x1 - brx, y1 + b, uA, pvOut, uB, pvIn, col, col, false, eu, layer);
            if (y1 - bly > y0 + tly)
                EmitQuad(q, mat, wm, x0 - b, y0 + tly, x0 + b, y1 - bly, puOut, vA, puIn, vB, col, col, false, eu, layer);
            if (y1 - bry > y0 + try_)
                EmitQuad(q, mat, wm, x1 - b, y0 + try_, x1 + b, y1 - bry, puIn, vA, puOut, vB, col, col, false, eu, layer);

            // Ic dolgu (alpha 1 bolgesi): kenar seritlerinin ici, hucrelerle cakismadan.
            float ix0 = x0 + b, ix1 = x1 - b, iy0 = y0 + b, iy1 = y1 - b;
            if (ix1 <= ix0 || iy1 <= iy0)
                return;
            Span<float> rects = stackalloc float[InteriorRectsMax * 4];
            int n = SolidInterior(rects, x0 + tlx, y0 + tly, x1 - trx, y0 + try_, x1 - brx, y1 - bry, x0 + blx, y1 - bly,
                ix0, iy0, ix1, iy1);
            for (int i = 0; i < n; i++)
            {
                float ax0 = rects[i * 4], ay0 = rects[i * 4 + 1], ax1 = rects[i * 4 + 2], ay1 = rects[i * 4 + 3];
                if (ax1 <= ax0 || ay1 <= ay0)
                    continue;
                EmitQuad(q, mat, wm, ax0, ay0, ax1, ay1, su0, sv0, su1, sv1, col, col, false, default, layer);
            }
        }
        finally
        {
            _cutOn = false;
        }
    }

    // Tek katman rounded-rect: 4 SDF kose hucresi + 4 kenar falloff seridi +
    // (dolguysa) ic quad'lar — hepsi disjoint, AA fwidth'ten her olcekte ~1px.
    // isBorder=true: ic dolgu YOK, USER.z ic kenar bandiyla RING cizilir.
    // innerBlur>0: IC GOLGE — ring gibi ama ic band yumusak (USER.x+USER.z), renk
    // innerShadowColor. Band derinligi b radius'u asarsa hucre max(r,b) ile kurulur
    // (gercek blur iso-konturu gibi yuvarlanir; kenar seritleriyle ortusme olmaz); kutunun
    // gercek kosesi hucre merkezli bir KESME dairesiyle yaklasik kirpilir (hata < ~0.7px).
    // Bagimsiz border FX gecici override durumu (yalniz border EmitLayer sirasinda acik).
    bool _fxOverrideOn;
    Vec4 _fxOverride;

    void EmitLayer(RenderQueue q, Mat4 wm, float x0, float y0, float x1, float y1,
        float rtl, float rtr, float rbr, float rbl,
        float ringL, float ringT, float ringR, float ringB, bool isBorder, int layer,
        float innerBlur = 0f, Vec2 innerOffset = default, float tailInset = 0f)
    {
        float w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0)
            return;
        bool inner = innerBlur > 0f;
        bool ring = isBorder || inner;
        int tailK = _tailCorner;
        if (tailK == 0) rtl = 0f; else if (tailK == 1) rtr = 0f; else if (tailK == 2) rbr = 0f; else if (tailK == 3) rbl = 0f;
        if (!inner)
            BeginGradient(isBorder ? borderFill : fill);
        else
            EndGradient();
        // Ic golge: gercek kose radius'lari kesme dairesi icin saklanir, hucre en kalin bant kadar buyur.
        float ttl = rtl, ttr = rtr, tbr = rbr, tbl = rbl;
        if (inner)
        {
            float b = MathF.Min(innerBlur, MathF.Min(w, h) * 0.5f);
            float lim = b * 0.95f;
            float ox = Math.Clamp(innerOffset.x, -lim, lim);
            float oy = Math.Clamp(innerOffset.y, -lim, lim);
            ringL = b + ox; ringR = b - ox; ringT = b + oy; ringB = b - oy;
            float bm = MathF.Max(MathF.Max(ringL, ringR), MathF.Max(ringT, ringB));
            rtl = MathF.Max(rtl, bm); rtr = MathF.Max(rtr, bm);
            rbr = MathF.Max(rbr, bm); rbl = MathF.Max(rbl, bm);
        }

        // Radius sigdirma (CSS pair kurali) + parca haritalamasi icin minimum.
        float k = 1f;
        if (rtl + rtr > w) k = MathF.Min(k, w / (rtl + rtr));
        if (rbl + rbr > w) k = MathF.Min(k, w / (rbl + rbr));
        if (rtl + rbl > h) k = MathF.Min(k, h / (rtl + rbl));
        if (rtr + rbr > h) k = MathF.Min(k, h / (rtr + rbr));
        rtl = MathF.Max(rtl * k, 0.75f); rtr = MathF.Max(rtr * k, 0.75f);
        rbr = MathF.Max(rbr * k, 0.75f); rbl = MathF.Max(rbl * k, 0.75f);
        ttl *= k; ttr *= k; tbr *= k; tbl *= k;

        bool customBorderFx = isBorder && _borderEffects != null && _borderEffects.Count > 0;
        var at = customBorderFx ? PiecesAtlas(out var mat, _borderEffects) : PiecesAtlas(out mat);
        if (customBorderFx) { _fxOverrideOn = true; _fxOverride = BorderFxParams; }
        try
        {
            float texW = at.Tex.Width, texH = at.Tex.Height;
            // Kose parcasi: dolgu = keskin parca; ring = genis bandli parca (ic kenar
            // bandi parca araligina sigsin — border ~radius kalinligina kadar).
            float pbx = at.X + (ring ? UiPieces.ShadowX : UiPieces.CornerX);
            float pby = at.Y + (ring ? UiPieces.ShadowY : UiPieces.CornerY);
            float pieceR = ring ? UiPieces.ShadowRadius : UiPieces.CornerRadius;
            float pieceS = ring ? UiPieces.ShadowSpread : UiPieces.CornerSpread;
            // Kenar seritleri hep keskin parcanin kesitinden orneklenir.
            float ebx = at.X + UiPieces.CornerX, eby = at.Y + UiPieces.CornerY;
            float R = UiPieces.CornerRadius, S = UiPieces.CornerSpread;

            float CU(float px) => (pbx + px) / texW;
            float CV(float py) => (pby + py) / texH;
            float EU(float px) => (ebx + px) / texW;
            float EV(float py) => (eby + py) / texH;
            float su0 = (at.X + UiPieces.SolidX + 8) / texW, su1 = (at.X + UiPieces.SolidX + 24) / texW;
            float sv0 = (at.Y + UiPieces.SolidY + 24) / texH, sv1 = (at.Y + UiPieces.SolidY + 8) / texH;
            Color At(float c) => inner ? innerShadowColor : isBorder ? BorderAt(c) : FillAt(c);
            bool gh = (isBorder ? borderFill : fill).IsHorizontal; // gradient ekseni

            float tlx = rtl, tly = rtl, trx = rtr, try_ = rtr, brx = rbr, bry = rbr, blx = rbl, bly = rbl;
            if (tailK >= 0)
            {
                float cw, ch, bC;
                switch (tailK)
                {
                    case 0: TailExtents(tailInset, w, h, rtr, rbl, out cw, out ch); tlx = cw; tly = ch; bC = inner ? 0.5f * (ringL + ringT) : MathF.Max(ringL, ringT); break;
                    case 1: TailExtents(tailInset, w, h, rtl, rbr, out cw, out ch); trx = cw; try_ = ch; bC = inner ? 0.5f * (ringR + ringT) : MathF.Max(ringR, ringT); break;
                    case 2: TailExtents(tailInset, w, h, rbl, rtr, out cw, out ch); brx = cw; bry = ch; bC = inner ? 0.5f * (ringR + ringB) : MathF.Max(ringR, ringB); break;
                    default: TailExtents(tailInset, w, h, rbr, rtl, out cw, out ch); blx = cw; bly = ch; bC = inner ? 0.5f * (ringL + ringB) : MathF.Max(ringL, ringB); break;
                }
                if (!ring || bC > 0f)
                {
                    float cIso = TailIso(tailInset);
                    Vec4 tu;
                    if (inner) { float s = TailVal(bC) * 0.5f; tu = new Vec4(s, cIso, cIso + s, 0f); }
                    else if (ring) tu = new Vec4(0f, cIso, MathF.Min(cIso + TailVal(bC), 0.98f), 0f);
                    else tu = new Vec4(0f, cIso, 0f, 0f);
                    EmitTailQuad(q, mat, in wm, in at, x0, y0, x1, y1, tailInset, AaOut + MathF.Max(0f, -tailInset), cw, ch,
                        At(gh ? x0 : y0), At(gh ? x1 : y1), gh, in tu, layer);
                }
            }

            // Kose hucresi: parca koordinati merkezden (0) kutu kosesine dogru buyur;
            // farLeft/farTop = kutu kosesinin hucre icindeki yonu. rTrue = kutunun gercek
            // radius'u (yalniz ic golgede r'den kucuk olabilir).
            void Cell(float cx0, float cy0, float cx1, float cy1, float r, bool farLeft, bool farTop, float bC, float rTrue)
            {
                if (ring && bC <= 0f)
                    return; // sifir kalinlikta ring: smoothstep carpimi yine de AA genisliginde iz birakir
                bool cutCorner = inner && rTrue < r;
                // Kesilen kosede hucre kutu sinirinda biter: dis pay kesme dairesinin icinde kalip boyanirdi.
                float m = cutCorner ? 0f : MathF.Min(AaOut, 0.4f * r);
                float pFar = (r + m) * pieceR / r;
                if (farLeft) cx0 -= m; else cx1 += m;
                if (farTop) cy0 -= m; else cy1 += m;
                float uNear = CU(0f), uFar = CU(pFar);
                float vNear = CV(0f), vFar = CV(pFar);
                Vec4 user;
                if (inner)
                {
                    // v = 0.5 + t/(2r) (t = kenardan derinlik): band 0.5..0.5+b/(2r) smoothstep'le soner.
                    float s = bC / (4f * r);
                    float cut = 0.5f;
                    if (cutCorner)
                    {
                        // Gercek yayin hucre merkezine uzakligi: kenar ucu ile tepe noktasinin ortalamasi.
                        float dEdge = MathF.Sqrt(r * r + (r - rTrue) * (r - rTrue));
                        float dTip = MathF.Sqrt(2f) * r - rTrue * (MathF.Sqrt(2f) - 1f);
                        float rc = 0.5f * (dEdge + dTip);
                        cut = MathF.Max(0.5f + (pieceR - rc * pieceR / r) / pieceS, 0.02f);
                    }
                    user = new Vec4(s, cut, 0.5f + s, 0f);
                }
                else
                    user = ring
                        ? new Vec4(0f, 0.5f, MathF.Min(0.5f + bC * pieceR / (r * pieceS), 0.98f), 0f)
                        : default;
                EmitQuad(q, mat, wm, cx0, cy0, cx1, cy1,
                    farLeft ? uFar : uNear, farTop ? vNear : vFar,
                    farLeft ? uNear : uFar, farTop ? vFar : vNear,
                    At(gh ? cx0 : cy0), At(gh ? cx1 : cy1), gh, user, layer);
            }
            if (tailK != 0) Cell(x0, y0, x0 + rtl, y0 + rtl, rtl, true, true, inner ? 0.5f * (ringL + ringT) : MathF.Max(ringL, ringT), ttl);
            if (tailK != 1) Cell(x1 - rtr, y0, x1, y0 + rtr, rtr, false, true, inner ? 0.5f * (ringR + ringT) : MathF.Max(ringR, ringT), ttr);
            if (tailK != 2) Cell(x1 - rbr, y1 - rbr, x1, y1, rbr, false, false, inner ? 0.5f * (ringR + ringB) : MathF.Max(ringR, ringB), tbr);
            if (tailK != 3) Cell(x0, y1 - rbl, x0 + rbl, y1, rbl, true, false, inner ? 0.5f * (ringL + ringB) : MathF.Max(ringL, ringB), tbl);

            // Ring USER'i: border keskin ic kenar (z=c2); ic golge 0.5..c2 arasi yumusak band.
            Vec4 RingUser(float c2)
            {
                if (!ring) return default;
                if (!inner) return new Vec4(0f, 0.5f, c2, 0f);
                float s = (c2 - 0.5f) * 0.5f;
                return new Vec4(s, 0.5f, 0.5f + s, 0f);
            }

            // Yatay kenar seridi: parca kesiti (sutun x~0.7px, d≈y) dikeyde falloff.
            void HEdge(float xa, float xb, float ye, bool outUp, float b)
            {
                if (xb <= xa || (ring && b <= 0f))
                    return;
                float m = AaOut, inTh, qp, c2 = 0f;
                if (ring) { inTh = b + m; qp = (S * 0.5f) / (m + b); c2 = 0.5f + b * qp / S; }
                else { inTh = EdgeIn; qp = (S * 0.5f) / EdgeIn; }
                float pyOut = MathF.Min(R + m * qp, 127f);
                float pyIn = R - inTh * qp; // dolguda deger tam 1'e iner (ic dolguyla dikissiz)
                float uA = EU(0.35f), uB = EU(1.0f);
                float yA = outUp ? ye - m : ye - inTh;
                float yB = outUp ? ye + inTh : ye + m;
                float vOut = EV(pyOut), vIn = EV(pyIn);
                float v0 = outUp ? vIn : vOut, v1 = outUp ? vOut : vIn;
                var user = RingUser(c2);
                EmitQuad(q, mat, wm, xa, yA, xb, yB, uA, v0, uB, v1, At(gh ? xa : yA), At(gh ? xb : yB), gh, user, layer);
            }
            // Dikey kenar seridi: ayni kesit satirdan (y~0.7px, d≈x) yatay falloff.
            void VEdge(float ya, float yb, float xe, bool outLeft, float b)
            {
                if (yb <= ya || (ring && b <= 0f))
                    return;
                float m = AaOut, inTh, qp, c2 = 0f;
                if (ring) { inTh = b + m; qp = (S * 0.5f) / (m + b); c2 = 0.5f + b * qp / S; }
                else { inTh = EdgeIn; qp = (S * 0.5f) / EdgeIn; }
                float pxOut = MathF.Min(R + m * qp, 127f);
                float pxIn = R - inTh * qp;
                float vA = EV(0.35f), vB = EV(1.0f);
                float xA = outLeft ? xe - m : xe - inTh;
                float xB = outLeft ? xe + inTh : xe + m;
                float uOut = EU(pxOut), uIn = EU(pxIn);
                float u0 = outLeft ? uOut : uIn, u1 = outLeft ? uIn : uOut;
                var user = RingUser(c2);
                EmitQuad(q, mat, wm, xA, ya, xB, yb, u0, vA, u1, vB, At(gh ? xA : ya), At(gh ? xB : yb), gh, user, layer);
            }
            HEdge(x0 + tlx, x1 - trx, y0, true, ringT);
            HEdge(x0 + blx, x1 - brx, y1, false, ringB);
            VEdge(y0 + tly, y1 - bly, x0, true, ringL);
            VEdge(y0 + try_, y1 - bry, x1, false, ringR);

            if (ring)
                return;

            // Ic dolgu: kenar seritlerinin ici, kose hucreleriyle cakismadan. Hucre ic
            // kenarlari hucrelerle AYNI ifadeyle (x0 + tlx vb.) uretilir — bit-esit dikis.
            float ix0 = x0 + EdgeIn, ix1 = x1 - EdgeIn, iy0 = y0 + EdgeIn, iy1 = y1 - EdgeIn;
            if (ix1 <= ix0 || iy1 <= iy0)
                return;
            Span<float> rects = stackalloc float[InteriorRectsMax * 4];
            int n = SolidInterior(rects, x0 + tlx, y0 + tly, x1 - trx, y0 + try_, x1 - brx, y1 - bry, x0 + blx, y1 - bly,
                ix0, iy0, ix1, iy1);
            for (int i = 0; i < n; i++)
            {
                float ax0 = rects[i * 4], ay0 = rects[i * 4 + 1], ax1 = rects[i * 4 + 2], ay1 = rects[i * 4 + 3];
                if (ax1 <= ax0 || ay1 <= ay0)
                    continue;
                EmitQuad(q, mat, wm, ax0, ay0, ax1, ay1, su0, sv0, su1, sv1, At(gh ? ax0 : ay0), At(gh ? ax1 : ay1), gh, default, layer);
            }
        }
        finally
        {
            _fxOverrideOn = false;
            EndGradient();
        }
    }

    // Kose hucreleri disinda kalan ic alan: ust bant (+kose altlari), orta, alt bant.
    // Kose ic kenarlari cagirandan hazir gelir (hucre quad'lariyla ayni float).
    // Dikdortgenler rects'e (x0,y0,x1,y1 dortluleri, en fazla 7) yazilir, sayi doner —
    // delegate YOK: Action parametresi cagiranin closure'ini her Encode'da heap'e cikariyordu.
    const int InteriorRectsMax = 7;

    static int SolidInterior(Span<float> rects,
        float tlX, float tlY, float trX, float trY, float brX, float brY, float blX, float blY,
        float ix0, float iy0, float ix1, float iy1)
    {
        tlX = MathF.Max(tlX, ix0); tlY = MathF.Max(tlY, iy0);
        trX = MathF.Min(trX, ix1); trY = MathF.Max(trY, iy0);
        brX = MathF.Min(brX, ix1); brY = MathF.Min(brY, iy1);
        blX = MathF.Max(blX, ix0); blY = MathF.Min(blY, iy1);
        float topY = MathF.Max(tlY, trY), botY = MathF.Min(blY, brY);
        int n = 0;
        AddRect(rects, ref n, tlX, iy0, trX, topY);
        if (tlY < topY) AddRect(rects, ref n, ix0, tlY, tlX, topY);
        if (trY < topY) AddRect(rects, ref n, trX, trY, ix1, topY);
        AddRect(rects, ref n, ix0, topY, ix1, botY);
        AddRect(rects, ref n, blX, botY, brX, iy1);
        if (blY > botY) AddRect(rects, ref n, ix0, botY, blX, blY);
        if (brY > botY) AddRect(rects, ref n, brX, botY, ix1, brY);
        return n;
    }

    static void AddRect(Span<float> rects, ref int n, float ax0, float ay0, float ax1, float ay1)
    {
        rects[n * 4] = ax0; rects[n * 4 + 1] = ay0; rects[n * 4 + 2] = ax1; rects[n * 4 + 3] = ay1;
        n++;
    }

    // Dokulu kutu: SpriteFit'e gore Stretch tek quad / slice9 3x3 grid, Contain/Cover
    // tek quad (CPU rect/uv hesabi), Tile CPU grid. UI shader'in dokulu gecis
    // modu (USER.w<0) — sprite atlas sayfasindaysa kutu parcalari/metinle ayni
    // pipeline+doku, tek draw. Radius/border bu modda uygulanmaz (bilinen sinir).
    // fill gorunurse tint olarak carpilir (linear gradient baglamla; Tile'da karo
    // basina degil kutu bandina gore — desen uzerinde surekli gecis).
    const int TileCap = 256; // Tile modunda en fazla quad; asarsa karo buyutulur

    static SpriteSpace BuildSpriteSpace(Sprite s, bool flipX, bool flipY)
    {
        var sp = new SpriteSpace
        {
            LW = Math.Max(1, s.LogicalWidth), LH = Math.Max(1, s.LogicalHeight),
            U0 = 0f, US = 1f, V0 = 0f, VS = 1f,
        };
        if (s.IsRegion)
        {
            sp.U0 = s.U0; sp.US = s.U1 - s.U0;
            sp.V0 = s.V0; sp.VS = s.V1 - s.V0;
            sp.TX = s.OffX; sp.TY = s.OffY; sp.TW = Math.Max(1, s.W); sp.TH = Math.Max(1, s.H);
        }
        else { sp.TX = 0; sp.TY = 0; sp.TW = sp.LW; sp.TH = sp.LH; }
        sp.FlipX = flipX; sp.FlipY = flipY;
        if (flipX) sp.TX = sp.LW - sp.TX - sp.TW;
        if (flipY) sp.TY = sp.LH - sp.TY - sp.TH;
        return sp;
    }

    // Gorsel dolgu (Image Fill): kutunun ic dikdortgenine (border ici) yerlesir, yuvarlak koselere
    // tek-doku ImageClipShader ile kirpilir (2. texture sample YOK; duz kosede normal UiShader).
    void EmitFillImage(RenderQueue q, in Mat4 world, float x0, float y0, float x1, float y1,
        float rtl, float rtr, float rbr, float rbl, int layer)
    {
        var tex = fillImage?.Page;
        float w = x1 - x0, h = y1 - y0;
        if (tex == null || w <= 0f || h <= 0f || fillImageTint.a == 0)
            return;

        var sp = BuildSpriteSpace(fillImage, false, false);
        bool rounded = rtl > 0f || rtr > 0f || rbr > 0f || rbl > 0f;
        Material mat;
        if (rounded)
        {
            float ck = 1f;
            if (rtl + rtr > w) ck = MathF.Min(ck, w / (rtl + rtr));
            if (rbl + rbr > w) ck = MathF.Min(ck, w / (rbl + rbr));
            if (rtl + rbl > h) ck = MathF.Min(ck, h / (rtl + rbl));
            if (rtr + rbr > h) ck = MathF.Min(ck, h / (rtr + rbr));
            rtl *= ck; rtr *= ck; rbr *= ck; rbl *= ck;
            _cutOn = true;
            _cutCx = (x0 + x1) * 0.5f;
            _cutCy = (y0 + y1) * 0.5f;
            _cutFxp = new Vec4(w * 0.5f, h * 0.5f,
                UiPieces.PackRadiusPair(rtl, rtr),
                UiPieces.PackRadiusPair(rbl, rbr));
            mat = UiPieces.ImageClipMaterialFor(tex).ForBlend(BlendMode);
        }
        else
        {
            var baseMat = UiPieces.TexturedMaterial;
            baseMat.MainTexture = tex;
            baseMat.Shader = UiPieces.UiShader;
            mat = baseMat.ForBlend(BlendMode).ForEffects(Effects);
        }

        EndGradient();
        var col = fillImageTint;
        var user = UiPieces.TexturedUser;
        float tw = sp.LW, th = sp.LH;
        try
        {
            if (fillImageMode == ImageFillMode.Tile)
            {
                float sx = fillImageSize.x > 0f ? fillImageSize.x : 1f;
                float sy = fillImageSize.y > 0f ? fillImageSize.y : sx;
                float tileW = MathF.Max(1f, tw * sx), tileH = MathF.Max(1f, th * sy);
                int nx = (int)MathF.Ceiling(w / tileW) + 1, ny = (int)MathF.Ceiling(h / tileH) + 1;
                if (nx * ny > TileCap)
                {
                    float sc = MathF.Sqrt((float)(nx * ny) / TileCap);
                    tileW *= sc; tileH *= sc;
                }
                float ox = fillImageOffset.x % tileW; if (ox > 0f) ox -= tileW;
                float oy = fillImageOffset.y % tileH; if (oy > 0f) oy -= tileH;
                for (float ty = y0 + oy; ty < y1; ty += tileH)
                    for (float tx = x0 + ox; tx < x1; tx += tileW)
                        EmitSpriteCell(q, mat, world, in sp, 0f, 0f, tw, th, tx, ty, tx + tileW, ty + tileH,
                            x0, y0, x1, y1, col, col, false, user, layer);
                return;
            }

            float dw, dh;
            switch (fillImageMode)
            {
                case ImageFillMode.Stretch:
                    EmitSpriteCell(q, mat, world, in sp, 0f, 0f, tw, th, x0, y0, x1, y1,
                        x0, y0, x1, y1, col, col, false, user, layer);
                    return;
                case ImageFillMode.Contain:
                {
                    float k = MathF.Min(w / tw, h / th);
                    dw = tw * k; dh = th * k;
                    break;
                }
                case ImageFillMode.Custom:
                {
                    float sx = fillImageSize.x, sy = fillImageSize.y;
                    if (sx > 0f && sy > 0f) { dw = w * sx; dh = h * sy; }
                    else if (sx > 0f) { dw = w * sx; dh = dw * (th / tw); }
                    else if (sy > 0f) { dh = h * sy; dw = dh * (tw / th); }
                    else { dw = tw; dh = th; }
                    break;
                }
                default: // Cover
                {
                    float k = MathF.Max(w / tw, h / th);
                    dw = tw * k; dh = th * k;
                    break;
                }
            }
            float dx0 = x0 + (w - dw) * (fillImagePosition.x + 0.5f) + fillImageOffset.x;
            float dy0 = y0 + (h - dh) * (fillImagePosition.y + 0.5f) + fillImageOffset.y;
            EmitSpriteCell(q, mat, world, in sp, 0f, 0f, tw, th, dx0, dy0, dx0 + dw, dy0 + dh,
                x0, y0, x1, y1, col, col, false, user, layer);
        }
        finally
        {
            _cutOn = false;
        }
    }

    void EncodeTextured(RenderQueue q, in Mat4 world, float x0, float y0, float x1, float y1, int layer)
    {
        var tex = sprite.Page;
        if (tex == null)
            return;
        float cx0 = x0, cy0 = y0, cx1 = x1, cy1 = y1;
        if (spriteFillMethod != SpriteFillMethod.None)
        {
            float amt = Math.Clamp(spriteFillAmount, 0f, 1f);
            if (amt <= 0f)
                return;
            if (amt < 1f)
            {
                if (spriteFillMethod == SpriteFillMethod.Horizontal)
                {
                    float fw = (x1 - x0) * amt;
                    if (spriteFillFromEnd) cx0 = x1 - fw; else cx1 = x0 + fw;
                }
                else
                {
                    // Y-down uzayda baslangic = alt kenar (y1).
                    float fh = (y1 - y0) * amt;
                    if (spriteFillFromEnd) cy1 = y0 + fh; else cy0 = y1 - fh;
                }
            }
        }
        var sp = BuildSpriteSpace(sprite, spriteFlipX, spriteFlipY);
        var baseMat = UiPieces.TexturedMaterial;
        baseMat.MainTexture = tex; // TexView DrawMesh aninda yakalanir (paylasilan materyal deseni)
        baseMat.Shader = UiPieces.UiShader; // varyantlar ForBlend/ForEffects'te tabandan kopyalanir
        var mat = baseMat.ForBlend(BlendMode).ForEffects(Effects);
        bool isSdf = sprite.IsRegion && sprite.Kind == RegionKind.Sdf;
        var user = isSdf ? new Vec4(0f, 0.5f, 0f, 0f) : UiPieces.TexturedUser;
        Gradient tintGrad = isSdf && textFill.Visible ? textFill : fill;
        bool tinted = tintGrad.Visible;
        bool gh = tintGrad.IsHorizontal;
        if (tinted) BeginGradient(tintGrad); else EndGradient();
        Color cTop = tinted ? tintGrad.At(0f) : Color.White;
        Color cBot = tinted ? tintGrad.At(1f) : Color.White;

        if (spriteFit != SpriteFit.Stretch)
        {
            EncodeFitted(q, in world, x0, y0, x1, y1, cx0, cy0, cx1, cy1, in sp, mat, in user, cTop, cBot, gh, layer);
            EndGradient();
            return;
        }

        if (!sprite.HasBorder)
        {
            EmitSpriteCell(q, mat, world, in sp, 0f, 0f, sp.LW, sp.LH, x0, y0, x1, y1, cx0, cy0, cx1, cy1, cTop, cBot, gh, user, layer);
            EndGradient();
            return;
        }

        // 9-slice (kenarlar Sprite.Border: resmin import ayari): koseler doku-piksel boyutunda sabit, kenarlar/orta
        // gerilir; dilimler sigmazsa oranla kisilir (border cakisma kuraliyla ayni). Dilim sinirlari MANTIKSAL
        // piksel: trim'lenmis kenar hucreleri EmitSpriteCell'de dogal olarak bos kalir.
        float sl = sprite.BorderL, st = sprite.BorderT, sr = sprite.BorderR, sb = sprite.BorderB;
        if (spriteFlipX) (sl, sr) = (sr, sl); // aynalanmis uzayda kenarlar yer degistirir
        if (spriteFlipY) (st, sb) = (sb, st);
        float w = x1 - x0, h = y1 - y0;
        float kx = sl + sr > w ? w / (sl + sr) : 1f;
        float ky = st + sb > h ? h / (st + sb) : 1f;
        Span<float> xs = stackalloc float[4] { x0, x0 + sl * kx, x1 - sr * kx, x1 };
        Span<float> ys = stackalloc float[4] { y0, y0 + st * ky, y1 - sb * ky, y1 };
        float lx1 = Math.Clamp(sl, 0f, sp.LW), lx2 = Math.Clamp(sp.LW - sr, lx1, sp.LW);
        float ly1 = Math.Clamp(st, 0f, sp.LH), ly2 = Math.Clamp(sp.LH - sb, ly1, sp.LH);
        Span<float> lxs = stackalloc float[4] { 0f, lx1, lx2, sp.LW };
        Span<float> lys = stackalloc float[4] { 0f, ly1, ly2, sp.LH };
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                if (!spriteFillCenter && r == 1 && c == 1)
                    continue;
                EmitSpriteCell(q, mat, world, in sp, lxs[c], lys[r], lxs[c + 1], lys[r + 1],
                    xs[c], ys[r], xs[c + 1], ys[r + 1], cx0, cy0, cx1, cy1,
                    tinted ? FillAt(gh ? xs[c] : ys[r]) : Color.White,
                    tinted ? FillAt(gh ? xs[c + 1] : ys[r + 1]) : Color.White, gh, user, layer);
            }
        EndGradient();
    }

    // Sprite'in mantiksal uzayi + bolge uv'si + trim kutusu (EncodeTextured basinda bir kez kurulur).
    ref struct SpriteSpace
    {
        public float LW, LH;          // mantiksal boyut (texel)
        public float TX, TY, TW, TH;  // trim kutusu (mantiksal uzayda; pikseller yalniz burada)
        public float U0, US, V0, VS;  // trim kutusunun sayfa uv'si (v: V0+VS <-> ust kenar)
        public bool FlipX, FlipY;     // mantiksal uzay aynali (TX/TY zaten aynalanmis; uv ters okunur)
    }

    // Mantiksal dikdortgen [lx0,lx1]x[ly0,ly1] (y asagi) -> hedef [dx0,dx1]x[dy0,dy1] (lokal, y asagi) afin
    // eslemesi. Mantiksal aralik trim kutusuyla ve hedef aralik klip kutusuyla kesilir, uv kirpilmis
    // bolgeden orantiyla hesaplanir. Trimsiz sprite'ta (TX=0, TW=LW) kesme no-op -> eski cikti birebir.
    void EmitSpriteCell(RenderQueue q, Material mat, in Mat4 world, in SpriteSpace sp,
        float lx0, float ly0, float lx1, float ly1, float dx0, float dy0, float dx1, float dy1,
        float cx0, float cy0, float cx1, float cy1, Color c0, Color c1, bool gh, in Vec4 user, int layer)
    {
        if (lx1 <= lx0 || ly1 <= ly0 || dx1 <= dx0 || dy1 <= dy0)
            return;
        float sx = (dx1 - dx0) / (lx1 - lx0), sy = (dy1 - dy0) / (ly1 - ly0);
        // mantiksal kesme: trim kutusu + klip kutusunun mantiksal karsiligi
        float ax0 = MathF.Max(MathF.Max(lx0, sp.TX), lx0 + (cx0 - dx0) / sx);
        float ax1 = MathF.Min(MathF.Min(lx1, sp.TX + sp.TW), lx0 + (cx1 - dx0) / sx);
        float ay0 = MathF.Max(MathF.Max(ly0, sp.TY), ly0 + (cy0 - dy0) / sy);
        float ay1 = MathF.Min(MathF.Min(ly1, sp.TY + sp.TH), ly0 + (cy1 - dy0) / sy);
        if (ax1 <= ax0 || ay1 <= ay0)
            return;
        float qx0 = dx0 + (ax0 - lx0) * sx, qx1 = dx0 + (ax1 - lx0) * sx;
        float qy0 = dy0 + (ay0 - ly0) * sy, qy1 = dy0 + (ay1 - ly0) * sy;
        float fx0 = (ax0 - sp.TX) / sp.TW, fx1 = (ax1 - sp.TX) / sp.TW;
        float fy0 = (ay0 - sp.TY) / sp.TH, fy1 = (ay1 - sp.TY) / sp.TH;
        if (sp.FlipX) { fx0 = 1f - fx0; fx1 = 1f - fx1; }
        if (sp.FlipY) { fy0 = 1f - fy0; fy1 = 1f - fy1; }
        float u0 = sp.U0 + fx0 * sp.US, u1 = sp.U0 + fx1 * sp.US;
        float vTop = sp.V0 + (1f - fy0) * sp.VS; // ust kenar (ay0) <-> buyuk v
        float vBot = sp.V0 + (1f - fy1) * sp.VS;
        EmitQuad(q, mat, world, qx0, qy0, qx1, qy1, u0, vBot, u1, vTop, c0, c1, gh, user, layer);
    }

    // Contain/Cover/Tile yerlesimi (9-slice yok). Oran sprite'in MANTIKSAL boyutundan; hedef dikdortgen
    // kutuyla (Cover/Tile) ve trim'le EmitSpriteCell'de kesilir.
    void EncodeFitted(RenderQueue q, in Mat4 world, float x0, float y0, float x1, float y1,
        float cx0, float cy0, float cx1, float cy1,
        in SpriteSpace sp, Material mat, in Vec4 user, Color cTop, Color cBot, bool gh, int layer)
    {
        float w = x1 - x0, h = y1 - y0;
        float tw = sp.LW, th = sp.LH;
        switch (spriteFit)
        {
            case SpriteFit.Contain:
            {
                float k = MathF.Min(w / tw, h / th);
                float dw = tw * k, dh = th * k;
                float dx0 = x0 + (w - dw) * 0.5f, dy0 = y0 + (h - dh) * 0.5f;
                EmitSpriteCell(q, mat, world, in sp, 0f, 0f, tw, th, dx0, dy0, dx0 + dw, dy0 + dh, cx0, cy0, cx1, cy1, cTop, cBot, gh, user, layer);
                return;
            }
            case SpriteFit.Cover:
            {
                // Kutuyu dolduran olcek; tasan eksen klip ile simetrik kirpilir.
                float k = MathF.Max(w / tw, h / th);
                float dw = tw * k, dh = th * k;
                float dx0 = x0 + (w - dw) * 0.5f, dy0 = y0 + (h - dh) * 0.5f;
                EmitSpriteCell(q, mat, world, in sp, 0f, 0f, tw, th, dx0, dy0, dx0 + dw, dy0 + dh, cx0, cy0, cx1, cy1, cTop, cBot, gh, user, layer);
                return;
            }
            default: // Tile
            {
                int nx = (int)MathF.Ceiling(w / tw), ny = (int)MathF.Ceiling(h / th);
                if (nx * ny > TileCap)
                {
                    // Karo buyut: quad sayisi TileCap'e sigsin (desen olcegi degisir, patlama olmaz).
                    float s = MathF.Sqrt((float)(nx * ny) / TileCap);
                    tw *= s; th *= s;
                    nx = (int)MathF.Ceiling(w / tw); ny = (int)MathF.Ceiling(h / th);
                }
                // Karo sol-ustten dizilir; kismi karolar klip ile kesilir (dokunun sol/ust kismi gorunur).
                for (int r = 0; r < ny; r++)
                {
                    float ty0 = y0 + r * th;
                    for (int c = 0; c < nx; c++)
                    {
                        float tx0 = x0 + c * tw;
                        EmitSpriteCell(q, mat, world, in sp, 0f, 0f, sp.LW, sp.LH, tx0, ty0, tx0 + tw, ty0 + th,
                            cx0, cy0, cx1, cy1, cTop, cBot, gh, user, layer);
                    }
                }
                return;
            }
        }
    }
    // Lokal-uzay dikdortgenini world matrisiyle tek instanced quad'a cevirir.
    // c0/c1 gradient EKSENI boyunca renkler (gradH=false: ust/alt, true: sol/sag).
    // Gradient baglami aktifse c0/c1/gradH yok sayilir: kose renkleri GradT'den
    // orneklenir, ara duraklarda quad eksen boyunca duraklarda bolunur (capraz yonde
    // ara durak yok — Gradient.MidStops). Klip penceresi varsa quad kirpilir:
    // UV lineer remap (SDF parca ornekleme orantili kalir) + kose renkleri banda lerp'lenir.
    void EmitQuad(RenderQueue q, Material mat, in Mat4 world,
        float qx0, float qy0, float qx1, float qy1,
        float u0, float v0, float u1, float v1,
        Color c0, Color c1, bool gradH, in Vec4 user, int layer)
    {
        if (qx1 <= qx0 || qy1 <= qy0)
            return;
        if (!_gcActive)
        {
            // Kose sirasi: BL, BR, TR, TL (tint0..3, ust kenar uv.y=1).
            if (gradH) EmitQuadCore(q, mat, in world, qx0, qy0, qx1, qy1, u0, v0, u1, v1, c0, c1, c1, c0, in user, layer);
            else EmitQuadCore(q, mat, in world, qx0, qy0, qx1, qy1, u0, v0, u1, v1, c1, c1, c0, c0, in user, layer);
            return;
        }
        int mids = _gc.MidStops; // capraz yonde hep 0 (Gradient.MidStops)
        if (mids == 0)
        {
            EmitGradPart(q, mat, in world, qx0, qy0, qx1, qy1, qx0, qy0, qx1, qy1, u0, v0, u1, v1, in user, layer);
            return;
        }
        // Eksenel: durak cizgileri kutu bandindan lokale (hucrelerle ayni ifade: x0 + t*w).
        bool h = _gc.IsHorizontal;
        float a0 = h ? qx0 : qy0, a1 = h ? qx1 : qy1;
        float org = h ? _gcX0 : _gcY0, span = h ? 1f / _gcInvW : 1f / _gcInvH;
        float cur = a0;
        for (int i = 0; i < mids; i++)
        {
            float s = org + Math.Clamp(_gc.MidPos(i), 0f, 1f) * span;
            if (s <= cur || s >= a1)
                continue;
            if (h) EmitGradPart(q, mat, in world, qx0, qy0, qx1, qy1, cur, qy0, s, qy1, u0, v0, u1, v1, in user, layer);
            else EmitGradPart(q, mat, in world, qx0, qy0, qx1, qy1, qx0, cur, qx1, s, u0, v0, u1, v1, in user, layer);
            cur = s;
        }
        if (h) EmitGradPart(q, mat, in world, qx0, qy0, qx1, qy1, cur, qy0, a1, qy1, u0, v0, u1, v1, in user, layer);
        else EmitGradPart(q, mat, in world, qx0, qy0, qx1, qy1, qx0, cur, qx1, a1, u0, v0, u1, v1, in user, layer);
    }

    // (fx0..fy1) tam quad'in (sx0..sy1) alt dikdortgeni: uv orantili alt pencere,
    // kose renkleri gradient baglamindan. v1 <-> ust, v0 <-> alt.
    void EmitGradPart(RenderQueue q, Material mat, in Mat4 world,
        float fx0, float fy0, float fx1, float fy1,
        float sx0, float sy0, float sx1, float sy1,
        float u0, float v0, float u1, float v1, in Vec4 user, int layer)
    {
        if (sx1 <= sx0 || sy1 <= sy0)
            return;
        if (sx0 != fx0 || sx1 != fx1)
        {
            float iw = 1f / (fx1 - fx0), du = u1 - u0;
            float t0 = (sx0 - fx0) * iw, t1 = (sx1 - fx0) * iw;
            u1 = u0 + du * t1;
            u0 += du * t0;
        }
        if (sy0 != fy0 || sy1 != fy1)
        {
            float ih = 1f / (fy1 - fy0);
            float t0 = (sy0 - fy0) * ih, t1 = (sy1 - fy0) * ih;
            float dv = v0 - v1;
            float nv1 = v1 + dv * t0, nv0 = v1 + dv * t1;
            v1 = nv1; v0 = nv0;
        }
        Color cTL = _gc.AtExtrapolated(GradT(sx0, sy0)), cTR = _gc.AtExtrapolated(GradT(sx1, sy0));
        Color cBR = _gc.AtExtrapolated(GradT(sx1, sy1)), cBL = _gc.AtExtrapolated(GradT(sx0, sy1));
        EmitQuadCore(q, mat, in world, sx0, sy0, sx1, sy1, u0, v0, u1, v1, cBL, cBR, cTR, cTL, in user, layer);
    }

    void EmitQuadCore(RenderQueue q, Material mat, in Mat4 world,
        float qx0, float qy0, float qx1, float qy1,
        float u0, float v0, float u1, float v1,
        Color cBL, Color cBR, Color cTR, Color cTL, in Vec4 user, int layer)
    {
        if (_hasClip)
        {
            float nx0 = MathF.Max(qx0, _clX0), ny0 = MathF.Max(qy0, _clY0);
            float nx1 = MathF.Min(qx1, _clX1), ny1 = MathF.Min(qy1, _clY1);
            if (nx1 <= nx0 || ny1 <= ny0)
                return;
            if (nx0 != qx0 || nx1 != qx1)
            {
                float iw = 1f / (qx1 - qx0), du = u1 - u0;
                float t0 = (nx0 - qx0) * iw, t1 = (nx1 - qx0) * iw;
                u1 = u0 + du * t1;
                u0 += du * t0;
                Color tl = LerpC(cTL, cTR, t0), tr = LerpC(cTL, cTR, t1);
                Color bl = LerpC(cBL, cBR, t0), br = LerpC(cBL, cBR, t1);
                cTL = tl; cTR = tr; cBL = bl; cBR = br;
                qx0 = nx0; qx1 = nx1;
            }
            if (ny0 != qy0 || ny1 != qy1)
            {
                // v1 <-> qy0 (ust), v0 <-> qy1 (alt) — Mesh.Quad y-down uv duzeni.
                float ih = 1f / (qy1 - qy0);
                float t0 = (ny0 - qy0) * ih, t1 = (ny1 - qy0) * ih;
                float dv = v0 - v1;
                float nv1 = v1 + dv * t0, nv0 = v1 + dv * t1;
                v1 = nv1; v0 = nv0;
                Color tl = LerpC(cTL, cBL, t0), bl = LerpC(cTL, cBL, t1);
                Color tr = LerpC(cTR, cBR, t0), br = LerpC(cTR, cBR, t1);
                cTL = tl; cBL = bl; cTR = tr; cBR = br;
                qy0 = ny0; qy1 = ny1;
            }
        }
        Mat4 m = world;
        float cx = (qx0 + qx1) * 0.5f, cy = (qy0 + qy1) * 0.5f;
        float sx = qx1 - qx0, sy = qy1 - qy0;
        if (world.m[1] == 0f && world.m[4] == 0f && world.m[2] == 0f && world.m[6] == 0f
            && world.m[3] == 0f && world.m[7] == 0f && world.m[15] == 1f)
        {
            // Eksen-hizali: komsu quad'larin ORTAK kenari GPU'da merkez±boyut/2 olarak ayri
            // ayri hesaplanir; bit-esit cikmazsa alt-piksel izgarasinda farkli hucreye dusup
            // 1px boslukbirakir. Koseleri dunya uzayinda 2^-10 izgaraya oturtunca merkez/boyut
            // toplamlari float'ta TAM olur -> ayni lokal kenar iki quad'da ayni biti verir.
            float wx0 = Snap(world.m[0] * qx0 + world.m[12]), wx1 = Snap(world.m[0] * qx1 + world.m[12]);
            float wy0 = Snap(world.m[5] * qy0 + world.m[13]), wy1 = Snap(world.m[5] * qy1 + world.m[13]);
            m.m[0] = wx1 - wx0; m.m[5] = wy1 - wy0;
            m.m[12] = (wx0 + wx1) * 0.5f; m.m[13] = (wy0 + wy1) * 0.5f;
        }
        else
        {
            m.m[12] += m.m[0] * cx + m.m[4] * cy;
            m.m[13] += m.m[1] * cx + m.m[5] * cy;
            m.m[14] += m.m[2] * cx + m.m[6] * cy;
            m.m[15] += m.m[3] * cx + m.m[7] * cy;
            m.m[0] *= sx; m.m[1] *= sx; m.m[2] *= sx; m.m[3] *= sx;
            m.m[4] *= sy; m.m[5] *= sy; m.m[6] *= sy; m.m[7] *= sy;
        }
        // LOCALUV penceresi: _cutOn acikken kutu merkezine gore px (y-up, ShadowCut/ImageClip);
        // degilse parcanin kutu icindeki 0..1 penceresi (.fx zinciri).
        Vec4 fxRect;
        Vec4 fxp;
        if (_cutOn)
        {
            fxRect = new Vec4(qx0 - _cutCx, _cutCy - qy1, sx, sy);
            fxp = _cutFxp;
        }
        else
        {
            fxRect = new Vec4((qx0 - _fxX0) * _fxInvW, (_fxY1 - qy1) * _fxInvH, sx * _fxInvW, sy * _fxInvH);
            fxp = _fxOverrideOn ? _fxOverride : FxParams;
        }
        // tint koseleri uv uzayinda: 0=BL 1=BR 2=TR 3=TL (ust kenar = uv.y=1)
        q.DrawMesh(Mesh.Quad(), mat, in m, cBL, cBR, cTR, cTL, in user, in fxp, in fxRect, u0, v0, u1, v1, layer);
    }

    const float SnapGrid = 1024f; // 2^10: |deger| < 8192 iken izgara toplamlari tam

    static float Snap(float v) => MathF.Round(v * SnapGrid) * (1f / SnapGrid);

    static Color LerpC(Color a, Color b, float t) => new(
        (byte)(a.r + (b.r - a.r) * t),
        (byte)(a.g + (b.g - a.g) * t),
        (byte)(a.b + (b.b - a.b) * t),
        (byte)(a.a + (b.a - a.a) * t));

    // Gradient KUTU bandina gore, eksen yonune uygun koordinattan (katmandan
    // bagimsiz — parca sinirlari dikissiz). c = dikeyde y, yatayda x.
    Color FillAt(float c)
        => fill.IsHorizontal
            ? fill.At((c + pivot.x * _rw) / _rw)
            : fill.At((c + pivot.y * _rh) / _rh);

    Color BorderAt(float c)
        => borderFill.IsHorizontal
            ? borderFill.At((c + pivot.x * _rw) / _rw)
            : borderFill.At((c + pivot.y * _rh) / _rh);
}



// Stage layout sistemi: kirli kutu kuyrugu ve stil transition tick'i.
internal sealed class LayoutSystem
{
    LayoutBox[] _queue = new LayoutBox[32];
    int _count;

    // Gecisteki kutular (stil transition): yalniz bunlar tick'lenir; biten/yok edilen duser.
    LayoutBox[] _trans = new LayoutBox[8];
    int _transCount;

    internal void AddTransition(LayoutBox b)
    {
        for (int i = 0; i < _transCount; i++)
            if (ReferenceEquals(_trans[i], b))
                return;
        if (_transCount == _trans.Length) Array.Resize(ref _trans, _transCount * 2);
        _trans[_transCount++] = b;
    }

    void TickTransitions(float dt)
    {
        int w = 0;
        for (int i = 0; i < _transCount; i++)
        {
            var b = _trans[i];
            bool keep = b != null && !b._destroyed && b.TickTransition(dt);
            if (keep)
                _trans[w++] = b;
        }
        for (int i = w; i < _transCount; i++)
            _trans[i] = null;
        _transCount = w;
    }

    internal void Queue(LayoutBox b)
    {
        if (_count == _queue.Length) Array.Resize(ref _queue, _count * 2);
        _queue[_count++] = b;
    }

    public void Sync(Scene scene) { } // layout dis veri yazmaz

    // Pull'un kacirdigi (o frame kimsenin okumadigi) kirli kutulari cozer.
    // FitScreen kutular kuyrukta KALIR (ekran boyutu degisimi izlensin).
    public void AfterUpdate()
    {
        if (_transCount > 0)
            TickTransitions(Time.deltaTime);
        int n = _count;
        if (n == 0)
            return;
        for (int i = 0; i < n; i++)
        {
            var b = _queue[i];
            _queue[i] = null;
            if (b == null || b._destroyed)
                continue;
            b._queued = false;
            if (b.Visible && b.IsEntered)
            {
                b.ResolveIfDirty();
                if (b.TracksViewport)
                    b.QueueSweep();
            }
        }
        // Sweep sirasinda eklenenler (re-queue dahil) sona yazildi; basa kaydir.
        int w = 0;
        for (int i = n; i < _count; i++)
        {
            _queue[w++] = _queue[i];
            _queue[i] = null;
        }
        _count = w;
    }

    public void BeginRender(Scene scene, RenderQueue queue) { }

    public void EndRender(Scene scene, RenderQueue queue) { }
}
