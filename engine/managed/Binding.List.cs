using System;
using System.Collections;

namespace DigitoyEngine;

// LISTE BAGLAMA (pull): en yakin BindingContext'teki (modul) bir IList'i cocuk gorunumlere yansitir.
// KIMLIK TABANLI: her eleman kendi gorunumune sahiptir (IListKey ise ListKey, degilse referans). Her frame
// liste okunur; yeni eleman → gorunum dogar (Prefab ya da Template klonu) + "Enter" tetigi; ayni anahtar yeni
// nesne → yalniz BindingContext.Model tazelenir (satirdaki "@bind" kayitlari deger kiyasini zaten yapar); sira
// degisince gorunum TASINIR (yeniden baglanmaz). Listeden cikan eleman: alt agactaki bir klip "Exit" etiketini
// taniyorsa gorunum YERINDE kalir (layout kaymaz) ve segment bitince yok edilir; tanimazsa aninda yok edilir.
// Exit oynarken eleman geri gelirse ayni gorunum geri alinir + "Enter". Struct listesi desteklenmez.
// Gorunumler yalniz Simulating sahnede uretilir (edit sahnesinde doc'a sizan runtime cocuk yok).
[ExecuteInEditMode]
[AddComponentMenu("Data/List Binding")]
public sealed class ListBinding : Component
{
    public const string EnterTrigger = "Enter";
    public const string ExitTrigger = "Exit";

    public string Source = "";    // modul uzerindeki liste yolu: "Players", "Me.Friends"
    public Prefab Prefab;         // eleman gorunumu (asset)
    public GameObject Template;   // Prefab yoksa klonlanacak sablon (hiyerarside PASIF tutulur)
    public Transform Container;   // bos = kendi transform'u

    enum SlotState : byte { Free, Live, Exiting }

    // Slot dizileri (sirasiz; liste sirasi _order'da). Free slot yeniden kullanilir.
    GameObject[] _views = Array.Empty<GameObject>();
    BindingContext[] _ctx = Array.Empty<BindingContext>();
    object[] _items = Array.Empty<object>();
    long[] _keys = Array.Empty<long>();
    SlotState[] _state = Array.Empty<SlotState>();
    int[] _stamp = Array.Empty<int>();      // bu turda gorulen slot (Sync sayaci)
    int _slotCount;                          // kullanilmis en yuksek slot + 1
    int[] _order = Array.Empty<int>();      // liste indeksi → slot
    int _viewCount;
    int _tick;
    Transform[] _desired = Array.Empty<Transform>(); // sira duzeltme gecici dizisi

    BindingContext _srcCtx;
    object _model;
    BindSource _src;
    bool _dirty = true;
    int _verSeen = -1;
    BindingSystem _sys;
    internal int _slot = -1;

    public int ViewCount => _viewCount;
    public GameObject ViewAt(int i) => (uint)i < (uint)_viewCount ? _views[_order[i]] : null;

    // Exit segmenti oynayan (listeden cikmis, henuz yok edilmemis) gorunum sayisi.
    public int ExitingCount
    {
        get
        {
            int c = 0;
            for (int s = 0; s < _slotCount; s++)
                if (_state[s] == SlotState.Exiting) c++;
            return c;
        }
    }

    public void Invalidate() => _dirty = true;

    protected internal override void OnEnable()
    {
        _sys = _gameObject._scene.GetSystem<BindingSystem>();
        _sys.Register(this);
        _dirty = true;
    }

    protected internal override void OnDisable()
    {
        _sys?.Unregister(this);
        _sys = null;
    }

    protected internal override void OnValidate() => _dirty = true;

    protected internal override void OnDestroy() => FreeAll();

    void Rebuild(BindingSystem sys, Scene scene)
    {
        _dirty = false;
        _verSeen = scene._structureVersion + sys._version;
        _src = null;
        _model = null;
        // Kendi GO'sundaki context eleman context'i DEGIL, kaynak context'tir (gorunumler cocukta dogar).
        _srcCtx = string.IsNullOrEmpty(Source) ? null : BindingSystem.FindContext(transform);
    }

