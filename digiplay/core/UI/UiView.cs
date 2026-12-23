using System;
using System.Collections.Generic;

namespace Digiplay;

// C# UiView sinifini acik bir HTML sablonuna baglar (dosya adi dayatmasi yok).
// Yol .cs dosyasinin klasorune gorelidir: [UiTemplate("./lobby.html")]
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class UiTemplateAttribute : Attribute
{
    public string Path { get; }
    public UiTemplateAttribute(string path) => Path = path ?? "";
}

// 0-alloc, 0-boxing degisim izleyici (UiCompiler tarafindan SyncUi() icinde kullanilir).
// C# overload resolution dogru tipi derleme aninda secer -> deger degismediyse string/format hic kosmaz.
public static class UiHash
{
    public const ulong Seed = 14695981039346656037ul;
    const ulong Prime = 1099511628211ul;

    public static ulong Add(ulong h, bool v) => (h ^ (v ? 1ul : 0ul)) * Prime;
    public static ulong Add(ulong h, int v) => (h ^ (ulong)(uint)v) * Prime;
    public static ulong Add(ulong h, long v) => (h ^ (ulong)v) * Prime;
    public static ulong Add(ulong h, float v) => (h ^ (ulong)(uint)BitConverter.SingleToInt32Bits(v)) * Prime;
    public static ulong Add(ulong h, double v) => (h ^ (ulong)BitConverter.DoubleToInt64Bits(v)) * Prime;
    public static ulong Add(ulong h, string v)
    {
        if (v == null) return (h ^ 0x9E3779B97F4A7C15ul) * Prime;
        h = (h ^ (ulong)v.Length) * Prime;
        for (int i = 0; i < v.Length; i++)
            h = (h ^ v[i]) * Prime;
        return h;
    }
    public static ulong Add(ulong h, object v) => (h ^ (ulong)(v?.GetHashCode() ?? 0)) * Prime;
}

// UiCompiler tarafindan uretilen tipli partial class'larin ince runtime tabani.
// VDOM YOK, HTML/CSS parser YOK, reflection YOK, Invalidate() ZORUNLULUGU YOK.
public abstract class UiView : Box
{
    bool _built;
    List<(Node Target, KeyframePlayer Player, bool WasVisible)> _anims;
    AssetDatabase _assets;

    protected UiView()
    {
        Layout = LayoutMode.Vertical;
    }

    // Oyun asset veritabani (set edilmezse parent UiView -> GameHost.Assets -> Varsayilan).
    public static AssetDatabase DefaultAssets;
    public AssetDatabase Assets
    {
        get
        {
            if (_assets != null) return _assets;
            for (var p = Parent; p != null; p = p.Parent)
                if (p is UiView v && v._assets != null) return v._assets;
            return GameHost.Assets ?? DefaultAssets;
        }
        set => _assets = value;
    }

    protected Sprite LoadSprite(string key) => !string.IsNullOrEmpty(key) ? Assets?.LoadSprite(key) : null;
    protected PixelEffect LoadEffect(string key) => !string.IsNullOrEmpty(key) ? Assets?.LoadEffect(key) : null;

    // Reusable kapsayici bilesenler (<Modal>...</Modal>) icin <slot /> hedefi.
    public virtual Box SlotContainer => this;

    // Uretilen *.ui.g.cs bunu override eder: tum dugumleri, paylasilan BoxStyle'lari ve handler'lari kurar.
    protected virtual void BuildUi() { }

    // Uretilen *.ui.g.cs bunu override eder: her frame ham alan kiyasiyla yalniz degiseni yazar (0 alloc).
    protected virtual void SyncUi() { }

    // Isteyen kod hemen senkronize etmek icin cagirabilir; normal kullanimda gerekli degildir.
    public void SyncNow() => SyncUi();

    public void EnsureBuilt()
    {
        if (_built)
            return;
        _built = true;
        BuildUi();
        SyncUi();
    }

    public override void OnEnter()
    {
        base.OnEnter();
        EnsureBuilt();
    }

