#if DE_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using DigitoyEngine;

namespace DigitoyEditor;

// Modul-binding testleri (BindingContext / Bindings / BindingSystem / ListBinding / MovieClip.Label): izole sahne,
// Scene.Update elle.
public static class BindingTests
{
    static int _pass, _fail;

    public enum LobbyState { Idle, Ready, Playing }

    // Model sinifi (modul property'sinin arkasindaki duz veri): "Me.Money" yolu
    public sealed class PlayerModel : IListKey
    {
        public long Id;
        public string Name;
        public int Score;
        public bool IsReady;
        public long Money;
        public long ListKey => Id;
    }

    [Serializable]
    public struct Pos
    {
        public Vec3 P;
    }

    [AddComponentMenu("")]
    public sealed class LobbyModule : BindingContext
    {
        public int Total;
        public long Money;
        public string Title = "sample";
        public bool Open;
        public float Alpha = 1f;
        public Color Tint = new(255, 0, 0, 255);
        public Pos Position;
        public LobbyState State;
        public List<PlayerModel> Players = new();
        [HideInBind] public int Secret;
        public PlayerModel Player; // alan olarak model: ic ice yol degil (Serializable degil) → Object
        public string Summary => Open ? "open" : "closed";
        public float Half => Alpha * 0.5f;
        public PlayerModel Me => Player; // property kokunden bir seviye: "Me.Money"
        public List<PlayerModel> Ready => Players.FindAll(p => p.IsReady);
        public int Hidden { get; private set; } // private getter yok ama set private: kaynak olarak girer (okunur)
    }

    [AddComponentMenu("")]
    public sealed class OtherModule : BindingContext
    {
        public int Total = 99;
    }

    [AddComponentMenu("")]
    public sealed class View : Component
    {
        public string Text = "";
        public int Count;
        public long Big;
        public float Alpha;
        public bool Shown;
        public Color Tint;
        public Vec3 P;
        public int Validated;
        [BindTwoWay] public bool On;
        public string Label { get; set; } = "";
        protected internal override void OnValidate() => Validated++;
    }

    public static void Run(TypeCatalog catalog)
    {
        _pass = _fail = 0;
        var prev = Scene.Active;
        var s = Scene.Create("binding-test");
        s.Catalog = catalog;
        Scene.SetActive(s);

        SourceTable(s);
        ContextPropagation(s);
        NestedModelProperty(s);
        NearestContextWins(s);
        ModelSwap(s);
        Pseudo(s);
        Lifetime(s);
        EditModeFields(catalog);
        EnumAndFormat(s);
        ClipLabel(s);
        TwoWay(s);
        ListViews(s);
        ZeroAlloc(s);

        Scene.SetActive(prev);
        Scene.Unload(s);
        Console.WriteLine($"[binding] {_pass} PASS, {_fail} FAIL");
    }

    static void Check(bool cond, string name)
    {
        if (cond) _pass++;
        else { _fail++; Console.WriteLine($"[binding] FAIL: {name}"); }
    }