    internal void Sync(BindingSystem sys, Scene scene)
    {
        if (_dirty || _verSeen != scene._structureVersion + sys._version || (_srcCtx != null && _srcCtx._destroyed))
            Rebuild(sys, scene);
        IList list = null;
        if (_srcCtx != null)
        {
            // Edit modunda property kaynaklari okunmaz (oyun kodu NRE): yalniz alan.
            object model = _srcCtx.Current();
            if (!ReferenceEquals(model, _model) || _src == null)
            {
                if (_model == null || model.GetType() != _model.GetType() || _src == null)
                    _src = sys.Resolve(model.GetType(), Source);
                _model = model;
            }
            if (_src != null && _src.IsList && (scene.Simulating || !_src.IsProperty))
                list = _src.Get(model).Ref as IList;
        }
        bool sim = scene.Simulating;
        int n = list != null && sim ? list.Count : 0;
        _tick++;

        // 1) Bakim: disaridan yok edilen gorunum slotu bosalir; Exit'i biten gider.
        for (int s = 0; s < _slotCount; s++)
        {
            if (_state[s] == SlotState.Free) continue;
            var v = _views[s];
            if (v == null || v.IsDestroyed || (_state[s] == SlotState.Exiting && (!sim || !Bindings.IsTriggerActive(v.transform, ExitTrigger))))
                Free(s);
        }

        // 2) Eslestirme: eleman → slot (kimlik), yoksa dogur.
        if (n > _order.Length)
            Array.Resize(ref _order, Math.Max(n, 8));
        for (int i = 0; i < n; i++)
        {
            var item = list[i];
            bool keyed = item is IListKey;
            long key = keyed ? ((IListKey)item).ListKey : 0;
            int s = Find(item, keyed, key);
            if (s < 0)
            {
                var view = Spawn(scene);
                if (view == null) { n = i; break; } // Prefab/Template yok: uretilemez
                s = Alloc();
                _views[s] = view;
                _ctx[s] = view.GetComponent<BindingContext>() ?? view.AddComponent<BindingContext>();
                _state[s] = SlotState.Live;
                _keys[s] = key;
                _items[s] = item;
                _ctx[s].SetModel(item);
                Bindings.Fire(view.transform, EnterTrigger);
            }
            else if (_state[s] == SlotState.Exiting)
            {
                // Exit oynarken geri geldi: ayni gorunum, Enter yeniden.
                _state[s] = SlotState.Live;
                _items[s] = item;
                _ctx[s].SetModel(item);
                Bindings.Fire(_views[s].transform, EnterTrigger);
            }
            else
            {
                _items[s] = item; // ayni anahtar, yeni nesne: modeli tazele (baglar deger kiyasi yapar)
                if (!ReferenceEquals(_ctx[s].Model, item))
                    _ctx[s].SetModel(item);
            }
            _stamp[s] = _tick;
            _order[i] = s;
        }
        _viewCount = n;

        // 3) Cikis: bu turda gorulmeyen Live slot → Exit tetigi; tepki yoksa aninda yok.
        for (int s = 0; s < _slotCount; s++)
        {
            if (_state[s] != SlotState.Live || _stamp[s] == _tick) continue;
            if (sim && Bindings.Fire(_views[s].transform, ExitTrigger) > 0)
                _state[s] = SlotState.Exiting;
            else
                Free(s);
        }

        // 4) Sira: Live gorunumler liste sirasinda; Exiting/yabanci cocuklar yerinde kalir.
        if (n > 0)
            EnsureOrder(n);
    }

    int Find(object item, bool keyed, long key)
    {
        for (int s = 0; s < _slotCount; s++)
        {
            if (_state[s] == SlotState.Free || _stamp[s] == _tick) continue;
            if (keyed ? (_keys[s] == key && _items[s] is IListKey) : ReferenceEquals(_items[s], item))
                return s;
        }
        return -1;
    }

    int Alloc()
    {
        for (int s = 0; s < _slotCount; s++)
            if (_state[s] == SlotState.Free) return s;
        if (_slotCount == _views.Length)
        {
            int cap = Math.Max(8, _views.Length * 2);
            Array.Resize(ref _views, cap);
            Array.Resize(ref _ctx, cap);
            Array.Resize(ref _items, cap);
            Array.Resize(ref _keys, cap);
            Array.Resize(ref _state, cap);
            Array.Resize(ref _stamp, cap);
        }
        return _slotCount++;
    }

    void Free(int s)
    {
        var v = _views[s];
        if (v != null && !v.IsDestroyed)
            GameObject.Destroy(v);
        _views[s] = null;
        _ctx[s] = null;
        _items[s] = null;
        _keys[s] = 0;
        _stamp[s] = 0;
        _state[s] = SlotState.Free;
        while (_slotCount > 0 && _state[_slotCount - 1] == SlotState.Free)
            _slotCount--;
    }

    void FreeAll()
    {
        for (int s = 0; s < _slotCount; s++)
            if (_state[s] != SlotState.Free) Free(s);
        _slotCount = 0;
        _viewCount = 0;
    }

    // Hizli yol: container cocuklari icinde Live gorunumler liste sirasiyla gorunuyorsa dokunma (O(cocuk)).
    // Degilse: Exiting/yabanci cocuklar konumunu korur, Live'lar kalan konumlara liste sirasiyla yerlesir.
    void EnsureOrder(int n)
    {
        var parent = Container != null ? Container : transform;
        int cursor = 0;
        int childCount = 0;
        for (var t = parent.FirstChild; t != null; t = t.NextSibling)
        {
            childCount++;
            if (cursor < n && ReferenceEquals(t._gameObject, _views[_order[cursor]]))
                cursor++;
        }
        if (cursor == n)
            return;
        if (_desired.Length < childCount)
            Array.Resize(ref _desired, Math.Max(childCount, 8));
        cursor = 0;
        int k = 0;
        for (var t = parent.FirstChild; t != null; t = t.NextSibling, k++)
            _desired[k] = IsLiveView(t._gameObject) ? _views[_order[cursor++]].transform : t;
        k = 0;
        for (var t = parent.FirstChild; t != null && k < childCount; k++)
        {
            var want = _desired[k];
            if (!ReferenceEquals(t, want))
                want.SetSiblingIndex(k);
            t = want.NextSibling;
        }
        Array.Clear(_desired, 0, childCount);
    }

    bool IsLiveView(GameObject go)
    {
        for (int s = 0; s < _slotCount; s++)
            if (_state[s] == SlotState.Live && ReferenceEquals(_views[s], go))
                return true;
        return false;
    }

    GameObject Spawn(Scene scene)
    {
        var parent = Container != null ? Container : transform;
        // Prefab/Instantiate GO'yu Scene.Active'e dogurur; sahip sahne baska olabilir (editor: edit + play).
        var prev = Scene.Active;
        Scene.SetActive(scene);
        try
        {
            if (Prefab != null)
                return Prefab.Instantiate(parent);
            if (Template != null && !Template.IsDestroyed)
            {
                var go = GameObject.Instantiate(Template, parent);
                if (go != null && !go.activeSelf)
                    go.SetActive(true); // sablon pasif tutulur; kopya canli
                return go;
            }
            return null;
        }
        finally
        {
            Scene.SetActive(prev);
        }
    }
}
