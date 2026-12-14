using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace DigitoyEngine;

// VERI BAGLAMA (pull modeli) — docs/engine-notes.md "BINDING".
//   Modul  = BindingContext'ten tureyen component: saf mantik + veri, gorseli bilmez. Public alanlari, public
//            property'leri (hesaplanan degerler), List<T> alanlari ve enum/bool durumlari alt agacin KAYNAGIDIR.
//            Model baska bir nesneyse SetModel(obj) (liste satiri, kacis yolu). Yol ic ice olabilir ("Me.Money").
//   Hedef  = component alani; sahnede yan prop "<alan>@bind: <yol>[|<bicim>]" (@loc ile ayni mekanizma, kayit
//            component'in _bind zincirinde). Sema alanlari (ic ice "Fill.Color"), public get/set property'ler
//            (MovieClip.Label), pseudo "Active"/"Enabled".
//   Yayilim: abonelik YOK. Her frame Scene'in Sync fazinda BindingSystem kayitlari gezer: degeri okur (BindValue,
//            alloc'suz; long kayipsiz), oncekiyle kiyaslar, farkliysa hedefe yazar; sweep sonunda dokunulan component
//            basina TEK OnValidate. Kapali alt agac uyur (yalniz kendi Active'ini baglayan kayit calisir).
//   Iki yon: [BindTwoWay] hedef (giris kontrolu) kullanici eliyle degistiyse kaynaga geri yazilir; ayni frame'de
//            kaynak da degistiyse kaynak kazanir.
//   Bicim:   "|number:short", "|time:remaining", "|cap"... = LocFormat sozlugu (ceviriyle ayni dil). time:* her saniye,
//            tum bicimler dil degisince yeniden uretilir. Enum/bool → string hedefe ad olarak yazilir.
//   Durum → MovieClip: klibin Label'i enum/bool/string alana baglanir (segment oynar, durur); tetik = ctx.Fire("Ad").
//   Context cozumu: hiyerarside yukari ilk BindingContext. Global/sozluk/serbest metin yolu YOK.
//   Animasyon alt sistemiyle ORTAK HICBIR SEY YOK (AnimValue/AnimRegistry kullanilmaz).

// Public uye binding listesine girmesin (ayar alani, ic durum).
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HideInBindAttribute : Attribute
{
}

// Giris kontrolu alani (Toggle.IsOn gibi): bag iki yonludur, kullanici degistirince kaynaga geri yazilir.
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class BindTwoWayAttribute : Attribute
{
}

// Liste elemani kimligi: ListBinding ayni anahtarli elemani ayni gorunumde tutar (Enter tetigi yeniden atilmaz).
public interface IListKey
{
    long ListKey { get; }
}

public enum BindType : byte
{
    Null,     // deger yok (null referans): yazilmaz, son deger kalir
    Int,      // I  (int/long/short/byte/enum — long kayipsiz)
    Float,    // F  (float/double)
    Bool,     // I  (0/1)
    String,   // Ref (icerik kiyasi)
    Vec2, Vec3, Vec4, Color, // V
    Object,   // Ref (referans kiyasi; asset, liste, sinif)
}

// Alloc'suz deger tasiyici: kaynak okur, kayit son degerle kiyaslar, hedef yazicisi tipli alir.
public struct BindValue
{
    public BindType Type;
    public long I;
    public double F;
    public Vec4 V;
    public object Ref;

    public static BindValue Null => default;
    public static BindValue Int(long v) => new() { Type = BindType.Int, I = v };
    public static BindValue Float(double v) => new() { Type = BindType.Float, F = v };
    public static BindValue Bool(bool v) => new() { Type = BindType.Bool, I = v ? 1 : 0 };
    public static BindValue Str(string v) => v == null ? Null : new() { Type = BindType.String, Ref = v };
    public static BindValue Vec(Vec2 v) => new() { Type = BindType.Vec2, V = new Vec4(v.x, v.y, 0, 0) };
    public static BindValue Vec(Vec3 v) => new() { Type = BindType.Vec3, V = new Vec4(v.x, v.y, v.z, 0) };
    public static BindValue Vec(Vec4 v) => new() { Type = BindType.Vec4, V = v };
    public static BindValue Col(Color c) => new() { Type = BindType.Color, V = new Vec4(c.r, c.g, c.b, c.a) };
    public static BindValue Obj(object o) => o == null ? Null : new() { Type = BindType.Object, Ref = o };

    // Sayi -> string invariant. DE_AOT: corelib'de CultureInfo yok; ToString() zaten invariant + shortest-roundtrip (PlayerPrefs ile ayni).
#if DE_AOT
    static string FmtI(long v) => v.ToString();
    static string FmtF(double v) => v.ToString();
#else
    static string FmtI(long v) => v.ToString(CultureInfo.InvariantCulture);
    static string FmtF(double v) => v.ToString("R", CultureInfo.InvariantCulture);
#endif

    public readonly bool Same(in BindValue o)
    {
        if (Type != o.Type) return false;
        switch (Type)
        {
            case BindType.Null: return true;
            case BindType.Int:
            case BindType.Bool: return I == o.I;
            case BindType.Float: return F == o.F;
            case BindType.String: return string.Equals((string)Ref, (string)o.Ref, StringComparison.Ordinal);
            case BindType.Vec2: case BindType.Vec3: case BindType.Vec4: case BindType.Color:
                return V.x == o.V.x && V.y == o.V.y && V.z == o.V.z && V.w == o.V.w;
            default: return ReferenceEquals(Ref, o.Ref);
        }
    }

    public readonly Vec2 ToVec2() => new(V.x, V.y);
    public readonly Vec3 ToVec3() => new(V.x, V.y, V.z);
    public readonly Color ToColor() => new((byte)V.x, (byte)V.y, (byte)V.z, (byte)V.w);

    // Bicimleyiciye kutulu deger (yalniz degisiklikte: alloc kabul).
    public readonly object Box() => Type switch
    {
        BindType.Int => I,
        BindType.Float => F,
        BindType.Bool => I != 0,
        BindType.String => Ref,
        BindType.Null => null,
        _ => Ref,
    };

