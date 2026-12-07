using System;
using System.Collections.Generic;
using System.Globalization;
using DigitoyEngine;
using DigitoyEngine.Editor;

namespace DigitoyEditor;

// DOC-KAYNAKLI Inspector: authored degerleri (SceneDoc) gosterir/duzenler —
// runtime akisi goruntuyu kirletmez. Her duzenleme doc'a yazilir + canliya
// patch basilir (EditorScene.Apply*). Kaydet doc'u yazar. Alan editorleri
// property modelinden (SerializedType semasi) uretilir; ref/liste v1 salt-okunur.
[MenuItem("Window/Inspector", 1)]
public sealed partial class InspectorPanel : EditorWindow
{
    Vec2 _scroll;
    Vec2 _assetScroll;
    string _inspectedTarget;

    internal const float RowH = 22f;
    // Etiket sutunu genisligi: her frame panel genisliginden turetilir (LabelWidthFor).
    float LabelW = 110f;

    public InspectorPanel() => Title = "Inspector";

    protected override void OnGui()
    {
        var es = App.EditScene;
        var vis = GuiClip.VisibleRect;
        string inspectedTarget = Selection.AssetPath != null
            ? "asset:" + Selection.AssetPath
            : "go:" + Selection.DocId;
        if (_inspectedTarget != inspectedTarget)
        {
            _inspectedTarget = inspectedTarget;
            _views.Clear();
            Gui.CancelNumericEdit();
            GuiUtility.KeyboardControl = 0;
        }
        if (DrawAssetInspector(vis))
            return;
        var g = es.FindGo(Selection.DocId);
        if (g == null)
        {
            Gui.Label(new Rect(4, 4, vis.width - 8, 20), "No selection");
            return;
        }

        _scroll = Gui.BeginScrollView(new Rect(0, 0, vis.width, vis.height), _scroll,
            new Rect(0, 0, vis.width - 20, MeasureHeight(g)));
        float w = vis.width - 24;
        LabelW = LabelWidthFor(w);
        float y = 4;

        bool active = Gui.Toggle(new Rect(4, y, 18, 18), g.Active);
        if (active != g.Active)
            es.SetActive(g, active);
        // GO adi: yazildikca doc'a (NameOp coalesce'li). Secim degisince buffer tazelenir.
        if (_nameForId != g.Id)
        {
            _nameForId = g.Id;
            _nameLen = Math.Min(g.Name.Length, _nameBuf.Length);
            g.Name.CopyTo(0, _nameBuf, 0, _nameLen);
        }
        Gui.TextField(new Rect(28, y, w - 28, 20), _nameBuf, ref _nameLen);
        if (!BufferEquals(g.Name))
        {
            // Yalniz odakliyken tampon doc'a yazilir; odaksizken fark DIS degisikliktir (RPC scene.rename, undo) →
            // tampon doc'tan tazelenir, yoksa eski ad her frame geri basilirdi.
            if (GuiUtility.KeyboardControl == GuiUtility.LastControlID)
                es.SetName(g, new string(_nameBuf, 0, _nameLen));
            else
            {
                _nameLen = Math.Min(g.Name.Length, _nameBuf.Length);
                g.Name.CopyTo(0, _nameBuf, 0, _nameLen);
            }
        }
        y += RowH + 4;

        // Layer: kamera cullingMask yonlendirme biti (8 layer, cocuklara miras yok).
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(new Rect(28, y, 60, 18), "Layer", LabelFont, LabelColor, false, 2);
        int layer = Gui.ComboBox(new Rect(84, y, 160, 18), g.Layer, _layerNames);
        if (layer != g.Layer)
            es.SetLayer(g, layer);
        y += RowH + 2;

        // Prefab kaynagi (GO duzeyi): baslik + Overrides paneli + serit gostergeleri.
        SceneDoc.GoDoc prefabSrc = null;
        bool prefabChild = false;
        var instRoot = es.Doc.PrefabRootOf(g);
        if (es.Doc.TryGetPrefabSource(g, App.Assets, out _, out var srcNode0, out var rootRec0))
        {
            prefabSrc = srcNode0;
            prefabChild = g != rootRec0; // kok transform/ad instance'a aittir
        }
        if (instRoot != null)
            DrawPrefabHeader(es, instRoot, ref y, w);
        // Tema modu: tabandan farkli GO ise tema basligi + Revert to base (katman = Doc - Base).
        var baseNode = es.BaseNodeOf(g);
        if (es.ThemeMode)
            DrawThemeHeader(es, g, baseNode, ref y, w);

        Header(ref y, w, "Transform");
        // Driven pozisyon (ITransformDriver, orn. layout): soluk salt-okunur satir,
        // canli (hesaplanmis) deger gosterilir — Unity driven-property gorunumu.
        var liveGo = es.Live(g.Id);
        bool posDriven = liveGo != null
            && (TransformDriver.Driven(liveGo, out _) & DrivenTransformProperties.Position) != 0;
        Vec3 pos;
        if (posDriven)
        {
            Vec3RowDisabled(ref y, w, "Position", liveGo.transform.localPosition);
            pos = g.Pos;
        }
        else
        {
            pos = Vec3RowPrefab(ref y, w, "Position", g.Pos, prefabChild ? prefabSrc.Pos : null, baseNode?.Pos);
        }
        var rot = Vec3RowPrefab(ref y, w, "Rotation", g.Rot, prefabChild ? prefabSrc.Rot : null, baseNode?.Rot);
        var scale = Vec3RowPrefab(ref y, w, "Scale", g.Scale, prefabChild ? prefabSrc.Scale : null, baseNode?.Scale);
        if (!Same(pos, g.Pos) || !Same(rot, g.Rot) || !Same(scale, g.Scale))
            es.SetTransform(g, pos, rot, scale);
        y += 4;

        int compIndex = 0;
        foreach (var cd in g.Components)
        {
            long ckey = CompKey(g.Id, compIndex);
            bool open = !_collapsed.Contains(ckey);
            DrawHeaderBar(y, 0, w + 12);
            float cy = y + (HeaderH - 18) * 0.5f;
            bool en = Gui.Toggle(new Rect(26, cy, 18, 18), cd.Enabled);
            if (en != cd.Enabled)
                es.SetEnabled(g, cd, en);
            if (Event.Current.Type == EventType.Repaint)
            {
                GuiRenderer.DrawTextIn(new Rect(4, y, 18, HeaderH), open ? "\u25be" : "\u25b8",
                    HeaderFont, ArrowColor, false, 2);
                GuiRenderer.DrawTextIn(new Rect(48, y, w - 72, HeaderH), Nicify(cd.Type),
                    HeaderFont, HeaderTextColor, false, 2);
            }
            if (Gui.Button(new Rect(w - 20, cy, 18, 18), "x"))
            {
                es.RemoveComponent(g, cd);
                break; // koleksiyon degisti: bu frame'i kes, sonraki pass taze cizer
            }
            // Baslik tiklamasi katlar/acar (toggle ve x kendi event'ini once yutar).
            if (HeaderClick(new Rect(0, y, w - 26, HeaderH)))
            {
                if (open) _collapsed.Add(ckey);
                else _collapsed.Remove(ckey);
            }
            y += HeaderH + 4;
            if (!open)
            {
                compIndex++;
                continue;
            }

            var entry = App.Catalog?.Find(cd.Type);
            if (entry == null)
            {
                if (Event.Current.Type == EventType.Repaint)
                    GuiRenderer.DrawTextIn(new Rect(12, y, w - 12, 18), "(missing script)",
                        LabelFont, LabelDimColor, false, 2);
                y += RowH;
                compIndex++;
                continue;
            }
            // Prefab kaynagi (varsa): alan override gostergesi + Revert/Apply icin.
            SceneDoc.CompDoc prefabComp = null;
            Dictionary<int, int> prefabMap = null;
            if (es.Doc.TryGetPrefabSource(g, App.Assets, out _, out var srcNode, out var rootRec))
            {
                prefabComp = SceneDoc.FindCompByAddress(srcNode, SceneDoc.CompAddressOf(g, cd));
                prefabMap = rootRec.PrefabIds;
            }
            if (entry.Previewable)
            {
                // Jenerik preview: Begin/Stop + Restart — component hicbir sey bilmez,
                // bitis doc'tan reload (izler olur), duzenlemeler (Commit->doc) yasar.
                int ci = g.Components.IndexOf(cd);
                bool owner = PreviewSession.IsOwner(g.Id, ci);
                if (Gui.Button(new Rect(12, y, 80, 18), owner ? "Stop" : "Preview"))
                {
                    if (owner) PreviewSession.End();
                    else PreviewSession.Begin(g.Id, ci);
                }
                if (owner && Gui.Button(new Rect(96, y, 80, 18), "Restart"))
                    PreviewSession.Restart();
                y += RowH;
            }
            var view = GetView(es, g, cd, compIndex, entry.Schema);
            var baseComp = es.BaseCompOf(g, cd);
            foreach (var grp in view.Groups)
            {
                if (view.Grouped && !CategoryHeader(ref y, w, cd.Type, grp.Name))
                    continue;
                foreach (var f in grp.Fields)
                {
                    if (AnchorPresetTargets(entry.Schema, f, out var aMax, out var aPivot, out var aPos, out var aW, out var aH))
                        DrawAnchorPresets(es, g, cd, f, aMax, aPivot, aPos, aW, aH, ref y, w);
                    DrawField(es, g, cd, f, ref y, w, prefabComp, prefabMap, baseComp);
                    if (NativeSizeTargets(entry.Schema, f, out var widthField, out var heightField))
                        DrawSetNativeSize(es, g, cd, f, widthField, heightField, ref y, w);
                }
            }
            DrawBindSection(es, g, cd, compIndex, entry.Schema, ref y, w);
            y += 6;
            compIndex++;
        }

        // Add Component: native popup (filtre + [AddComponentMenu] gruplari).
        y += 6;
        float addW = Math.Min(w - 24, 220f);
        if (Gui.Button(new Rect(12 + (w - 24 - addW) * 0.5f, y, addW, 22), "Add Component"))
            AddComponentPopup.Show(g.Id);
        y += RowH + 4;
        Gui.EndScrollView();
    }