    static void SourceTable(Scene s)
    {
        var sys = s.GetSystem<BindingSystem>();
        Check(sys.Resolve(typeof(LobbyModule), "Total")?.Type == BindType.Int, "alan Int");
        Check(sys.Resolve(typeof(LobbyModule), "Money")?.Type == BindType.Int, "long alan Int (kayipsiz)");
        Check(sys.Resolve(typeof(LobbyModule), "Title")?.Type == BindType.String, "alan String");
        Check(sys.Resolve(typeof(LobbyModule), "Position.P")?.Type == BindType.Vec3, "ic ice struct yolu");
        Check(sys.Resolve(typeof(LobbyModule), "State")?.IsEnum == true, "enum alani Int + IsEnum");
        Check(sys.Resolve(typeof(LobbyModule), "Summary")?.Type == BindType.String && sys.Resolve(typeof(LobbyModule), "Summary").IsProperty, "public property kaynak");
        Check(sys.Resolve(typeof(LobbyModule), "Secret") == null, "[HideInBind] tabloda yok");
        Check(sys.Resolve(typeof(LobbyModule), "Model") == null && sys.Resolve(typeof(LobbyModule), "enabled") == null, "motor tabani uyeleri tabloda yok");
        Check(sys.Resolve(typeof(LobbyModule), "Players")?.IsList == true, "List<T> alani liste kaynagi");
        Check(sys.Resolve(typeof(LobbyModule), "Ready")?.IsList == true, "liste property kaynagi");
        Check(sys.Resolve(typeof(LobbyModule), "Me.Money")?.Type == BindType.Int, "property koku + alan: Me.Money");
        Check(sys.Resolve(typeof(LobbyModule), "Me.ListKey")?.Type == BindType.Int, "property koku + property: Me.ListKey");
        var m = new LobbyModule { Open = true, Money = 9_007_199_254_740_993L, Player = new PlayerModel { Money = 7 } };
        Check(sys.Resolve(typeof(LobbyModule), "Summary").Get(m).Ref as string == "open", "property getter okur");
        Check(sys.Resolve(typeof(LobbyModule), "Money").Get(m).I == 9_007_199_254_740_993L, "long 2^53+1 kayipsiz");
        Check(sys.Resolve(typeof(LobbyModule), "Me.Money").Get(m).I == 7, "Me.Money okur");
        m.Player = null;
        Check(sys.Resolve(typeof(LobbyModule), "Me.Money").Get(m).Type == BindType.Null, "Me null → Null (yazilmaz)");
        // hedef tarafi
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "Text")?.Type == BindType.String, "hedef String alan");
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "Big")?.Type == BindType.Int, "hedef long alan");
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "Label")?.Type == BindType.String, "hedef public property");
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "Active")?.Pseudo == true, "pseudo Active");
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "On")?.TwoWay == true && sys.ResolveTarget(s.Catalog, typeof(View), "Count")?.TwoWay == false, "[BindTwoWay] isareti");
        Check(sys.ResolveTarget(s.Catalog, typeof(View), "Yok") == null, "bilinmeyen yol null");
        Check(sys.ResolveTarget(s.Catalog, typeof(MovieClip), "Label")?.Type == BindType.String, "MovieClip.Label hedef");
        // spec ayristirma
        Check(Bindings.Split("Money|number:short", out var p, out var f) && p == "Money" && f == "number:short", "spec: yol|bicim");
        Check(Bindings.Split(" Money ", out p, out f) && p == "Money" && f == null, "spec: yalniz yol");
        Check(!Bindings.Split("", out _, out _) && !Bindings.Split("|x", out _, out _), "bos spec gecersiz");
        Check(Bindings.BindPropField("Text@bind") == "Text" && Bindings.BindPropField("Text") == null, "@bind prop adi");
        // donusum kurallari
        Check(BindValue.Int(7).TryConvert(BindType.String, out var cv) && (string)cv.Ref == "7", "Int→String");
        Check(BindValue.Float(2.5).TryConvert(BindType.String, out cv) && (string)cv.Ref == "2.5", "Float→String invariant");
        Check(BindValue.Int(3).TryConvert(BindType.Bool, out cv) && cv.I == 1, "Int→Bool");
        Check(BindValue.Str("x").TryConvert(BindType.Bool, out cv) && cv.I == 1 && BindValue.Str("").TryConvert(BindType.Bool, out cv) && cv.I == 0, "String→Bool (bos=false)");
        Check(!BindValue.Str("3").TryConvert(BindType.Int, out _), "String→Int yok");
        Check(!BindValue.Vec(new Vec3(1, 2, 3)).TryConvert(BindType.Vec2, out _), "Vec3→Vec2 yok");
    }

    static (GameObject root, View view, LobbyModule m) Setup(Scene s, string name)
    {
        var root = new GameObject(name + "-root");
        var m = root.AddComponent<LobbyModule>();
        var child = new GameObject(name + "-child");
        child.transform.SetParent(root.transform, false);
        var view = child.AddComponent<View>();
        return (root, view, m);
    }

    static void ContextPropagation(Scene s)
    {
        var (root, view, m) = Setup(s, "ctx");
        Bindings.Bind(view, "Text", "Title");
        Bindings.Bind(view, "Count", "Total");
        Bindings.Bind(view, "Alpha", "Total");     // Int → Float
        Bindings.Bind(view, "Shown", "Open");
        Bindings.Bind(view, "Tint", "Tint");
        Bindings.Bind(view, "P", "Position.P");
        Bindings.Bind(view, "Big", "Yok");         // cozulmez, sessiz
        Check(Bindings.CountOf(view) == 7 && Bindings.SpecOf(view, "Count") == "Total", "kayit zinciri + SpecOf");
        m.Total = 5; m.Title = "hello"; m.Open = true; m.Position.P = new Vec3(1, 2, 3);
        s.Update(0f);
        Check(view.Text == "hello" && view.Count == 5 && view.Alpha == 5f && view.Shown && view.P.z == 3f && view.Tint.r == 255,
            "ilk frame: tum degerler yazildi");
        Check(view.Validated == 1, "frame sonunda TEK OnValidate (" + view.Validated + ")");
        s.Update(0f);
        Check(view.Validated == 1, "degisiklik yoksa yazim/OnValidate yok");
        m.Total = 7;
        view.Count = 0;
        s.Update(0f);
        Check(view.Count == 7 && view.Alpha == 7f && view.Validated == 2, "degisen alan ayni frame'de yazildi");
        m.Title = new string("hello".ToCharArray());
        s.Update(0f);
        Check(view.Validated == 2, "ayni icerikli yeni string degisiklik degil");
        Bindings.Bind(view, "Text", "Summary"); // ayni hedef: kayit guncellenir
        Check(Bindings.CountOf(view) == 7, "ayni hedefe yeniden Bind kayit sayisini artirmaz");
        s.Update(0f);
        Check(view.Text == "open", "computed property bagi");
        m.Open = false;
        s.Update(0f);
        Check(view.Text == "closed", "computed property degisimi izlenir");
        Check(Bindings.Unbind(view, "Text") && Bindings.CountOf(view) == 6, "Unbind");
        m.Open = true;
        s.Update(0f);
        Check(view.Text == "closed", "cozulen bag artik yazmaz");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void NestedModelProperty(Scene s)
    {
        var (root, view, m) = Setup(s, "nested");
        Bindings.Bind(view, "Big", "Me.Money");
        Bindings.Bind(view, "Text", "Me.Name");
        s.Update(0f);
        Check(view.Big == 0 && view.Text == "", "Me null: yazilmaz, hata yok");
        var p = new PlayerModel { Money = 1_000_000_000_000L, Name = "oz" };
        m.Player = p;
        s.Update(0f);
        Check(view.Big == 1_000_000_000_000L && view.Text == "oz", "Me.Money / Me.Name okundu");
        p.Money = 5;
        s.Update(0f);
        Check(view.Big == 5, "model ici degisim izlenir");
        m.Player = new PlayerModel { Money = 9, Name = "oz" };
        s.Update(0f);
        Check(view.Big == 9 && view.Validated == 3, "model nesnesi degisti: yalniz degisen alan yazildi");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void NearestContextWins(Scene s)
    {
        var (root, view, m) = Setup(s, "near");
        var mid = new GameObject("near-mid");
        mid.transform.SetParent(root.transform, false);
        view.transform.SetParent(mid.transform, false);
        var m2 = mid.AddComponent<LobbyModule>();
        m2.Total = 42;
        Bindings.Bind(view, "Count", "Total");
        m.Total = 1;
        s.Update(0f);
        Check(view.Count == 42, "en yakin context kazanir");
        // yapi degisimi: view ust moduli altina tasinir → yeniden cozulur (Invalidate gerekmez)
        view.transform.SetParent(root.transform, false);
        s.Update(0f);
        Check(view.Count == 1, "reparent: context yeniden cozuldu (structure version)");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void ModelSwap(Scene s)
    {
        var (root, view, m) = Setup(s, "swap");
        Bindings.Bind(view, "Count", "Total");
        m.Total = 1;
        s.Update(0f);
        var other = new OtherModule(); // sahnede degil, yalniz model (SetModel kacis yolu)
        m.SetModel(other);
        s.Update(0f);
        Check(view.Count == 99, "SetModel: farkli tip, kaynak yeniden cozuldu");
        m.SetModel(null);
        m.Total = 5;
        s.Update(0f);
        Check(view.Count == 5, "model null → modulun kendisi");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void Pseudo(Scene s)
    {
        var (root, view, m) = Setup(s, "pseudo");
        Bindings.Bind(view, "Active", "Open");
        Bindings.Bind(view, "Enabled", "Open");
        m.Open = true;
        s.Update(0f);
        Check(view.gameObject.activeSelf && view.enabled, "Active / Enabled pseudo hedefler (true)");
        m.Open = false;
        s.Update(0f);
        Check(!view.gameObject.activeSelf && !view.enabled, "Active=false + Enabled=false ayni frame");
        Check(view.Validated == 0, "pseudo hedef OnValidate tetiklemez");
        m.Open = true;
        s.Update(0f);
        Check(view.gameObject.activeSelf && view.enabled, "kendi Active'ini baglayan kayit kapaliyken de calisir (yeniden acilir)");
        // kapali ebeveyn altindaki kayit uyur
        var inner = new GameObject("pseudo-inner");
        inner.transform.SetParent(view.transform, false);
        var iv = inner.AddComponent<View>();
        Bindings.Bind(iv, "Count", "Total");
        m.Total = 3;
        s.Update(0f);
        Check(iv.Count == 3, "acik alt agac: yazildi");
        m.Open = false;
        m.Total = 4;
        s.Update(0f);
        Check(iv.Count == 3, "kapali alt agac: uyur");
        m.Open = true;
        s.Update(0f);
        Check(iv.Count == 4, "acilinca yazildi");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void Lifetime(Scene s)
    {
        var sys = s.GetSystem<BindingSystem>();
        int baseCount = sys.ActiveCount;
        var (root, view, m) = Setup(s, "life");
        Bindings.Bind(view, "Count", "Total");
        s.Update(0f);
        Check(sys.ActiveCount == baseCount + 1, "Bind: sisteme kayit");
        GameObject.Destroy(view);
        s.Update(0f);
        Check(sys.ActiveCount == baseCount, "component destroy: kayit dustu");
        var v2 = view.gameObject.AddComponent<View>();
        Bindings.Bind(v2, "Count", "Total");
        m.Total = 9;
        s.Update(0f);
        Check(v2.Count == 9, "yeni component bagi calisir");
        GameObject.Destroy(root);
        s.Update(0f);
        Check(sys.ActiveCount == baseCount, "GO destroy: kayit kalmadi");
        // context'i yok olan bag: hata yok, yeni context gelince baglanir
        var (root2, view2, _) = Setup(s, "life2");
        Bindings.Bind(view2, "Count", "Total");
        s.Update(0f);
        GameObject.Destroy(root2.GetComponent<LobbyModule>());
        s.Update(0f);
        s.Update(0f);
        var g = new GameObject("life2-newroot");
        g.AddComponent<LobbyModule>().Total = 12;
        root2.transform.SetParent(g.transform, false);
        s.Update(0f);
        Check(view2.Count == 12, "yeni context'e baglandi");
        // Instantiate: baglar kopyalanir
        var clone = GameObject.Instantiate(root2, g.transform);
        var cv = clone.GetComponentInChildren<View>();
        Check(cv != null && Bindings.SpecOf(cv, "Count") == "Total", "Instantiate bag kopyasi");
        s.Update(0f);
        Check(cv.Count == 12, "kopya bagi calisir");
        GameObject.Destroy(g);
        s.Update(0f);
        Check(sys.ActiveCount == baseCount, "temizlik");
    }

    static void EditModeFields(TypeCatalog catalog)
    {
        var prev = Scene.Active;
        var es = Scene.Create("binding-edit");
        es.Catalog = catalog;
        es.EditMode = true;
        Scene.SetActive(es);
        var go = new GameObject("edit");
        var m = go.AddComponent<LobbyModule>();
        var view = go.AddComponent<View>();
        Bindings.Bind(view, "Text", "Title");
        Bindings.Bind(view, "Alpha", "Half");
        view.Alpha = 0.25f;
        es.Update(0f, simulate: false);
        Check(view.Text == "sample", "edit modu: modul alanlari onizlenir");
        Check(view.Alpha == 0.25f, "edit modu: property kaynagi okunmaz (oyun kodu)");
        Scene.SetActive(prev);
        Scene.Unload(es);
    }

    static void EnumAndFormat(Scene s)
    {
        var (root, view, m) = Setup(s, "enum");
        Bindings.Bind(view, "Label", "State");
        Bindings.Bind(view, "Count", "State");
        Bindings.Bind(view, "Text", "Money|number:short");
        m.State = LobbyState.Ready;
        m.Money = 12_500;
        s.Update(0f);
        Check(view.Label == "Ready" && view.Count == 1, "enum → string hedefte ad, int hedefte deger");
        Check(view.Text == "12.5K", "format number:short (" + view.Text + ")");
        m.Money = 12_600;
        s.Update(0f);
        Check(view.Text == "12.6K", "format degisimde yeniden uygulanir");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void ClipLabel(Scene s)
    {
        var root = new GameObject("clip-root");
        var m = root.AddComponent<LobbyModule>();
        var go = new GameObject("clip");
        go.SetActive(false); // Awake (Rebuild) label'lar eklendikten sonra kossun
        go.transform.SetParent(root.transform, false);
        var mc = go.AddComponent<MovieClip>();
        mc.FrameCount = 30;
        mc.Fps = 30;
        mc.Loop = true;
        mc.PlayOnStart = false;
        mc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 0, Name = "Idle" });
        mc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 10, Name = "Ready" });
        mc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 20, Name = "Shake" });
        go.SetActive(true);
        Bindings.Bind(mc, "Label", "State");
        s.Update(0f);
        Check(mc.Label == "Idle" && mc.IsPlaying && mc.CurrentFrame == 0, "ilk Sync: Idle segmenti basladi");
        for (int i = 0; i < 12; i++) s.Update(1f / 30f);
        Check(!mc.IsPlaying && mc.CurrentFrame == 9, "segment sonunda son frame'de durdu (" + mc.CurrentFrame + ")");
        m.State = LobbyState.Ready;
        s.Update(0f);
        Check(mc.IsPlaying && mc.CurrentFrame == 10 && mc.Label == "Ready", "durum degisti: Ready segmenti basladi");
        for (int i = 0; i < 12; i++) s.Update(1f / 30f);
        Check(!mc.IsPlaying && mc.CurrentFrame == 19, "Ready segmenti 19'da durdu (" + mc.CurrentFrame + ")");
        m.Fire("Shake");
        Check(mc.IsPlaying && mc.CurrentFrame == 20, "Fire: tetik segmenti basladi");
        for (int i = 0; i < 12; i++) s.Update(1f / 30f);
        Check(!mc.IsPlaying && mc.CurrentFrame == 19 && mc.Label == "Ready", "tetik bitti: durum segmentinin son frame'ine dondu (" + mc.CurrentFrame + ")");
        m.Fire("Yok");
        Check(!mc.IsPlaying, "bilinmeyen tetik no-op");
        // cocuk modulun alt agacina girmez
        var sub = new GameObject("sub");
        sub.transform.SetParent(root.transform, false);
        sub.AddComponent<OtherModule>();
        var subClipGo = new GameObject("subclip");
        subClipGo.SetActive(false);
        subClipGo.transform.SetParent(sub.transform, false);
        var sc = subClipGo.AddComponent<MovieClip>();
        sc.PlayOnStart = false;
        sc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 0, Name = "Shake" });
        subClipGo.SetActive(true);
        s.Update(0f);
        sc.Stop();
        m.Fire("Shake");
        Check(!sc.IsPlaying, "Fire cocuk modulun alt agacina girmez");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void TwoWay(Scene s)
    {
        var (root, view, m) = Setup(s, "twoway");
        Bindings.Bind(view, "On", "Open");
        m.Open = true;
        s.Update(0f);
        Check(view.On, "kaynak → hedef");
        view.On = false; // kullanici degistirdi
        s.Update(0f);
        Check(!m.Open, "hedef → kaynak (geri yazim)");
        m.Open = true;
        view.On = false; // ayni frame ikisi de degisti: kaynak kazanir
        s.Update(0f);
        Check(m.Open && view.On, "cakismada kaynak kazanir");
        GameObject.Destroy(root);
        s.Update(0f);
    }

    static void ListViews(Scene s)
    {
        var sys = s.GetSystem<BindingSystem>();
        var root = new GameObject("list-root");
        var room = root.AddComponent<LobbyModule>();
        // sablon: pasif GO, icinde View + baglar (eleman context'i otomatik eklenir)
        var tpl = new GameObject("tpl");
        tpl.transform.SetParent(root.transform, false);
        tpl.SetActive(false);
        var tv = tpl.AddComponent<View>();
        Bindings.Bind(tv, "Text", "Name");
        Bindings.Bind(tv, "Count", "Score");
        var holder = new GameObject("list-holder");
        holder.transform.SetParent(root.transform, false);
        var lb = holder.AddComponent<ListBinding>();
        lb.Source = "Players";
        lb.Template = tpl;

        s.Update(0f);
        Check(lb.ViewCount == 0 && holder.transform.childCount == 0, "bos liste: gorunum yok");

        room.Players.Add(new PlayerModel { Id = 1, Name = "a", Score = 1 });
        room.Players.Add(new PlayerModel { Id = 2, Name = "b", Score = 2 });
        s.Update(0f);
        Check(lb.ViewCount == 2 && holder.transform.childCount == 2, "2 eleman → 2 gorunum (" + lb.ViewCount + ")");
        var v0 = lb.ViewAt(0)?.GetComponent<View>();
        var v1 = lb.ViewAt(1)?.GetComponent<View>();
        Check(v0 != null && v0.Text == "a" && v0.Count == 1 && v1 != null && v1.Text == "b" && v1.Count == 2,
            "gorunumler AYNI frame'de elemana baglandi");
        Check(lb.ViewAt(0).activeSelf && lb.ViewAt(0).GetComponent<BindingContext>() != null, "kopya aktif + eleman context'i");

        room.Players[1].Score = 20;
        s.Update(0f);
        Check(v1.Count == 20, "eleman alani degisimi yayildi");

        // ayni anahtar, yeni nesne (network snapshot): satir korunur, deger guncellenir
        room.Players[1] = new PlayerModel { Id = 2, Name = "b", Score = 21 };
        s.Update(0f);
        Check(v1.Count == 21 && ReferenceEquals(lb.ViewAt(1).GetComponent<View>(), v1), "IListKey: ayni anahtar → ayni satir, yeni deger");

        room.Players.Reverse();
        s.Update(0f);
        Check(ReferenceEquals(lb.ViewAt(0).GetComponent<View>(), v1) && v0.Text == "a" && v1.Text == "b"
              && holder.transform.GetChild(0).gameObject == lb.ViewAt(0) && holder.transform.GetChild(1).gameObject == lb.ViewAt(1),
            "kimlik sabit, eleman swap → gorunumler TASINDI (sibling sirasi liste sirasi)");

        room.Players.Add(new PlayerModel { Id = 3, Name = "c", Score = 3 });
        s.Update(0f);
        Check(lb.ViewCount == 3 && lb.ViewAt(2).GetComponent<View>().Text == "c", "buyume");

        room.Players.RemoveAt(0); // "b" cikti (Exit etiketi yok → aninda)
        s.Update(0f);
        Check(lb.ViewCount == 2 && holder.transform.childCount == 2 && v1.gameObject.IsDestroyed && !v0.gameObject.IsDestroyed && v0.Text == "a",
            "ortadan silme: CIKAN elemanin gorunumu yok edildi, digerleri kaldi");

        GameObject.Destroy(lb.ViewAt(1));
        s.Update(0f);
        Check(lb.ViewCount == 2 && !lb.ViewAt(1).IsDestroyed && lb.ViewAt(1).GetComponent<View>().Text == "c",
            "disaridan yok edilen gorunum yeniden yaratildi");

        // computed liste: filtre
        var holder2 = new GameObject("ready-holder");
        holder2.transform.SetParent(root.transform, false);
        var lb2 = holder2.AddComponent<ListBinding>();
        lb2.Source = "Ready";
        lb2.Template = tpl;
        room.Players[0].IsReady = true;
        s.Update(0f);
        Check(lb2.ViewCount == 1 && lb2.ViewAt(0).GetComponent<View>().Text == "a", "computed liste (filtre)");

        GameObject.Destroy(holder2);
        s.Update(0f);
        s.Update(0f);
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        s.Update(0f);
        long d = GC.GetAllocatedBytesForCurrentThread() - a0;
        Check(d == 0, "liste idle frame alloc 0 (" + d + " B)");

        room.Players.Clear();
        s.Update(0f);
        Check(lb.ViewCount == 0 && holder.transform.childCount == 0, "temizle: tum gorunumler gitti");

        // EXIT TETIGI: Enter(0-9) / Exit(10-19) etiketli klipli sablon
        var tplX = new GameObject("tplx");
        tplX.transform.SetParent(root.transform, false);
        tplX.SetActive(false);
        var tvx = tplX.AddComponent<View>();
        Bindings.Bind(tvx, "Text", "Name");
        var tmc = tplX.AddComponent<MovieClip>();
        tmc.FrameCount = 20; tmc.Fps = 30; tmc.Loop = false; tmc.PlayOnStart = false;
        tmc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 0, Name = "Enter" });
        tmc.Labels.Add(new DigitoyEngine.ClipLabel { Frame = 10, Name = "Exit" });
        var holderX = new GameObject("exit-holder");
        holderX.transform.SetParent(root.transform, false);
        var lbx = holderX.AddComponent<ListBinding>();
        lbx.Source = "Players";
        lbx.Template = tplX;
        room.Players.Add(new PlayerModel { Id = 1, Name = "a" });
        room.Players.Add(new PlayerModel { Id = 2, Name = "b" });
        room.Players.Add(new PlayerModel { Id = 3, Name = "c" });
        s.Update(0f);
        var xa = lbx.ViewAt(0); var xb = lbx.ViewAt(1); var xc = lbx.ViewAt(2);
        var xbClip = xb.GetComponent<MovieClip>();
        Check(lbx.ViewCount == 3 && xbClip != null && xbClip.IsPlaying && xbClip.CurrentFrame == 0, "Enter: dogan satirda Enter segmenti oynadi");
        for (int i = 0; i < 12; i++) s.Update(1f / 30f);
        Check(!xbClip.IsPlaying && xbClip.CurrentFrame == 9, "Enter segmenti bitti (" + xbClip.CurrentFrame + ")");

        room.Players.RemoveAt(1); // "b" cikti
        s.Update(0f);
        Check(lbx.ViewCount == 2 && lbx.ExitingCount == 1 && !xb.IsDestroyed && xbClip.IsPlaying && xbClip.CurrentFrame == 10,
            "Exit: satir yerinde, Exit segmenti basladi");
        Check(holderX.transform.childCount == 3 && holderX.transform.GetChild(1).gameObject == xb,
            "Exit sirasinda layout kaymadi (satir ayni sibling konumunda)");
        Check(lbx.ViewAt(0) == xa && lbx.ViewAt(1) == xc, "ViewAt yalniz canli satirlar");
        for (int i = 0; i < 4; i++) s.Update(1f / 30f);
        Check(!xb.IsDestroyed && lbx.ExitingCount == 1, "Exit surerken satir duruyor");

        // Exit sirasinda geri geldi: ayni gorunum + Enter
        room.Players.Insert(1, new PlayerModel { Id = 2, Name = "b2" });
        s.Update(0f);
        Check(lbx.ViewCount == 3 && lbx.ExitingCount == 0 && lbx.ViewAt(1) == xb && xbClip.IsPlaying && xbClip.CurrentFrame == 0
              && xb.GetComponent<View>().Text == "b2",
            "Exit iptal: ayni satir geri alindi, Enter yeniden, model tazelendi");

        room.Players.RemoveAt(1);
        s.Update(0f);
        for (int i = 0; i < 12; i++) s.Update(1f / 30f);
        Check(xb.IsDestroyed && lbx.ExitingCount == 0 && holderX.transform.childCount == 2, "Exit bitti: satir yok edildi, layout kaydi");

        // sira: yeni eleman basa eklendi → yeni gorunum basa tasindi
        room.Players.Insert(0, new PlayerModel { Id = 9, Name = "z" });
        s.Update(0f);
        Check(holderX.transform.GetChild(0).gameObject == lbx.ViewAt(0) && lbx.ViewAt(0).GetComponent<View>().Text == "z"
              && holderX.transform.GetChild(1).gameObject == xa, "basa ekleme: sibling sirasi liste sirasi");

        s.Update(0f);
        a0 = GC.GetAllocatedBytesForCurrentThread();
        s.Update(0f);
        d = GC.GetAllocatedBytesForCurrentThread() - a0;
        Check(d == 0, "exit'li liste idle frame alloc 0 (" + d + " B)");

        room.Players.Clear();
        s.Update(0f);
        Check(lbx.ViewCount == 0 && lbx.ExitingCount == 3, "temizle: hepsi Exit oynuyor");
        GameObject.Destroy(holderX);
        s.Update(0f);
        Check(xa.IsDestroyed, "ListBinding yok edilince Exit beklenmez");

        GameObject.Destroy(root);
        s.Update(0f);
        Check(sys.ListCount == 0, "yok edilen ListBinding kayittan dustu");
    }

    static void ZeroAlloc(Scene s)
    {
        const int N = 1000;
        var root = new GameObject("bench-root");
        var m = root.AddComponent<LobbyModule>();
        m.Total = 1; m.Title = "t";
        var views = new View[N];
        for (int i = 0; i < N; i++)
        {
            var go = new GameObject("b" + i);
            go.transform.SetParent(root.transform, false);
            views[i] = go.AddComponent<View>();
            Bindings.Bind(views[i], "Count", "Total");
            Bindings.Bind(views[i], "Text", "Title");
            Bindings.Bind(views[i], "Alpha", "Half");
        }
        s.Update(0f);
        s.Update(0f);
        var sw = Stopwatch.StartNew();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < 10; f++)
            s.Update(0f);
        double idle = sw.Elapsed.TotalMilliseconds / 10;
        long idleAlloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        a0 = GC.GetAllocatedBytesForCurrentThread();
        sw.Restart();
        for (int f = 0; f < 10; f++) { m.Total = f + 10; s.Update(0f); }
        double busy = sw.Elapsed.TotalMilliseconds / 10;
        long busyAlloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        Check(idleAlloc == 0, "sweep alloc 0 (degismeyen frame, " + idleAlloc + " B)");
        Check(busyAlloc == 0, "sweep alloc 0 (degisen frame, " + busyAlloc + " B)");
        Check(views[N - 1].Count == 19, "bench degerleri dogru");
        Console.WriteLine($"[binding] bench {N * 3} bind: idle {idle:F3} ms, degisen {busy:F3} ms / frame");
        GameObject.Destroy(root);
        s.Update(0f);
    }
}
#endif