    // Hedef turune donusum: sayi↔sayi↔bool, sayi/bool→string (invariant); string/vektor/referans yalniz kendine.
    // Yalniz degisiklikte cagrilir (string uretimi o zaman alloc eder, kabul).
    public readonly bool TryConvert(BindType dst, out BindValue r)
    {
        r = this;
        if (dst == Type) return true;
        switch (dst)
        {
            case BindType.Int:
                if (Type == BindType.Float) { r = Int((long)F); return true; }
                if (Type == BindType.Bool) { r = Int(I); return true; }
                return false;
            case BindType.Float:
                if (Type == BindType.Int || Type == BindType.Bool) { r = Float(I); return true; }
                return false;
            case BindType.Bool:
                if (Type == BindType.Int) { r = Bool(I != 0); return true; }
                if (Type == BindType.Float) { r = Bool(F != 0); return true; }
                if (Type == BindType.String) { r = Bool(!string.IsNullOrEmpty((string)Ref)); return true; }
                if (Type == BindType.Object) { r = Bool(Ref != null); return true; }
                return false;
            case BindType.String:
                if (Type == BindType.Int) { r = Str(FmtI(I)); return true; }
                if (Type == BindType.Float) { r = Str(FmtF(F)); return true; }
                if (Type == BindType.Bool) { r = Str(I != 0 ? "true" : "false"); return true; }
                return false;
            default:
                return false;
        }
    }

    public override readonly string ToString() => Type switch
    {
        BindType.Int => FmtI(I),
        BindType.Float => FmtF(F),
        BindType.Bool => I != 0 ? "true" : "false",
        BindType.String => (string)Ref,
        BindType.Null => "null",
        _ => Ref?.ToString() ?? V.ToString(),
    };
}

// (model tipi, yol) → tipli okuyucu (+ istege bagli yazici). Kurulum bir kez (reflection), sicak yolda delegate.
public sealed class BindSource
{
    public string Path;
    public BindType Type;
    public Type OwnerType;
    public Type ValueType;
    public bool IsList;          // IList kaynagi (ListBinding icin); deger baglari bunu atlar
    public bool IsProperty;      // yaprak property (kod): edit modunda okunmaz
    public Func<object, BindValue> Get;
    internal FieldInfo[] Chain;
    internal PropertyInfo Leaf;
    internal Func<object, object> Root;  // "Me.Money": once kok property okunur, zincir onun uzerinde
    Action<object, BindValue> _set;
    bool _setTried;

    public bool IsEnum => ValueType != null && ValueType.IsEnum;

    // Iki yonlu bag yazicisi (tembel; yazilamayan kaynak → null).
    public Action<object, BindValue> Set
    {
        get
        {
            if (!_setTried)
            {
                _setTried = true;
                bool writable = !IsList && (Leaf == null
                    ? Chain != null && Chain.Length > 0 && !Chain[Chain.Length - 1].IsInitOnly
                    : Leaf.SetMethod != null && Leaf.SetMethod.IsPublic);
                if (writable)
                {
                    var inner = BindingSystem.BuildSourceSetter(ValueType, Chain, Leaf);
                    var root = Root;
                    if (inner != null && root != null)
                        _set = (o, v) => { var m = root(o); if (m != null) inner(m, v); };
                    else
                        _set = inner;
                }
            }
            return _set;
        }
    }

    public override string ToString() => OwnerType?.Name + "." + Path;
}

// (component tipi, yol) → tipli yazici. Sema alanlari (ic ice), public get/set property'ler, pseudo Active/Enabled.
public sealed class BindTarget
{
    public string Path;
    public BindType Type;
    public Type OwnerType;
    public Type ValueType;
    public bool Pseudo;          // Active/Enabled: OnValidate bildirimi yok
    public bool TwoWay;          // [BindTwoWay]: Get dolu, kullanici degisimi kaynaga doner
    public Action<Component, BindValue> Set;
    public Func<Component, BindValue> Get;
    public override string ToString() => OwnerType?.Name + "." + Path;
}

// MODUL TABANI. Alt agactaki "@bind" kayitlari en yakin BindingContext'i bulur; modeli = Model ?? this.
// Turetilen modul (DailyBonusModule : BindingContext) public alan/property/List yayinlar, gorsel bilmez.
// SetModel: baska bir nesneyi kapsam yapar (ListBinding satiri; kacis yolu). Fire: tek atimlik tetik.
[AddComponentMenu("Data/Binding Context")]
public class BindingContext : Component
{
    [NonSerialized, HideInBind] public object Model; // null = modulun kendisi

    public void SetModel(object model) => Model = model;

    internal object Current() => Model ?? this;

    // Alt agactaki kliplerde ayni adli label segmenti oynar, bitince durum label'ina doner. Cocuk modullerin
    // alt agacina GIRMEZ (her modul kendi tetigini atar).
    public void Fire(string trigger) => Bindings.Fire(transform, trigger);
}

// Bir hedef alanin bagi: component'in _bind zincirinde (@loc ile ayni), sahneye ait BindingSystem tarafindan suruler.
public sealed class BindRecord
{
    internal Component Owner;
    internal string TargetPath;   // "Text", "Fill.Color", "Active", "Label"
    internal string SourcePath;   // "Money", "Me.Money", "State"
    internal string Format;       // null ya da "number:short" (yalniz string hedef)
    internal BindRecord Next;     // ayni component'in diger baglari
    internal int Slot = -1;       // BindingSystem dizisi (swap-remove)

    // calisma zamani
    internal BindTarget Prop;
    internal BindingContext Ctx;
    internal object Model;
    internal BindSource Src;
    internal BindValue Last;      // son okunan kaynak degeri
    internal BindValue LastOut;   // hedefe son yazilan (iki yon kiyasi, hedef turunde)
    internal bool HasLast;
    internal bool TimeFmt;        // "time:*": kaynak degismese de saniye basinda yeniden
    internal long NowSeen;
    internal int LocSeen = -1;
    internal int StructSeen = -1;

