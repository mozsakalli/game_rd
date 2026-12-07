using System;
using System.Collections.Generic;
using DigitoyEngine;
using DigitoyEngine.Editor;

namespace DigitoyEditor;

// Inspector veri-bagi katmani (docs/engine-notes.md MODUL-BINDING): her component'in alanlarinin ALTINDA
// "Bindings" alt bolumu. Satir = hedef ← [kaynak combo] [bicim] [x]; son satir "+ Bind": hedef combo
// (sema alanlari + public property'ler + Active/Enabled) → kaynak combo (en yakin BindingContext'in yayinlari).
// Bagli sema alani satirinda mor serit. OLCUM (BindExtraRows) ve CIZIM ayni durumdan hesaplanir.
public sealed partial class InspectorPanel
{
    static readonly Color BindStripColor = new(150, 100, 200, 255);
    static readonly Color BindWarnColor = new(226, 160, 96, 255);

    readonly List<(string Target, string Spec)> _bindSpecs = new();
    long _bindAddKey = -1;        // "+ Bind" acik olan component (CompKey)
    int _bindAddTarget = -1;       // secili hedef indeksi (acik satirda)
    readonly Dictionary<string, string> _bindFmt = new(); // path → bicim tamponu (Enter/odak kaybinda doc'a)

    static BindingSystem BindSys(EditorScene es) => es.LiveScene?.GetSystem<BindingSystem>();

    static bool IsBound(SceneDoc.CompDoc cd, string field) => !string.IsNullOrEmpty(EditorScene.BindSpecOf(cd, field));

    // Component altina gelen ek satir sayisi (baslik + baglar + "+ Bind" satiri [+ hedef secildiyse kaynak satiri] + uyarilar).
    int BindExtraRows(EditorScene es, SceneDoc.GoDoc g, SceneDoc.CompDoc cd, int ci)
    {
        _bindSpecs.Clear();
        EditorScene.BindSpecsOf(cd, _bindSpecs);
        int rows = 1 + _bindSpecs.Count + 1;
        if (_bindAddKey == CompKey(g.Id, ci) && _bindAddTarget >= 0)
            rows++;
        rows += BindWarnings(es, g, cd, null);
        return rows;
    }

    // Uyari satirlari: context yok; kaynak cozulmedi; tur uyumsuz; MovieClip.Label ← enum'da klipte olmayan adlar.
    int BindWarnings(EditorScene es, SceneDoc.GoDoc g, SceneDoc.CompDoc cd, List<string> into)
    {
        int n = 0;
        void Warn(string s) { n++; into?.Add(s); }
        _bindSpecs.Clear();
        EditorScene.BindSpecsOf(cd, _bindSpecs);
        if (_bindSpecs.Count == 0)
            return 0;
        var sys = BindSys(es);
        var ctxType = es.BindContextTypeOf(g);
        var compType = App.Catalog?.Find(cd.Type)?.Type;
        if (ctxType == null)
        {
            Warn("no BindingContext on this object or above");
            return n;
        }
        if (sys == null || compType == null)
            return n;
        foreach (var (target, spec) in _bindSpecs)
        {
            if (!Bindings.Split(spec, out var path, out _))
                continue;
            var t = sys.ResolveTarget(App.Catalog, compType, target);
            var s = sys.Resolve(ctxType, path);
            if (t == null) { Warn($"{target}: no such target on {cd.Type}"); continue; }
            if (s == null) { Warn($"{target}: '{path}' not found on {ctxType.Name}"); continue; }
            if (s.IsList) { Warn($"{target}: '{path}' is a list (use ListBinding)"); continue; }
            if (!Bindings.Compatible(s.Type, t.Type)) { Warn($"{target}: {s.Type} → {t.Type} not convertible"); continue; }
            if (target == "Label" && s.IsEnum && compType == typeof(MovieClip))
            {
                var labelsField = SerializedType.Find(App.Catalog.Find(cd.Type).Schema, "Labels");
                var labels = labelsField != null ? FindProp(cd, labelsField) : null;
                var missing = new List<string>();
                foreach (var name in Enum.GetNames(s.ValueType))
                    if (!HasLabel(labels, name))
                        missing.Add(name);
                if (missing.Count > 0)
                    Warn("Label: clip lacks labels " + string.Join(", ", missing));
            }
        }
        return n;
    }

    static bool HasLabel(DocNode labels, string name)
    {
        if (labels?.Items == null)
            return false;
        foreach (var it in labels.Items)
            if (it?.Fields != null)
                foreach (var kv in it.Fields)
                    if (kv.Key == "Name" && kv.Value?.Scalar == name)
                        return true;
        return false;
    }