    bool _showOverrides;
    // Katlanmis component'ler: key = (goId << 32) | compIndex. Default: acik.
    readonly HashSet<long> _collapsed = new();
    static readonly int _hdrHash = "InspectorCompHeader".GetHashCode();

    static long CompKey(int goId, int compIndex) => ((long)goId << 32) | (uint)compIndex;

    // Cizimsiz tiklama kontrolu (baslik arka planini kendimiz cizeriz).
    static bool HeaderClick(in Rect rect)
    {
        int id = GuiUtility.GetControlID(_hdrHash, FocusType.Passive);
        var ev = Event.Current;
        switch (ev.GetTypeForControl(id))
        {
            case EventType.MouseDown:
                if (rect.Contains(ev.MousePosition))
                {
                    GuiUtility.HotControl = id;
                    ev.Use();
                }
                break;
            case EventType.MouseDrag:
                if (GuiUtility.HotControl == id)
                    ev.Use();
                break;
            case EventType.MouseUp:
                if (GuiUtility.HotControl == id)
                {
                    GuiUtility.HotControl = 0;
                    ev.Use();
                    return rect.Contains(ev.MousePosition);
                }
                break;
        }
        return false;
    }

    // --- .asset dosyasi duzenleme: sema uzerinden dogrudan nesneye, her degisiklik
    // dosyaya yazilir (v1 undo'suz). Editor tip BILMEZ: tip adi dosyadan, sinif
    // [Serializable] taramasindan (App.AssetTypes) gelir. ---
    string _aPath;
    bool _aIsMeta; // importer ayarlari (.meta "importer:" blogu) duzenleniyor
    // Importer ayarlari BEKLEYEN model (Unity): degisiklikler bellekte birikir, Apply (ya da secim degisimi /
    // Play) meta'ya yazip reimport eder. Her tusta ~1 s font pisirmesin. .asset nesneleri anindadir.
    bool _aDirty;
    static InspectorPanel _instance;
    int _aSeenChange = -1;
    AssetImporter _aPreview; // onizleme cizen importer (secim degisince HidePreview)
    string _aPreviewRel;
    readonly ObjectDrawer _aDrawer = new() { KeyPrefix = "a:" };
    object _aObj => _aDrawer.Target;