    public string Target => TargetPath;
    public string Source => SourcePath;
    public string Fmt => Format;
    public string Spec => Format == null ? SourcePath : SourcePath + "|" + Format;
    public bool IsResolved => Src != null && Prop != null;
    public Component OwnerComponent => Owner;
}

// Bag kayit API'si (Localize ile simetrik): "<alan>@bind: <yol>[|<bicim>]".
public static class Bindings
{
    public const string PropSuffix = "@bind";

    // "Text@bind" -> "Text"; bag prop'u degilse null.
    public static string BindPropField(string propName)
        => propName != null && propName.Length > PropSuffix.Length && propName.EndsWith(PropSuffix, StringComparison.Ordinal)
            ? propName.Substring(0, propName.Length - PropSuffix.Length) : null;

    // "yol|bicim" → (yol, bicim|null). Bos yol → false.
    public static bool Split(string spec, out string path, out string format)
    {
        path = null; format = null;
        if (string.IsNullOrEmpty(spec))
            return false;
        int bar = spec.IndexOf('|');
        if (bar < 0) { path = spec.Trim(); }
        else
        {
            path = spec.Substring(0, bar).Trim();
            format = spec.Substring(bar + 1).Trim();
            if (format.Length == 0) format = null;
        }
        return path.Length > 0;
    }

    // Hedef alani kaynaga baglar (ayni alan tekrar → kayit guncellenir). Deger ilk Sync'te yazilir.
    public static BindRecord Bind(Component c, string targetPath, string spec)
    {
        if (c == null || string.IsNullOrEmpty(targetPath) || !Split(spec, out var src, out var fmt))
            return null;
        var sys = c._gameObject?._scene?.GetSystem<BindingSystem>();
        if (sys == null)
            return null;
        var b = Find(c, targetPath);
        if (b == null)
        {
            b = new BindRecord { Owner = c, TargetPath = targetPath, Next = c._bind };
            c._bind = b;
            sys.Add(b);
        }
        b.SourcePath = src;
        b.Format = fmt;
        b.TimeFmt = fmt != null && fmt.StartsWith("time", StringComparison.Ordinal);
        b.Src = null; b.Model = null; b.HasLast = false; b.Prop = null; b.Ctx = null; b.StructSeen = -1;
        return b;
    }

    public static BindRecord Find(Component c, string targetPath)
    {
        for (var b = c?._bind; b != null; b = b.Next)
            if (string.Equals(b.TargetPath, targetPath, StringComparison.Ordinal))
                return b;
        return null;
    }

    public static string SpecOf(Component c, string targetPath) => Find(c, targetPath)?.Spec;

    // Kaynak turu hedefe yazilabilir mi (BindValue.TryConvert ile ayni tablo; editor/RPC on-dogrulamasi).
    public static bool Compatible(BindType src, BindType dst)
    {
        if (src == dst) return true;
        return dst switch
        {
            BindType.Int => src is BindType.Float or BindType.Bool,
            BindType.Float => src is BindType.Int or BindType.Bool,
            BindType.Bool => src is BindType.Int or BindType.Float or BindType.String or BindType.Object,
            BindType.String => src is BindType.Int or BindType.Float or BindType.Bool,
            _ => false,
        };
    }

    public static int CountOf(Component c)
    {
        int n = 0;
        for (var b = c?._bind; b != null; b = b.Next) n++;
        return n;
    }

    // Tek alanin bagini cozer; alanin mevcut degerine dokunmaz. Bag yoksa false.
    public static bool Unbind(Component c, string targetPath)
    {
        BindRecord prev = null;
        for (var b = c?._bind; b != null; prev = b, b = b.Next)
        {
            if (!string.Equals(b.TargetPath, targetPath, StringComparison.Ordinal))
                continue;
            if (prev == null) c._bind = b.Next; else prev.Next = b.Next;
            c._gameObject?._scene?.GetSystem<BindingSystem>()?.Remove(b);
            return true;
        }
        return false;
    }

    // Component olurken (Scene.Destroy*Now): kayitlar sistemden duser — sizmaz, ALC reload'da tip tutulmaz.
    internal static void UnbindAll(Component c)
    {
        var sys = c._gameObject?._scene?.GetSystem<BindingSystem>();
        for (var b = c._bind; b != null; b = b.Next)
            sys?.Remove(b);
        c._bind = null;
    }

    // Instantiate: klonun ayni alanlari ayni yola baglanir.
    internal static void CopyBindings(Component src, Component dst)
    {
        var sys = dst._gameObject?._scene?.GetSystem<BindingSystem>();
        for (var b = src._bind; b != null; b = b.Next)
        {
            var nb = new BindRecord { Owner = dst, TargetPath = b.TargetPath, SourcePath = b.SourcePath, Format = b.Format, TimeFmt = b.TimeFmt, Next = dst._bind };
            dst._bind = nb;
            sys?.Add(nb);
        }
    }

    // Tetik: root alt agacindaki MovieClip'lerde "trigger" adli label segmenti. Cocuk BindingContext'li GO'larda durur.
    // Donus: etiketi tanıyip segmenti baslatan klip sayisi (0 = kimse tepki vermedi).
    public static int Fire(Transform root, string trigger)
    {
        if (root == null || string.IsNullOrEmpty(trigger))
            return 0;
        var go = root._gameObject;
        if (go == null || go.IsDestroyed)
            return 0;
        int hit = 0;
        int n = go.ComponentCount;
        for (int i = 0; i < n; i++)
            if (go.ComponentAt(i) is MovieClip mc && !mc._destroyed && mc.Trigger(trigger))
                hit++;
        for (var t = root.FirstChild; t != null; t = t.NextSibling)
        {
            var cg = t._gameObject;
            if (cg == null || cg.IsDestroyed || cg.GetComponent<BindingContext>() != null)
                continue;
            hit += Fire(t, trigger);
        }
        return hit;
    }