    public override void OnUpdate(float dt)
    {
        SyncUi();
        if (_anims != null)
        {
            for (int i = 0; i < _anims.Count; i++)
            {
                var a = _anims[i];
                if (a.Target._destroyed) continue;
                bool vis = a.Target.Visible;
                if (!vis)
                {
                    if (a.WasVisible) _anims[i] = (a.Target, a.Player, false);
                    continue;
                }
                if (!a.WasVisible)
                {
                    // Standart CSS: display:none / hidden -> gorunur olunca animasyon bastan baslar.
                    a.Player.Replay();
                    _anims[i] = (a.Target, a.Player, true);
                }
                a.Player.Step(a.Target, dt);
            }
        }
    }

    // Uretilen kod veya oyun kodu dugume keyframe animasyonu baglar.
    protected KeyframePlayer AttachAnim(Node target, KeyframeClip clip, float duration,
        Ease ease = Ease.OutCubic, bool loop = false, bool alternate = false, float delay = 0f,
        AnimFillMode fillMode = AnimFillMode.None)
    {
        if (target == null || clip == null)
            return null;
        _anims ??= new List<(Node, KeyframePlayer, bool)>();
        var p = new KeyframePlayer();
        p.Play(clip, duration, ease, loop, alternate, delay, fillMode);
        if (target.Visible)
            p.Step(target, 0f); // ilk frame degeri (delay varsa yalniz backwards/both iken) hemen uygulanir
        _anims.Add((target, p, target.Visible));
        return p;
    }

    // DevHost 'R' tusu: bu gorunumdeki ve alt UiView'lardaki tum @keyframes animasyonlarini bastan oynatir.
    public bool HasPlayingAnimations
    {
        get
        {
            if (_anims == null) return false;
            for (int i = 0; i < _anims.Count; i++)
                if (_anims[i].Player.IsPlaying) return true;
            return false;
        }
    }

    public void ReplayAnimations()
    {
        if (_anims != null)
        {
            for (int i = 0; i < _anims.Count; i++)
            {
                var a = _anims[i];
                if (!a.Target._destroyed)
                {
                    a.Player.Replay();
                    a.Player.Step(a.Target, 0f);
                }
            }
        }
        for (int i = 0; i < ChildCount; i++)
            if (ChildAt(i) is UiView childView)
                childView.ReplayAnimations();
    }

    // Uretilen on:click cagrilari icin FaultGuard sarmalayicisi.
    protected void InvokeSafe(string actionName, Action call)
    {
        try
        {
            call();
        }
        catch (Exception ex)
        {
            FaultGuard.RecordFault(this, "Action:" + actionName, ex);
        }
    }
}

// <for each="..." key="..."> icin kimlik-bazli, reflection'siz satir havuzu.
public sealed class UiListPool<TItem, TRow> where TRow : Node
{
    readonly Node _container;
    readonly Func<TItem, string> _keyOf;
    readonly Func<TRow> _factory;
    readonly Action<TRow, TItem> _bind;

    readonly List<(string Key, TRow Row)> _rows = new();
    readonly Dictionary<string, TRow> _byKey = new(StringComparer.Ordinal);
    readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public int Count => _rows.Count;
    public TRow RowAt(int index) => _rows[index].Row;

    public UiListPool(Node container, Func<TItem, string> keyOf, Func<TRow> factory, Action<TRow, TItem> bind)
    {
        _container = container;
        _keyOf = keyOf;
        _factory = factory;
        _bind = bind;
    }

    public void Sync(IReadOnlyList<TItem> items)
    {
        _seen.Clear();
        int n = items != null ? items.Count : 0;

        for (int i = 0; i < n; i++)
        {
            var item = items[i];
            string key = _keyOf(item) ?? "";
            _seen.Add(key);
            if (!_byKey.TryGetValue(key, out var row))
            {
                row = _factory();
                _container.AddChild(row);
                _byKey[key] = row;
                _rows.Add((key, row));
            }
            _bind(row, item);
        }

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            var entry = _rows[i];
            if (!_seen.Contains(entry.Key))
            {
                _byKey.Remove(entry.Key);
                entry.Row?.Destroy();
                _rows.RemoveAt(i);
            }
        }
    }
}