    void HideAssetPreview()
    {
        _aPreview?.HidePreview();
        _aPreview = null;
        _aPreviewRel = null;
    }

    bool DrawAssetInspector(in Rect vis)
    {
        _instance = this;
        string path = Selection.AssetPath;
        if (path == null)
        {
            FlushPendingSettings();
            HideAssetPreview();
            return false;
        }
        bool isAsset = path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase);
        ImportPipeline.Entry importer = null;
        string rel = null;
        if (!isAsset)
        {
            rel = RelAssetPath(path);
            importer = rel != null ? ImportPipeline.ImporterFor(rel) : null;
            if (importer?.SettingsType == null)
            {
                FlushPendingSettings();
                HideAssetPreview();
                return false;
            }
        }
        else
        {
            // Importer'li .asset (AtlasGroup): ayarlar YAML'dan duzenlenir, importer yalniz onizleme (uretilen sayfa) cizer.
            rel = RelAssetPath(path);
            importer = rel != null ? ImportPipeline.ImporterFor(rel) : null;
        }
        // Dosya diskte degistiyse (watcher) cache dusur: taze degerler gorunsun.
        if (_aSeenChange != AssetWatcher.AssetChangeVersion)
        {
            _aSeenChange = AssetWatcher.AssetChangeVersion;
            if (_aPath != null && string.Equals(System.IO.Path.GetFullPath(_aPath),
                    AssetWatcher.LastChangedAsset, StringComparison.OrdinalIgnoreCase))
            {
                if (_aDirty)
                    EditorLog.Warning($"[inspector] {System.IO.Path.GetFileName(_aPath)} changed on disk; pending import settings discarded");
                _aDirty = false;
                _aPath = null;
            }
        }
        if (_aPath != path)
        {
            FlushPendingSettings(); // onceki asset'in bekleyen ayarlari uygulanir (auto-apply)
            _aPath = path;
            _aIsMeta = !isAsset;
            _aDrawer.Unbind();
            if (_aPreviewRel != rel)
                HideAssetPreview();
            if (isAsset)
            {
                string tn = ObjectSerializer.TypeNameOf(path);
                // [CreateAssetMenu] tipleri + katalogdaki her [Asset] tipi (konvansiyonla yasayan FontTable gibi
                // menusuz asset'ler de jenerik inspector'da duzenlenir).
                var t = App.AssetTypes.Find(x => x.Name == tn)
                    ?? (App.Catalog?.Find(tn) is { IsAsset: true } ce ? ce.Type : null);
                if (t != null)
                {
                    // [Asset] veri nesnesi: AssetDatabase'in CANLI instance'i duzenlenir (Play'deki component'ler
                    // ayni nesneyi gorur; kaydetmek yeniden yukleme gerektirmez). Importer'li .asset (AtlasGroup)
                    // ya da katalogda olmayan tip: ayri kopya.
                    string arel = RelAssetPath(path);
                    object obj = arel != null && ImportPipeline.ImporterFor(arel) == null && App.Catalog.Find(t) is { IsAsset: true }
                        ? App.Assets.LoadObject(arel)
                        : null;
                    if (obj == null)
                    {
                        obj = Activator.CreateInstance(t);
                        ObjectSerializer.LoadInto(obj, path, App.Assets);
                    }
                    _aDrawer.Bind(obj);
                }
            }
            else
            {
                _aDrawer.Bind(ImportPipeline.LoadSettings(rel, importer));
            }
        }
        float previewH = importer != null && rel != null ? importer.Instance.PreviewHeight(rel) : 0f;
        // Alt oge secimi (container icinden): sahibin ayarlarinin USTUNDE kucuk resim + kimlik basligi.
        string sub = Selection.AssetSub;
        float subH = sub != null && rel != null ? SubHeaderH + 6 : 0f;
        float contentHeight = 4 + subH + HeaderH + 6 + _aDrawer.Measure() + 8 + (previewH > 0 ? previewH + 8 : 0);
        _assetScroll = Gui.BeginScrollView(new Rect(0, 0, vis.width, vis.height), _assetScroll,
            new Rect(0, 0, vis.width - 20, contentHeight));
        float w = vis.width - 24;
        LabelW = LabelWidthFor(w);
        _aDrawer.LabelW = LabelW;
        float y = 4;
        if (subH > 0)
        {
            DrawSubAssetHeader(rel, sub, y, w + 12);
            y += subH;
        }
        DrawHeaderBar(y, 0, w + 12);
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(new Rect(8, y, w - 8 - (_aIsMeta ? 130 : 0), HeaderH),
                System.IO.Path.GetFileName(path) + (_aIsMeta && _aDirty ? " *" : "") + (_aIsMeta ? "  (" + Nicify(importer.Type.Name) + ")" : ""),
                HeaderFont, HeaderTextColor, false, 2);
        if (_aIsMeta)
        {
            // Kontrol sayisi sabit: butonlar hep cizilir, dirty degilken tiklama etkisiz.
            bool revert = Gui.Button(new Rect(w - 116, y + 3, 56, HeaderH - 6), "Revert");
            bool apply = Gui.Button(new Rect(w - 56, y + 3, 56, HeaderH - 6), _aDirty ? "Apply" : "Applied");
            if (_aDirty && revert)
            {
                _aDrawer.Bind(ImportPipeline.LoadSettings(rel, importer));
                _aDirty = false;
            }
            else if (_aDirty && apply)
                ApplyAssetSettings();
        }
        y += HeaderH + 6;
        if (_aObj == null)
        {
            Gui.Label(new Rect(4, y, vis.width - 8, 20), "(unknown asset type)");
            Gui.EndScrollView();
            return true;
        }
        if (_aDrawer.Draw(ref y, w, SaveAssetNow))
            SaveAssetNow();
        if (previewH > 0)
        {
            if (_aPreview != importer.Instance)
            {
                HideAssetPreview();
                _aPreview = importer.Instance;
            }
            _aPreviewRel = rel;
            y += 8;
            importer.Instance.DrawPreview(rel, new Rect(4, y, w + 4, previewH));
        }
        Gui.EndScrollView();
        return true;
    }

    const float SubHeaderH = 72f;

    // Alt oge basligi: kucuk resim + ad/kimlik/tip/boyut. Salt bilgi (alt ogenin kendi ayari yok; sahibininki altta).
    void DrawSubAssetHeader(string ownerRel, string id, float y, float w)
    {
        if (Event.Current.Type != EventType.Repaint)
            return;
        GuiRenderer.DrawRect(new Rect(2, y, w, SubHeaderH), new Color(40, 44, 56, 255), 0);
        var thumb = new Rect(8, y + 6, SubHeaderH - 12, SubHeaderH - 12);
        GuiRenderer.DrawRect(thumb, new Color(30, 32, 40, 255), 1);
        string key = ownerRel + "#" + id;
        ThumbnailCache.Draw(key, new Rect(thumb.x + 2, thumb.y + 2, thumb.width - 4, thumb.height - 4), 2);
        float tx = thumb.xMax + 10, tw = w - tx - 4;
        if (SubAssets.TryGetEntry(ownerRel, id, out var e))
        {
            GuiRenderer.DrawTextIn(new Rect(tx, y + 6, tw, 20), e.Name, HeaderFont, HeaderTextColor, false, 2);
            GuiRenderer.DrawTextIn(new Rect(tx, y + 26, tw, 18), $"{e.Type}  ·  {e.Width}x{e.Height}", SmallFont, LabelColor, false, 2);
        }
        else
            GuiRenderer.DrawTextIn(new Rect(tx, y + 6, tw, 20), id + "  (not in index)", HeaderFont, HeaderTextColor, false, 2);
        GuiRenderer.DrawTextIn(new Rect(tx, y + 46, tw, 18), key, SmallFont, RefTextColor, false, 2);
    }

    // Secili asset'in Assets'e goreli anahtari (Selection tam yol tutar).
    static string RelAssetPath(string fullPath)
    {
        var assets = App.Assets;
        if (assets?.Root == null)
            return null;
        string root = System.IO.Path.GetFullPath(assets.Root);
        string full = System.IO.Path.GetFullPath(fullPath);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return null;
        return System.IO.Path.GetRelativePath(root, full).Replace('\\', '/');
    }

    DocNode _ovCache;
    int _ovFrame = -1;
    int _ovRootId;

    // Instance'in override listesi (frame basina bir kez diff'lenir; yaml diff'iyle ayni yol).
    // KRITIK: bir kontrol basiliyken (drag) liste DONDURULUR — satir sayisi degisirse
    // sirali control-ID'ler kayar ve drag baska alana akar (pos/rot hayalet override'i).
    DocNode Overrides(EditorScene es, SceneDoc.GoDoc instRoot)
    {
        bool frozen = (GuiUtility.HotControl != 0 || GuiUtility.KeyboardControl != 0)
            && _ovRootId == instRoot.Id && _ovFrame >= 0;
        if (frozen || (_ovFrame == Time.frameCount && _ovRootId == instRoot.Id))
            return _ovCache;
        _ovFrame = Time.frameCount;
        _ovRootId = instRoot.Id;
        _ovCache = es.Doc.BuildOverrides(instRoot, App.Catalog, App.Assets);
        return _ovCache;
    }

    // Tema basligi: calisilan tema + bu GO tabandan farkli mi ("theme-only" = tabanda yok) + Revert to base.
    void DrawThemeHeader(EditorScene es, SceneDoc.GoDoc g, SceneDoc.GoDoc baseNode, ref float y, float w)
    {
        bool differs = baseNode == null || NodeDiffers(es, g, baseNode);
        if (Event.Current.Type == EventType.Repaint)
        {
            GuiRenderer.DrawRect(new Rect(2, y, w, 20), new Color(64, 50, 34, 255), 0);
            string txt = "Theme: " + es.Theme + (baseNode == null ? " (theme-only object)" : differs ? " (modified)" : "");
            GuiRenderer.DrawTextIn(new Rect(8, y, w - 130, 20), txt, SmallFont, ThemeStripColor, false, 2);
        }
        if (baseNode != null && differs && Gui.Button(new Rect(w - 120, y + 1, 118, 18), "Revert to base"))
            es.RevertNodeToBase(g);
        y += RowH + 2;
    }

    static bool NodeDiffers(EditorScene es, SceneDoc.GoDoc g, SceneDoc.GoDoc b)
    {
        if (g.Name != b.Name || g.Active != b.Active || g.Layer != b.Layer || g.Parent != b.Parent
            || !Same(g.Pos, b.Pos) || !Same(g.Rot, b.Rot) || !Same(g.Scale, b.Scale) || g.Components.Count != b.Components.Count)
            return true;
        for (int i = 0; i < g.Components.Count; i++)
        {
            var cd = g.Components[i];
            var bc = SceneDoc.FindCompByAddress(b, SceneDoc.CompAddressOf(g, cd));
            if (bc == null || bc.Enabled != cd.Enabled)
                return true;
            var entry = App.Catalog?.Find(cd.Type);
            if (entry == null)
                continue;
            foreach (var f in entry.Schema)
            {
                var a = FindProp(cd, f);
                var bv = FindProp(bc, f);
                if (!(a == null && bv == null) && !DocNode.Equal(a, bv))
                    return true;
            }
        }
        return false;
    }

    // Unity modeli: instance basligi + acilir Overrides listesi (Revert/Apply burada).
    void DrawPrefabHeader(EditorScene es, SceneDoc.GoDoc instRoot, ref float y, float w)
    {
        var ovs = Overrides(es, instRoot);
        int n = ovs?.Items.Count ?? 0;
        if (Event.Current.Type == EventType.Repaint)
        {
            GuiRenderer.DrawRect(new Rect(2, y, w, 20), new Color(38, 46, 66, 255), 0);
            string ppath = App.Assets?.ResolvePath(instRoot.PrefabGuid) ?? "?";
            int slash = ppath.LastIndexOf('/');
            if (slash >= 0) ppath = ppath[(slash + 1)..];
            int dot = ppath.IndexOf('.');
            if (dot > 0) ppath = ppath[..dot];
            GuiRenderer.DrawTextIn(new Rect(8, y, w - 180, 20), "Prefab: " + ppath, SmallFont,
                new Color(150, 180, 235, 255), false, 2);
        }
        if (Gui.Button(new Rect(w - 170, y + 1, 46, 18), "Open"))
        {
            string rel = App.Assets?.ResolvePath(instRoot.PrefabGuid);
            if (!string.IsNullOrEmpty(rel))
                App.OpenPrefab(System.IO.Path.Combine(App.Assets.Root, rel));
        }
        if (Gui.Button(new Rect(w - 120, y + 1, 118, 18),
                _showOverrides ? $"Overrides ({n}) -" : $"Overrides ({n}) +"))
            _showOverrides = !_showOverrides;
        y += RowH + 2;
        if (!_showOverrides || ovs == null)
            return;

        foreach (var o in ovs.Items)
        {
            int local = int.TryParse(o.GetScalar("node"), out int l) ? l : 0;
            string comp = o.GetScalar("comp", null);
            string prop = o.GetScalar("prop");
            instRoot.PrefabIds.TryGetValue(local, out int sceneId);
            var tg = es.FindGo(sceneId);
            if (tg == null)
                continue;

            bool canApply = TryDescribe(es, tg, comp, prop, out string label, out var apply, out var revert);
            if (Event.Current.Type == EventType.Repaint)
                GuiRenderer.DrawTextIn(new Rect(12, y, w - 130, 18), label, SmallFont,
                    new Color(200, 205, 215, 255), false, 2);
            if (Gui.Button(new Rect(w - 118, y, 56, 18), "Revert"))
            {
                revert?.Invoke();
                break; // liste degisti: bu frame'i kes
            }
            if (canApply && Gui.Button(new Rect(w - 58, y, 56, 18), "Apply"))
            {
                apply?.Invoke();
                break;
            }
            y += RowH - 2;
        }
        y += 4;
    }

    // Override girdisini cozer: okunur etiket + revert/apply eylemleri.
    // canApply=false: yalniz Revert (removeComp/addComp/enabled apply'i v2).
    bool TryDescribe(EditorScene es, SceneDoc.GoDoc tg, string comp, string prop,
        out string label, out Action apply, out Action revert)
    {
        apply = null;
        revert = null;
        if (string.IsNullOrEmpty(comp))
        {
            if (prop == "addComp")
            {
                label = tg.Name + ": + component (instance)";
                var last = tg.Components.Count > 0 ? tg.Components[^1] : null;
                revert = () => { if (last != null) es.RemoveComponent(tg, last); };
                return false;
            }
            label = tg.Name + "." + prop;
            bool ok = es.Doc.TryGetPrefabSource(tg, App.Assets, out _, out var src, out var root2);
            revert = () =>
            {
                if (!ok)
                    return;
                switch (prop)
                {
                    case "pos": es.SetTransform(tg, src.Pos, tg.Rot, tg.Scale); break;
                    case "rot": es.SetTransform(tg, tg.Pos, src.Rot, tg.Scale); break;
                    case "scale": es.SetTransform(tg, tg.Pos, tg.Rot, src.Scale); break;
                    case "name": es.SetName(tg, src.Name); break;
                    case "active": es.SetActive(tg, src.Active); break;
                }
            };
            apply = () => es.ApplyNodeFieldToPrefab(tg, prop);
            return prop is "pos" or "rot" or "scale" or "name" or "active";
        }
        var cd = SceneDoc.FindCompByAddress(tg, comp);
        if (prop == "removeComp")
        {
            label = tg.Name + "." + comp + " removed";
            bool ok2 = es.Doc.TryGetPrefabSource(tg, App.Assets, out _, out var src2, out var root3);
            revert = () =>
            {
                var pcd = ok2 ? SceneDoc.FindCompByAddress(src2, comp) : null;
                if (pcd != null)
                    es.RestoreComponent(tg, pcd, root3.PrefabIds);
            };
            return false;
        }
        label = tg.Name + "." + comp + "." + prop;
        if (cd == null)
            return false;
        if (prop == "enabled")
        {
            bool ok3 = es.Doc.TryGetPrefabSource(tg, App.Assets, out _, out var src3, out _);
            var pcd3 = ok3 ? SceneDoc.FindCompByAddress(src3, comp) : null;
            revert = () => { if (pcd3 != null) es.SetEnabled(tg, cd, pcd3.Enabled); };
            return false;
        }
        var entry = App.Catalog?.Find(cd.Type);
        var f = entry != null ? SerializedType.Find(entry.Schema, prop) : null;
        if (f == null)
            return false;
        bool ok4 = es.Doc.TryGetPrefabSource(tg, App.Assets, out _, out var src4, out var root4);
        var pcd4 = ok4 ? SceneDoc.FindCompByAddress(src4, comp) : null;
        revert = () =>
        {
            if (pcd4 != null)
                es.RevertField(tg, cd, f, SceneDoc.RemappedPrefabValue(pcd4, f, root4.PrefabIds));
        };
        apply = () => es.ApplyFieldToPrefab(tg, cd, f);
        return true;
    }
    readonly char[] _nameBuf = new char[64];
    int _nameLen;
    int _nameForId;

    static readonly string[] _layerNames =
        { "Default", "Layer 1", "Layer 2", "Layer 3", "Layer 4", "Layer 5", "Layer 6", "UI" };

    bool BufferEquals(string s)
    {
        if (s.Length != _nameLen)
            return false;
        for (int i = 0; i < _nameLen; i++)
            if (s[i] != _nameBuf[i])
                return false;
        return true;
    }

    void DrawField(EditorScene es, SceneDoc.GoDoc g, SceneDoc.CompDoc cd,
        SerializedType.FieldSchema f, ref float y, float w,
        SceneDoc.CompDoc prefabComp = null, Dictionary<int, int> prefabMap = null, SceneDoc.CompDoc baseComp = null)
    {
        var node = FindProp(cd, f);

        // Prefab override tespiti: prefab'in remap'li degeriyle yapisal kiyas.
        // Yalniz GOSTERGE (mavi serit) — Revert/Apply tepedeki Overrides panelinden (Unity modeli).
        DocNode prefabVal = prefabComp != null ? SceneDoc.RemappedPrefabValue(prefabComp, f, prefabMap) : null;
        bool overridden = prefabComp != null && !(node == null && prefabVal == null)
            && !DocNode.Equal(node, prefabVal);
        if (overridden && Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawRect(new Rect(4, y + 1, 3, 16), PrefabStripColor, 1);
        // Tema farki (Base'den): ikinci serit, tema rengi (prefab seridiyle yan yana durabilir).
        if (baseComp != null)
        {
            var bv = FindProp(baseComp, f);
            if (!(node == null && bv == null) && !DocNode.Equal(node, bv) && Event.Current.Type == EventType.Repaint)
                GuiRenderer.DrawRect(new Rect(8, y + 1, 3, 16), ThemeStripColor, 1);
        }

        // Veri bagi (alan@bind): mor serit — degeri runtime'da modul yazar.
        if (Event.Current.Type == EventType.Repaint && IsBound(cd, f.Name))
            GuiRenderer.DrawRect(new Rect(0, y + 1, 3, 16), BindStripColor, 1);

        if (IsLocCandidate(f))
        {
            DrawLocField(es, g, cd, f, node, ref y, w);
            return;
        }
        DrawDocRootField(es, g, cd, f, node, ref y, w);
    }

    static DocNode FindProp(SceneDoc.CompDoc cd, SerializedType.FieldSchema f)
        => EditorScene.FindProp(cd, f);

    // Sema konvansiyonu (tip-ozel kod yok): Sprite tipli asset alaninin kardesleri
    // arasinda float Width/Height (buyuk-kucuk harf duyarsiz; LayoutBox width/height)
    // varsa sprite satirinin altina "Set Native Size" satiri gelir. Olcum ve cizim
    // AYNI kosulu kullanmali.
    static bool NativeSizeTargets(SerializedType.FieldSchema[] schema, SerializedType.FieldSchema f,
        out SerializedType.FieldSchema widthField, out SerializedType.FieldSchema heightField)
    {
        widthField = heightField = null;
        if (f.Kind != SerializedType.Kind.Asset || f.FieldType != typeof(Sprite))
            return false;
        foreach (var sibling in schema)
        {
            if (sibling.Kind != SerializedType.Kind.Float)
                continue;
            if (string.Equals(sibling.Name, "Width", StringComparison.OrdinalIgnoreCase))
                widthField = sibling;
            else if (string.Equals(sibling.Name, "Height", StringComparison.OrdinalIgnoreCase))
                heightField = sibling;
        }
        return widthField != null && heightField != null;
    }

    void DrawSetNativeSize(EditorScene es, SceneDoc.GoDoc g, SceneDoc.CompDoc cd,
        SerializedType.FieldSchema spriteField, SerializedType.FieldSchema widthField,
        SerializedType.FieldSchema heightField, ref float y, float w)
    {
        string guid = FindProp(cd, spriteField)?.Scalar;
        var sprite = string.IsNullOrEmpty(guid) ? null
            : App.Assets?.LoadAsset(guid, typeof(Sprite)) as Sprite;
        // Async yukleme bitmeden LogicalWidth 0 olabilir: buton yine cizilir, tiklama etkisizdir.
        bool ready = sprite != null && sprite.LogicalWidth > 0;
        float bw = Math.Min(w - LabelW - 12, 120f);
        if (Gui.Button(new Rect(12 + LabelW, y, bw, 18), "Set Native Size") && ready)
        {
            string width = sprite.LogicalWidth.ToString(CultureInfo.InvariantCulture);
            string height = sprite.LogicalHeight.ToString(CultureInfo.InvariantCulture);
            var oldW = FindProp(cd, widthField);
            var oldH = FindProp(cd, heightField);
            if (oldW?.Scalar != width)
                es.SetProp(g, cd, widthField, oldW?.Scalar, width);
            if (oldH?.Scalar != height)
                es.SetProp(g, cd, heightField, oldH?.Scalar, height);
        }
        if (Event.Current.Type == EventType.Repaint && sprite != null && ready)
        {
            Span<char> buf = stackalloc char[32];
            sprite.LogicalWidth.TryFormat(buf, out int n, default, CultureInfo.InvariantCulture);
            buf[n++] = ' '; buf[n++] = '\u00d7'; buf[n++] = ' ';
            sprite.LogicalHeight.TryFormat(buf.Slice(n), out int m, default, CultureInfo.InvariantCulture);
            GuiRenderer.DrawTextIn(new Rect(12 + LabelW + bw + 6, y, w - LabelW - bw - 18, 18),
                buf.Slice(0, n + m), SmallFont, LabelDimColor, false, 2);
        }
        y += RowH;
    }

    // Ref alaninin okunur gosterimi: Texture=yol, GoRef=ad, CompRef=ad:Tip.
    static string RefDisplay(in SerializedType.FieldSchema f, string s)
    {
        if (string.IsNullOrEmpty(s))
            return "(none)";
        switch (f.Kind)
        {
            case SerializedType.Kind.Asset:
                return App.Assets?.ResolvePath(s) ?? s;
            case SerializedType.Kind.GoRef:
                return int.TryParse(s, out int goId)
                    ? App.EditScene.FindGo(goId)?.Name ?? s : s;
            default: // CompRef "goId:Tip:idx"
                {
                    int c1 = s.IndexOf(':');
                    if (c1 > 0 && int.TryParse(s.Substring(0, c1), out int cid))
                    {
                        var target = App.EditScene.FindGo(cid);
                        if (target != null)
                            return target.Name + " (" + s.Substring(c1 + 1) + ")";
                    }
                    return s;
                }
        }
    }

    static string Summary(DocNode node, string s)
    {
        if (node == null)
            return "(none)";
        if (node.IsSeq)
            return node.Items.Count + " items";
        if (node.IsMap)
            return "{...}";
        return s.Length > 0 ? s : "(none)";
    }

    static float SafeFloat(string s)
        => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

    internal static bool Same(Vec3 a, Vec3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
    internal static bool Same(Vec4 a, Vec4 b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

    static string V3(Vec3 v, bool three)
        => three
            ? v.x.ToString("R", CultureInfo.InvariantCulture) + " " + v.y.ToString("R", CultureInfo.InvariantCulture) + " " + v.z.ToString("R", CultureInfo.InvariantCulture)
            : v.x.ToString("R", CultureInfo.InvariantCulture) + " " + v.y.ToString("R", CultureInfo.InvariantCulture);

    internal static Vec3 Vec3Drags(in Rect rect, Vec3 v, bool three)
    {
        int parts = three ? 3 : 2;
        float pw = rect.width / parts - 3;
        float x = AxisDrag(new Rect(rect.x, rect.y, pw, 18), "X", v.x);
        float yv = AxisDrag(new Rect(rect.x + pw + 4, rect.y, pw, 18), "Y", v.y);
        float z = three ? AxisDrag(new Rect(rect.x + (pw + 4) * 2, rect.y, pw, 18), "Z", v.z) : v.z;
        return new Vec3(x, yv, z);
    }

    static readonly string[] XyzwLabels = { "X", "Y", "Z", "W" };

    // labels: [Labels] etiketleri (null/eksik -> X/Y/Z/W).
    internal static Vec4 Vec4Drags(in Rect rect, Vec4 v, string[] labels = null)
    {
        float pw = (rect.width - 12) / 4;
        return new Vec4(
            AxisDrag(new Rect(rect.x, rect.y, pw, 18), AxisLabel(labels, 0), v.x),
            AxisDrag(new Rect(rect.x + pw + 4, rect.y, pw, 18), AxisLabel(labels, 1), v.y),
            AxisDrag(new Rect(rect.x + (pw + 4) * 2, rect.y, pw, 18), AxisLabel(labels, 2), v.z),
            AxisDrag(new Rect(rect.x + (pw + 4) * 3, rect.y, pw, 18), AxisLabel(labels, 3), v.w));
    }

    static string AxisLabel(string[] labels, int i)
        => labels != null && i < labels.Length && !string.IsNullOrEmpty(labels[i]) ? labels[i] : XyzwLabels[i];

    // Unity paritesi: eksen etiketi drag tutamaci, alan tikla-yaz. Cok harfli etiket (TL/BR) daha genis tutamac.
    static float AxisDrag(in Rect cell, ReadOnlySpan<char> axis, float v)
    {
        float lw = axis.Length > 1 ? 14 + (axis.Length - 1) * 7 : 14;
        var labelRect = new Rect(cell.x, cell.y, lw, cell.height);
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(labelRect, axis, SmallFont, LabelDimColor, false, 2);
        v = Gui.DragZone(labelRect, v, 0.05f);
        return Gui.DragFloat(new Rect(cell.x + lw, cell.y, cell.width - lw, cell.height), v, 0.05f);
    }

    Vec3 Vec3Row(ref float y, float w, ReadOnlySpan<char> label, Vec3 v)
    {
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(new Rect(12, y, LabelW, 18), label, LabelFont, LabelColor, false, 2);
        var nv = Vec3Drags(new Rect(12 + LabelW, y, w - LabelW - 12, 18), v, true);
        y += RowH;
        return nv;
    }

    // Driven (hesaplanan) transform satiri: kontrol yok, soluk salt-okunur degerler.
    void Vec3RowDisabled(ref float y, float w, ReadOnlySpan<char> label, Vec3 v)
    {
        if (Event.Current.Type == EventType.Repaint)
        {
            var dim = LabelDimColor;
            GuiRenderer.DrawTextIn(new Rect(12, y, LabelW, 18), label, LabelFont, dim, false, 2);
            var rect = new Rect(12 + LabelW, y, w - LabelW - 12, 18);
            float pw = rect.width / 3 - 3;
            Span<char> buf = stackalloc char[32];
            for (int i = 0; i < 3; i++)
            {
                float val = i == 0 ? v.x : i == 1 ? v.y : v.z;
                var cell = new Rect(rect.x + (pw + 4) * i, y, pw, 18);
                GuiRenderer.DrawRect(cell, new Color(38, 40, 46, 255), 1);
                val.TryFormat(buf, out int len, "0.00", CultureInfo.InvariantCulture);
                GuiRenderer.DrawTextIn(cell, buf.Slice(0, len), LabelFont, dim, false, 4);
            }
        }
        y += RowH;
    }

    static readonly Color PrefabStripColor = new(95, 155, 245, 255);
    static readonly Color ThemeStripColor = new(245, 170, 80, 255);

    // Prefab-farkindalikli transform satiri: override'da yalniz mavi serit
    // (Revert/Apply tepedeki Overrides panelinden); tema farkinda turuncu serit.
    Vec3 Vec3RowPrefab(ref float y, float w, ReadOnlySpan<char> label, Vec3 v, Vec3? src, Vec3? baseV = null)
    {
        bool overridden = src.HasValue && !Same(v, src.Value);
        if (overridden && Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawRect(new Rect(4, y + 1, 3, 16), PrefabStripColor, 1);
        if (baseV.HasValue && !Same(v, baseV.Value) && Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawRect(new Rect(8, y + 1, 3, 16), ThemeStripColor, 1);
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(new Rect(12, y, LabelW, 18), label, LabelFont, LabelColor, false, 2);
        var nv = Vec3Drags(new Rect(12 + LabelW, y, w - LabelW - 12, 18), v, true);
        y += RowH;
        return nv;
    }

    // Bolum basligi (orn. Transform): component basligiyla ayni bar dili.
    static void Header(ref float y, float w, ReadOnlySpan<char> title)
    {
        DrawHeaderBar(y, 0, w + 12);
        if (Event.Current.Type == EventType.Repaint)
            GuiRenderer.DrawTextIn(new Rect(22, y, w - 22, HeaderH), title, HeaderFont, HeaderTextColor, false, 2);
        y += HeaderH + 4;
    }

    float MeasureHeight(SceneDoc.GoDoc g)
    {
        // ad satiri + layer + Transform basligi + 3 satir + bosluk
        float h = 4 + RowH + 4 + RowH + 2 + HeaderH + 4 + RowH * 3 + 4;
        var instRoot = App.EditScene.Doc.PrefabRootOf(g);
        if (instRoot != null)
        {
            h += RowH + 2; // prefab basligi
            if (_showOverrides)
                h += (Overrides(App.EditScene, instRoot)?.Items.Count ?? 0) * (RowH - 2) + 4;
        }
        if (App.EditScene.ThemeMode)
            h += RowH + 2; // tema basligi
        int componentIndex = 0;
        foreach (var cd in g.Components)
        {
            h += HeaderH + 4;
            if (_collapsed.Contains(CompKey(g.Id, componentIndex)))
            {
                componentIndex++;
                continue;
            }
            var entry = App.Catalog?.Find(cd.Type);
            if (entry == null)
                h += RowH;
            else
            {
                h += 6;
                var view = GetView(App.EditScene, g, cd, componentIndex, entry.Schema);
                foreach (var grp in view.Groups)
                {
                    if (view.Grouped)
                    {
                        h += CatH + 2;
                        if (CatFolded(cd.Type, grp.Name))
                            continue;
                    }
                    foreach (var field in grp.Fields)
                    {
                        string fpath = "c:" + g.Id + ":" + componentIndex + ":" + field.Name;
                        h += MeasureDocField(field, FindProp(cd, field), fpath);
                        if (IsLocCandidate(field))
                            h += RowH * LocExtraRows(App.EditScene, cd, field, fpath);
                        if (NativeSizeTargets(entry.Schema, field, out _, out _))
                            h += RowH;
                        if (AnchorPresetTargets(entry.Schema, field, out _, out _, out _, out _, out _))
                            h += AnchorBlockH;
                    }
                }
                h += RowH * BindExtraRows(App.EditScene, g, cd, componentIndex);
            }
            if (entry != null && entry.Previewable)
                h += RowH;
            componentIndex++;
        }
        h += 6 + RowH + 4; // Add Component butonu
        return h + 8;
    }
}