    // Fire ile ayni yuruyus: alt agacta "trigger" segmenti hala oynayan klip var mi (ListBinding Exit bekler).
    public static bool IsTriggerActive(Transform root, string trigger)
    {
        if (root == null || string.IsNullOrEmpty(trigger))
            return false;
        var go = root._gameObject;
        if (go == null || go.IsDestroyed)
            return false;
        int n = go.ComponentCount;
        for (int i = 0; i < n; i++)
            if (go.ComponentAt(i) is MovieClip mc && !mc._destroyed && mc.IsTriggerActive(trigger))
                return true;
        for (var t = root.FirstChild; t != null; t = t.NextSibling)
        {
            var cg = t._gameObject;
            if (cg == null || cg.IsDestroyed || cg.GetComponent<BindingContext>() != null)
                continue;
            if (IsTriggerActive(t, trigger))
                return true;
        }
        return false;
    }
}

// Sahne-sahipli sistem (GetSystem<BindingSystem>()): kayit dizisi, model kaynak / hedef tablolari
// (instance cache — statik tip cache yasagi; sahneyle olur, ALC guvenli).
public sealed class BindingSystem : ISceneSystem
{
    BindRecord[] _recs = new BindRecord[64];
    int _count;
    ListBinding[] _lists = new ListBinding[8];
    int _listCount;
    readonly Dictionary<Type, BindSource[]> _sources = new();
    readonly Dictionary<Type, BindTarget[]> _targets = new();
    readonly Dictionary<Type, (int Ver, BindingContext Ctx)> _found = new();
    internal int _version; // hiyerarsi/kapsam degisti: kayitlar context'i yeniden cozer (Scene._structureVersion'a ek)

    // Sweep'te yazilan component'ler: sonunda tekil OnValidate (kendi dedupe'u; anim bildirimi degil).
    Component[] _touched = new Component[32];
    int _touchedCount;
    readonly HashSet<Component> _touchedSet = new();

    public int ActiveCount => _count;
    public int ListCount => _listCount;

    // Hiyerarsi elle degisti / kapsam tasindi: tum kayitlar context'i yeniden bulur.
    public void Invalidate() => _version++;

    internal void Add(BindRecord b)
    {
        if (b.Slot >= 0)
            return;
        if (_count == _recs.Length) Array.Resize(ref _recs, _count * 2);
        b.Slot = _count;
        _recs[_count++] = b;
    }

    internal void Remove(BindRecord b)
    {
        int i = b.Slot;
        if (i < 0)
            return;
        int last = --_count;
        _recs[i] = _recs[last];
        _recs[i].Slot = i;
        _recs[last] = null;
        b.Slot = -1;
    }

    internal void Register(ListBinding b)
    {
        if (b._slot >= 0)
            return;
        if (_listCount == _lists.Length) Array.Resize(ref _lists, _listCount * 2);
        b._slot = _listCount;
        _lists[_listCount++] = b;
    }

    internal void Unregister(ListBinding b)
    {
        int i = b._slot;
        if (i < 0)
            return;
        int last = --_listCount;
        _lists[i] = _lists[last];
        _lists[i]._slot = i;
        _lists[last] = null;
        b._slot = -1;
    }

    internal void Touch(Component c)
    {
        if ((c._flags & LifecycleFlags.Validate) == 0)
            return; // OnValidate override'i yok: bildirim gereksiz
        if (!_touchedSet.Add(c))
            return;
        if (_touchedCount == _touched.Length) Array.Resize(ref _touched, _touchedCount * 2);
        _touched[_touchedCount++] = c;
    }

    // Hiyerarside yukari ilk canli BindingContext (self dahil).
    public static BindingContext FindContext(Transform t)
    {
        for (; t != null; t = t.parent)
        {
            var go = t._gameObject;
            if (go == null) continue;
            var c = go.GetComponent<BindingContext>();
            if (c != null && !c._destroyed)
                return c;
        }
        return null;
    }

    // Kacis yolu: sahnedeki ilk T modulu (yapi degismedikce onbellekli). Inspector surukle-birak referansi yerine.
    public T Find<T>(Scene scene) where T : BindingContext
    {
        int ver = scene._structureVersion;
        if (_found.TryGetValue(typeof(T), out var e) && e.Ver == ver && e.Ctx != null && !e.Ctx._destroyed)
            return (T)e.Ctx;
        T r = null;
        for (int i = 0; i < scene.RootCount && r == null; i++)
            r = scene.GetRoot(i).GetComponentInChildren<T>();
        _found[typeof(T)] = (ver, r);
        return r;
    }

    public void Sync(Scene scene)
    {
        // Once listeler: dogan gorunumlerin baglari ayni sweep'te (sinir canli okunur) baglanir.
        for (int i = 0; i < _listCount; i++)
        {
            var l = _lists[i];
            if (l.IsDestroyed)
                continue;
            l.Sync(this, scene);
            if (!ReferenceEquals(_lists[i], l)) i--;
        }
        int ver = scene._structureVersion + _version;
        for (int i = 0; i < _count; i++)
        {
            var b = _recs[i];
            SyncRecord(b, scene, ver);
            if (!ReferenceEquals(_recs[i], b)) i--; // sweep icinde dusen kayit (destroy) → swap: gelen ayni slotu islesin
        }
        // Dokunulan component basina tek OnValidate (yazimlar bitti; turetilmis durum tazelenir).
        int n = _touchedCount;
        for (int i = 0; i < n; i++)
        {
            var c = _touched[i];
            _touched[i] = null;
            if (!c.IsDestroyed)
                c.OnValidate();
        }
        _touchedCount = 0;
        _touchedSet.Clear();
    }