    void DrawBindSection(EditorScene es, SceneDoc.GoDoc g, SceneDoc.CompDoc cd, int ci, SerializedType.FieldSchema[] schema, ref float y, float w)
    {
        long key = CompKey(g.Id, ci);
        var sys = BindSys(es);
        var ctxType = es.BindContextTypeOf(g);
        var compType = App.Catalog?.Find(cd.Type)?.Type;
        _bindSpecs.Clear();
        EditorScene.BindSpecsOf(cd, _bindSpecs);

        // Baslik satiri
        if (Event.Current.Type == EventType.Repaint)
        {
            GuiRenderer.DrawTextIn(new Rect(12, y, LabelW, 18), "Bindings", SmallFont, LabelDimColor, false, 2);
            GuiRenderer.DrawTextIn(new Rect(12 + LabelW, y, w - LabelW - 16, 18),
                ctxType != null ? "← " + ctxType.Name : "(no BindingContext above)", SmallFont, ctxType != null ? LabelDimColor : BindWarnColor, false, 2);
        }
        y += RowH;

        var sources = ctxType != null && sys != null ? sys.SourcesOf(ctxType) : Array.Empty<BindSource>();
        float valueX = 12 + LabelW;
        float fmtW = 70f;
        float clearW = 18f;
        float srcW = Math.Max(40, w - valueX - fmtW - clearW - 12);

        // Mevcut baglar (snapshot uzerinden: cizim sirasinda doc degisirse dongu bozulmaz)
        var snap = _bindSpecs.ToArray();
        foreach (var (target, spec) in snap)
        {
            Bindings.Split(spec, out var path, out var fmt);
            var tgt = sys != null && compType != null ? sys.ResolveTarget(App.Catalog, compType, target) : null;
            DrawFieldLabel(new Rect(24, y, LabelW - 12, 18), target);
            // Kaynak combo: uyumlu kaynaklar + mevcut yol (cozulmese bile gorunsun)
            var names = SourceNames(sources, tgt, path, out int sel);
            int pick = Gui.ComboBox(new Rect(valueX, y, srcW, 18), sel, names);
            if (pick != sel && pick >= 0 && pick < names.Length)
                es.SetBindSpec(g, cd, target, fmt == null ? names[pick] : names[pick] + "|" + fmt);
            // Bicim (yalniz string hedef anlamli; yine de serbest)
            string fpath = "b:" + g.Id + ":" + ci + ":" + target;
            string cur = _bindFmt.TryGetValue(fpath, out var fb) ? fb : (fmt ?? "");
            var fn = DocNode.Scal(cur);
            bool fc = false;
            DrawDocString(new Rect(valueX + srcW + 4, y, fmtW, 18), cur, fn, fpath, ref fc);
            if (fc)
            {
                _bindFmt[fpath] = fn.Scalar ?? "";
                string nf = (fn.Scalar ?? "").Trim();
                es.SetBindSpec(g, cd, target, nf.Length == 0 ? path : path + "|" + nf);
            }
            if (Gui.Button(new Rect(w - clearW - 4, y, clearW, 18), "x"))
            {
                es.SetBindSpec(g, cd, target, null);
                _bindFmt.Remove(fpath);
                ResetDocTextBuffers();
                y += RowH;
                return; // yapi degisti: kalan satirlar sonraki frame
            }
            y += RowH;
        }

        // "+ Bind" satiri: hedef combo (bagli olmayanlar)
        bool adding = _bindAddKey == key;
        var targets = sys != null && compType != null ? sys.TargetsOf(App.Catalog, compType) : Array.Empty<BindTarget>();
        var tnames = TargetNames(targets, cd);
        if (!adding)
        {
            if (Gui.Button(new Rect(valueX, y, Math.Min(90, srcW), 18), "+ Bind") && ctxType != null && tnames.Length > 0)
            {
                _bindAddKey = key;
                _bindAddTarget = -1;
            }
            y += RowH;
        }
        else
        {
            DrawFieldLabel(new Rect(24, y, LabelW - 12, 18), "target");
            int tsel = Gui.ComboBox(new Rect(valueX, y, srcW, 18), _bindAddTarget, tnames);
            if (tsel != _bindAddTarget)
                _bindAddTarget = tsel;
            if (Gui.Button(new Rect(w - clearW - 4, y, clearW, 18), "x"))
            {
                _bindAddKey = -1;
                _bindAddTarget = -1;
            }
            y += RowH;
            if (_bindAddTarget >= 0 && _bindAddTarget < tnames.Length)
            {
                string target = tnames[_bindAddTarget];
                var tgt = sys != null && compType != null ? sys.ResolveTarget(App.Catalog, compType, target) : null;
                DrawFieldLabel(new Rect(24, y, LabelW - 12, 18), "source");
                var names = SourceNames(sources, tgt, null, out _);
                int pick = Gui.ComboBox(new Rect(valueX, y, srcW, 18), -1, names);
                if (pick >= 0 && pick < names.Length)
                {
                    es.SetBindSpec(g, cd, target, names[pick]);
                    _bindAddKey = -1;
                    _bindAddTarget = -1;
                    y += RowH;
                    return;
                }
                y += RowH;
            }
        }

        // Uyarilar
        var warns = new List<string>();
        BindWarnings(es, g, cd, warns);
        foreach (var wmsg in warns)
        {
            if (Event.Current.Type == EventType.Repaint)
                GuiRenderer.DrawTextIn(new Rect(24, y, w - 28, 18), ObjectDrawer.Ellipsize(wmsg, w - 32, SmallFont), SmallFont, BindWarnColor, false, 2);
            y += RowH;
        }
    }

    // Hedefe uyumlu kaynak yollari (liste kaynaklari haric); current listede yoksa basa eklenir.
    static string[] SourceNames(BindSource[] sources, BindTarget tgt, string current, out int selected)
    {
        var list = new List<string>();
        foreach (var s in sources)
        {
            if (s.IsList) continue;
            if (tgt != null && !Bindings.Compatible(s.Type, tgt.Type)) continue;
            list.Add(s.Path);
        }
        selected = current != null ? list.IndexOf(current) : -1;
        if (current != null && selected < 0)
        {
            list.Insert(0, current);
            selected = 0;
        }
        return list.ToArray();
    }

    // Henuz bagli olmayan hedefler + pseudo Active/Enabled.
    static string[] TargetNames(BindTarget[] targets, SceneDoc.CompDoc cd)
    {
        var list = new List<string>();
        foreach (var t in targets)
            if (!IsBound(cd, t.Path))
                list.Add(t.Path);
        if (!IsBound(cd, "Active")) list.Add("Active");
        if (!IsBound(cd, "Enabled")) list.Add("Enabled");
        return list.ToArray();
    }
}