    void SyncRecord(BindRecord r, Scene scene, int ver)
    {
        var c = r.Owner;
        if (c._destroyed)
            return;
        var go = c._gameObject;
        if (r.Prop == null)
        {
            r.Prop = ResolveTarget(scene.Catalog, c.GetType(), r.TargetPath);
            if (r.Prop == null)
                return; // bilinmeyen hedef yolu: sessiz (editor gosterir)
        }
        if (!go.activeInHierarchy)
        {
            // Kapali GO'nun ALTI uyur; GO'nun kendi baglari ebeveyni acikken calisir (Active ile kendini
            // yeniden acabilmeli; Active/Enabled ayni sweep'te tutarli).
            var p = go.transform.parent;
            if (!(p == null || p._gameObject == null || p._gameObject.activeInHierarchy))
                return;
        }
        if (r.StructSeen != ver || r.Ctx == null || r.Ctx._destroyed)
        {
            r.StructSeen = ver;
            var ctx = FindContext(go.transform);
            if (!ReferenceEquals(ctx, r.Ctx)) { r.Ctx = ctx; r.Model = null; r.Src = null; }
            if (ctx == null)
                return; // context yok: yapi degisince yeniden denenir
        }
        var model = r.Ctx.Current();
        if (!ReferenceEquals(model, r.Model) || r.Src == null)
        {
            if (r.Model == null || model.GetType() != r.Model.GetType() || r.Src == null)
                r.Src = Resolve(model.GetType(), r.SourcePath);
            r.Model = model;
            r.HasLast = false; // yeni model: ilk okuma hep yazar
        }
        if (r.Src == null || r.Src.IsList)
            return;
        if (scene.EditMode && r.Src.IsProperty)
            return; // edit projeksiyonu: property = oyun kodu (statik servislere dokunabilir), yalniz alanlar onizlenir
        var v = r.Src.Get(model);
        if (v.Type == BindType.Null)
            return;
        bool changed = !r.HasLast || !v.Same(r.Last);
        long now = 0;
        if (!changed && r.TimeFmt)
        {
            now = LocFormat.NowProvider();
            changed = now != r.NowSeen;
        }
        if (!changed && r.Format != null && r.LocSeen != Localize.Version)
            changed = true;
        if (!changed)
        {
            // Iki yon: hedef kullanici eliyle degistiyse kaynaga geri yaz (kaynak degismediyse).
            if (r.Prop.TwoWay && r.HasLast)
            {
                var t = r.Prop.Get(c);
                if (!t.Same(r.LastOut) && r.Src.Set != null && t.TryConvert(r.Src.Type, out var back))
                {
                    r.Src.Set(model, back);
                    r.LastOut = t;
                    r.Last = r.Src.Get(model); // setter degeri normalize etmis olabilir
                }
            }
            return;
        }
        r.Last = v;
        r.HasLast = true;
        r.LocSeen = Localize.Version;
        if (r.TimeFmt) r.NowSeen = now != 0 ? now : LocFormat.NowProvider();
        BindValue w;
        if (r.Prop.Type == BindType.String)
        {
            if (r.Format != null)
                w = BindValue.Str(LocFormat.Apply(r.Src.IsEnum && v.Type == BindType.Int ? EnumName(r.Src.ValueType, v.I) : v.Box(), r.Format, Localize.Language, c._loc?.Table));
            else if (r.Src.IsEnum && v.Type == BindType.Int)
                w = BindValue.Str(EnumName(r.Src.ValueType, v.I));
            else if (!v.TryConvert(BindType.String, out w))
                return;
        }
        else if (!v.TryConvert(r.Prop.Type, out w))
            return; // uyumsuz tur: sessiz (kaynak kiyasi yine de guncel; her frame tekrar denemez)
        if (r.Prop.Type == BindType.Object && w.Ref != null && !r.Prop.ValueType.IsInstanceOfType(w.Ref))
            return;
        r.Prop.Set(c, w);
        r.LastOut = w;
        if (!r.Prop.Pseudo)
            Touch(c);
    }

    static string EnumName(Type enumType, long v) => Enum.ToObject(enumType, (int)v).ToString();

    public void AfterUpdate(Scene scene) { }
    public void BeginRender(Scene scene, RenderQueue queue) { }
    public void EndRender(Scene scene, RenderQueue queue) { }

    // ================= kaynak tablolari =================

    public BindSource[] SourcesOf(Type modelType)
    {
        if (!_sources.TryGetValue(modelType, out var arr))
            _sources[modelType] = arr = Build(modelType);
        return arr;
    }

    public BindSource Resolve(Type modelType, string path)
    {
        var arr = SourcesOf(modelType);
        for (int i = 0; i < arr.Length; i++)
            if (string.Equals(arr[i].Path, path, StringComparison.Ordinal))
                return arr[i];
        return null;
    }

    static BindSource[] Build(Type type)
    {
        var list = new List<BindSource>();
        Walk(type, type, "", new List<FieldInfo>(), list, 0);
        return list.ToArray();
    }

    // Motor tabanlari: uyeleri binding listesine girmez (gameObject, enabled, Model...).
    static bool IsEngineBase(Type t) => t == null || t == typeof(object) || t == typeof(ValueType) || t == typeof(Component) || t == typeof(BindingContext);

    // Kok property'nin modeli (Player gibi duz sinif): motor/koleksiyon/asset tipi olmayan herhangi bir sinif.
    static bool IsModelClass(Type t)
        => t.IsClass && t != typeof(string) && t != typeof(object) && !t.IsArray && !typeof(IEnumerable).IsAssignableFrom(t)
            && !typeof(Component).IsAssignableFrom(t) && t != typeof(GameObject) && !typeof(IAsset).IsAssignableFrom(t)
            && !typeof(Delegate).IsAssignableFrom(t);

    // Public alanlar + public okunabilir property'ler (base zinciri, motor tabanlari haric; [HideInBind] atlanir);
    // ic ice [Serializable]/[Asset] nesnelere iner (derinlik 6). Koleksiyon = liste kaynagi; taninmayan sinif = Object.
    static void Walk(Type owner, Type type, string prefix, List<FieldInfo> chain, List<BindSource> list, int depth)
    {
        var types = new List<Type>();
        for (var t = type; !IsEngineBase(t); t = t.BaseType)
            types.Insert(0, t); // taban once: sira kararli
        foreach (var t in types)
        {
            foreach (var fi in Reflect.DeclaredInstanceFields(t))
            {
                if (!fi.IsPublic || fi.IsDefined(typeof(HideInBindAttribute), false))
                    continue;
                string path = prefix + fi.Name;
                chain.Add(fi);
                if (TryType(fi.FieldType, out var k))
                    AddSource(list, owner, path, k, fi.FieldType, chain.ToArray(), null);
                else if (IsList(fi.FieldType))
                    AddList(list, owner, path, fi.FieldType, chain.ToArray(), null);
                else if (depth < 6 && IsNested(fi.FieldType))
                    Walk(owner, fi.FieldType, path + ".", chain, list, depth + 1);
                chain.RemoveAt(chain.Count - 1);
            }
            foreach (var pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (pi.GetMethod == null || !pi.GetMethod.IsPublic || IsIndexer(pi) || pi.IsDefined(typeof(HideInBindAttribute), false))
                    continue;
                string path = prefix + pi.Name;
                if (TryType(pi.PropertyType, out var k))
                    AddSource(list, owner, path, k, pi.PropertyType, chain.ToArray(), pi);
                else if (IsList(pi.PropertyType))
                    AddList(list, owner, path, pi.PropertyType, chain.ToArray(), pi);
                else if (depth < 1 && chain.Count == 0 && IsModelClass(pi.PropertyType))
                    WalkProperty(owner, pi, path + ".", list); // "Me.Money": bir seviye model property'si
            }
        }
    }

    // Kok property'nin (Player Me => Session.ME) alanlari: getter her okumada cagrilir, sonra alan zinciri.
    static void WalkProperty(Type owner, PropertyInfo root, string prefix, List<BindSource> list)
    {
        var getRoot = Reflect.ModelGetter<object>(Array.Empty<FieldInfo>(), root);
        var inner = new List<BindSource>();
        Walk(root.PropertyType, root.PropertyType, "", new List<FieldInfo>(), inner, 1);
        foreach (var s in inner)
        {
            var g = s.Get;
            list.Add(new BindSource
            {
                Path = prefix + s.Path, Type = s.Type, OwnerType = owner, ValueType = s.ValueType, IsList = s.IsList, IsProperty = true,
                Chain = s.Chain, Leaf = s.Leaf, Root = getRoot,
                Get = o => { var m = getRoot(o); return m == null ? BindValue.Null : g(m); },
            });
        }
    }

    static bool IsList(Type t) => t != typeof(string) && typeof(IList).IsAssignableFrom(t);

    // Indexer property (this[...]) binding yolu olamaz. DE_AOT: corelib PropertyInfo'da GetIndexParameters yok;
    // indexer'in metadata adi "Item" (IndexerName ozniteligi motor/oyun kodunda kullanilmaz).
#if DE_AOT
    static bool IsIndexer(PropertyInfo pi) => pi.Name == "Item";
#else
    static bool IsIndexer(PropertyInfo pi) => pi.GetIndexParameters().Length != 0;
#endif

    static void AddList(List<BindSource> list, Type owner, string path, Type valueType, FieldInfo[] chain, PropertyInfo leaf)
    {
        var g = Reflect.ModelGetter<object>(chain, leaf);
        list.Add(new BindSource { Path = path, Type = BindType.Object, IsList = true, OwnerType = owner, ValueType = valueType,
            IsProperty = leaf != null, Chain = chain, Leaf = leaf, Get = o => BindValue.Obj(g(o)) });
    }

    static bool IsNested(Type t)
        => !t.IsPrimitive && !t.IsEnum && t != typeof(string) && !t.IsArray && t != typeof(object)
            && !typeof(IEnumerable).IsAssignableFrom(t)
            && !typeof(Component).IsAssignableFrom(t) && t != typeof(GameObject)
            && (t.IsClass || t.IsValueType) && (t.Attributes & TypeAttributes.Serializable) != 0;

    // Yaprak tur eslemesi (kaynak ve hedef ortak). Ic ice nesne/koleksiyon → false (cagiran karar verir).
    static bool TryType(Type t, out BindType k)
    {
        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(sbyte)
            || t == typeof(ushort) || t == typeof(uint) || t.IsEnum) { k = BindType.Int; return true; }
        if (t == typeof(float) || t == typeof(double)) { k = BindType.Float; return true; }
        if (t == typeof(bool)) { k = BindType.Bool; return true; }
        if (t == typeof(string)) { k = BindType.String; return true; }
        if (t == typeof(Vec2)) { k = BindType.Vec2; return true; }
        if (t == typeof(Vec3)) { k = BindType.Vec3; return true; }
        if (t == typeof(Vec4)) { k = BindType.Vec4; return true; }
        if (t == typeof(Color)) { k = BindType.Color; return true; }
        if (typeof(IAsset).IsAssignableFrom(t) || typeof(Component).IsAssignableFrom(t) || t == typeof(GameObject))
        { k = BindType.Object; return true; }
        k = default;
        return false;
    }

    // Tam tipli getter: AOT'de Ref<T> alan tipiyle birebir olmali (genisletme yok); enum → int.
    static void AddSource(List<BindSource> list, Type owner, string path, BindType kind, Type vt, FieldInfo[] chain, PropertyInfo leaf)
    {
        var s = new BindSource { Path = path, Type = kind, OwnerType = owner, ValueType = vt, IsProperty = leaf != null, Chain = chain, Leaf = leaf };
        if (vt == typeof(int) || vt.IsEnum) { var g = Reflect.ModelGetter<int>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(long)) { var g = Reflect.ModelGetter<long>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(short)) { var g = Reflect.ModelGetter<short>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(byte)) { var g = Reflect.ModelGetter<byte>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(sbyte)) { var g = Reflect.ModelGetter<sbyte>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(ushort)) { var g = Reflect.ModelGetter<ushort>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(uint)) { var g = Reflect.ModelGetter<uint>(chain, leaf); s.Get = o => BindValue.Int(g(o)); }
        else if (vt == typeof(float)) { var g = Reflect.ModelGetter<float>(chain, leaf); s.Get = o => BindValue.Float(g(o)); }
        else if (vt == typeof(double)) { var g = Reflect.ModelGetter<double>(chain, leaf); s.Get = o => BindValue.Float(g(o)); }
        else if (vt == typeof(bool)) { var g = Reflect.ModelGetter<bool>(chain, leaf); s.Get = o => BindValue.Bool(g(o)); }
        else if (vt == typeof(string)) { var g = Reflect.ModelGetter<string>(chain, leaf); s.Get = o => BindValue.Str(g(o)); }
        else if (vt == typeof(Vec2)) { var g = Reflect.ModelGetter<Vec2>(chain, leaf); s.Get = o => BindValue.Vec(g(o)); }
        else if (vt == typeof(Vec3)) { var g = Reflect.ModelGetter<Vec3>(chain, leaf); s.Get = o => BindValue.Vec(g(o)); }
        else if (vt == typeof(Vec4)) { var g = Reflect.ModelGetter<Vec4>(chain, leaf); s.Get = o => BindValue.Vec(g(o)); }
        else if (vt == typeof(Color)) { var g = Reflect.ModelGetter<Color>(chain, leaf); s.Get = o => BindValue.Col(g(o)); }
        else { var g = Reflect.ModelGetter<object>(chain, leaf); s.Get = o => BindValue.Obj(g(o)); }
        list.Add(s);
    }

    // Iki yonlu bag: kaynak yazicisi (BindValue kaynak turunde gelir; TryConvert kayitta ONCE yapilir).
    internal static Action<object, BindValue> BuildSourceSetter(Type vt, FieldInfo[] chain, PropertyInfo leaf)
    {
        if (vt == typeof(int) || vt.IsEnum) { var s = Reflect.ModelSetter<int>(chain, leaf); return (o, v) => s(o, (int)v.I); }
        if (vt == typeof(long)) { var s = Reflect.ModelSetter<long>(chain, leaf); return (o, v) => s(o, v.I); }
        if (vt == typeof(short)) { var s = Reflect.ModelSetter<short>(chain, leaf); return (o, v) => s(o, (short)v.I); }
        if (vt == typeof(byte)) { var s = Reflect.ModelSetter<byte>(chain, leaf); return (o, v) => s(o, (byte)v.I); }
        if (vt == typeof(float)) { var s = Reflect.ModelSetter<float>(chain, leaf); return (o, v) => s(o, (float)v.F); }
        if (vt == typeof(double)) { var s = Reflect.ModelSetter<double>(chain, leaf); return (o, v) => s(o, v.F); }
        if (vt == typeof(bool)) { var s = Reflect.ModelSetter<bool>(chain, leaf); return (o, v) => s(o, v.I != 0); }
        if (vt == typeof(string)) { var s = Reflect.ModelSetter<string>(chain, leaf); return (o, v) => s(o, (string)v.Ref); }
        if (vt == typeof(Vec2)) { var s = Reflect.ModelSetter<Vec2>(chain, leaf); return (o, v) => s(o, v.ToVec2()); }
        if (vt == typeof(Vec3)) { var s = Reflect.ModelSetter<Vec3>(chain, leaf); return (o, v) => s(o, v.ToVec3()); }
        if (vt == typeof(Vec4)) { var s = Reflect.ModelSetter<Vec4>(chain, leaf); return (o, v) => s(o, v.V); }
        if (vt == typeof(Color)) { var s = Reflect.ModelSetter<Color>(chain, leaf); return (o, v) => s(o, v.ToColor()); }
        return null;
    }

    // ================= hedef tablolari =================

    public BindTarget[] TargetsOf(TypeCatalog catalog, Type type)
    {
        if (!_targets.TryGetValue(type, out var arr))
            _targets[type] = arr = BuildTargets(catalog, type);
        return arr;
    }

    public BindTarget ResolveTarget(TypeCatalog catalog, Type type, string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        if (path == "Active") return _active_;
        if (path == "Enabled") return _enabled_;
        var arr = TargetsOf(catalog, type);
        for (int i = 0; i < arr.Length; i++)
            if (string.Equals(arr[i].Path, path, StringComparison.Ordinal))
                return arr[i];
        return null;
    }

    public static BindTarget ActiveTarget => _active_;
    public static BindTarget EnabledTarget => _enabled_;

    // Pseudo hedefler: oyun tipi tutmaz, statik guvenli.
    static readonly BindTarget _active_ = new()
    {
        Path = "Active", Type = BindType.Bool, OwnerType = typeof(Component), ValueType = typeof(bool), Pseudo = true,
        Set = (c, v) => c.gameObject.SetActive(v.I != 0),
    };
    static readonly BindTarget _enabled_ = new()
    {
        Path = "Enabled", Type = BindType.Bool, OwnerType = typeof(Component), ValueType = typeof(bool), Pseudo = true,
        Set = (c, v) => c.enabled = v.I != 0,
    };

    // Sema alanlari (katalogdan; yoksa reflection'dan kurulur; ic ice Object yollari "A.B") + semaya girmeyen public
    // alanlar + Component altinda bildirilen public get/set property'ler (ad cakismasinda sema alani kazanir).
    static BindTarget[] BuildTargets(TypeCatalog catalog, Type type)
    {
        var list = new List<BindTarget>();
        var schema = catalog?.Find(type)?.Schema ?? SerializedType.Build(type);
        if (schema != null)
            WalkTargets(schema, "", new List<FieldInfo>(), type, list, 0);
        for (var t = type; t != null && t != typeof(Component) && t != typeof(object); t = t.BaseType)
        {
            // Semaya girmeyen public alanlar (ornegin long: serilesmez ama baglanir).
            foreach (var fi in Reflect.DeclaredInstanceFields(t))
            {
                if (!fi.IsPublic || fi.IsInitOnly || fi.IsDefined(typeof(HideInBindAttribute), false) || !TryType(fi.FieldType, out var k) || Exists(list, fi.Name))
                    continue;
                AddTarget(list, type, fi.Name, k, fi.FieldType, new[] { fi }, null);
            }
            foreach (var pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (IsIndexer(pi) || pi.GetMethod == null || pi.SetMethod == null || !pi.SetMethod.IsPublic || pi.IsDefined(typeof(HideInBindAttribute), false))
                    continue;
                if (!TryType(pi.PropertyType, out var k) || Exists(list, pi.Name))
                    continue;
                AddTarget(list, type, pi.Name, k, pi.PropertyType, null, pi);
            }
        }
        return list.ToArray();
    }

    static bool Exists(List<BindTarget> list, string path)
    {
        foreach (var p in list)
            if (p.Path == path) return true;
        return false;
    }

    static void WalkTargets(SerializedType.FieldSchema[] schema, string prefix, List<FieldInfo> chain, Type owner, List<BindTarget> list, int depth)
    {
        foreach (var f in schema)
        {
            string path = prefix + f.Name;
            var fi = f.Info ?? Reflect.FindField(f.DeclaringType, f.Name);
            if (fi == null || fi.IsDefined(typeof(HideInBindAttribute), false))
                continue;
            chain.Add(fi);
            if (f.Kind == SerializedType.Kind.Object && f.Nested != null && depth < 6)
                WalkTargets(f.Nested, path + ".", chain, owner, list, depth + 1);
            else if (TryType(fi.FieldType, out var k))
                AddTarget(list, owner, path, k, fi.FieldType, chain.ToArray(), null);
            chain.RemoveAt(chain.Count - 1);
        }
    }

    // Tam tipli setter (AOT Ref<T> birebir); BindValue → alan tipi daraltma burada. Donusum (Int→Float vb.)
    // kayitta TryConvert ile ONCE yapilir: Set hep kendi turunde BindValue alir. [BindTwoWay] uyede Get de kurulur.
    static void AddTarget(List<BindTarget> list, Type owner, string path, BindType kind, Type vt, FieldInfo[] chain, PropertyInfo pi)
    {
        var t = new BindTarget { Path = path, Type = kind, OwnerType = owner, ValueType = vt };
        MemberInfo leaf = pi != null ? pi : chain[chain.Length - 1];
        t.TwoWay = leaf.IsDefined(typeof(BindTwoWayAttribute), false);
        if (vt == typeof(int) || vt.IsEnum) { var s = Setter<int>(chain, pi); t.Set = (c, v) => s(c, (int)v.I); if (t.TwoWay) { var g = Getter<int>(chain, pi); t.Get = c => BindValue.Int(g(c)); } }
        else if (vt == typeof(long)) { var s = Setter<long>(chain, pi); t.Set = (c, v) => s(c, v.I); if (t.TwoWay) { var g = Getter<long>(chain, pi); t.Get = c => BindValue.Int(g(c)); } }
        else if (vt == typeof(short)) { var s = Setter<short>(chain, pi); t.Set = (c, v) => s(c, (short)v.I); }
        else if (vt == typeof(byte)) { var s = Setter<byte>(chain, pi); t.Set = (c, v) => s(c, (byte)v.I); }
        else if (vt == typeof(sbyte)) { var s = Setter<sbyte>(chain, pi); t.Set = (c, v) => s(c, (sbyte)v.I); }
        else if (vt == typeof(ushort)) { var s = Setter<ushort>(chain, pi); t.Set = (c, v) => s(c, (ushort)v.I); }
        else if (vt == typeof(uint)) { var s = Setter<uint>(chain, pi); t.Set = (c, v) => s(c, (uint)v.I); }
        else if (vt == typeof(float)) { var s = Setter<float>(chain, pi); t.Set = (c, v) => s(c, (float)v.F); if (t.TwoWay) { var g = Getter<float>(chain, pi); t.Get = c => BindValue.Float(g(c)); } }
        else if (vt == typeof(double)) { var s = Setter<double>(chain, pi); t.Set = (c, v) => s(c, v.F); if (t.TwoWay) { var g = Getter<double>(chain, pi); t.Get = c => BindValue.Float(g(c)); } }
        else if (vt == typeof(bool)) { var s = Setter<bool>(chain, pi); t.Set = (c, v) => s(c, v.I != 0); if (t.TwoWay) { var g = Getter<bool>(chain, pi); t.Get = c => BindValue.Bool(g(c)); } }
        else if (vt == typeof(string)) { var s = Setter<string>(chain, pi); t.Set = (c, v) => s(c, (string)v.Ref); if (t.TwoWay) { var g = Getter<string>(chain, pi); t.Get = c => BindValue.Str(g(c)); } }
        else if (vt == typeof(Vec2)) { var s = Setter<Vec2>(chain, pi); t.Set = (c, v) => s(c, v.ToVec2()); }
        else if (vt == typeof(Vec3)) { var s = Setter<Vec3>(chain, pi); t.Set = (c, v) => s(c, v.ToVec3()); }
        else if (vt == typeof(Vec4)) { var s = Setter<Vec4>(chain, pi); t.Set = (c, v) => s(c, v.V); }
        else if (vt == typeof(Color)) { var s = Setter<Color>(chain, pi); t.Set = (c, v) => s(c, v.ToColor()); }
        else { var s = Setter<object>(chain, pi); t.Set = (c, v) => s(c, v.Ref); }
        if (t.Get == null)
            t.TwoWay = false; // desteklenmeyen turde iki yon yok
        list.Add(t);
    }

    static Action<Component, T> Setter<T>(FieldInfo[] chain, PropertyInfo pi)
        => pi != null ? Reflect.PropertySetter<T>(pi) : Reflect.FieldSetter<T>(chain);

    static Func<Component, T> Getter<T>(FieldInfo[] chain, PropertyInfo pi)
        => pi != null ? Reflect.PropertyGetter<T>(pi) : Reflect.FieldGetter<T>(chain);
}
