using System;
using System.Collections.Generic;

namespace Digiplay;

// Digiplay cekirdek dugumu: GameObject/Component ayirimi yok, tek duz agac.
// Mevcut Mat4/RenderQueue/BlendMode/PixelEffect altyapisina dogrudan baglidir.
public unsafe class Node
{
    public string Name = "";

    Node _parent;
    Stage _stage;
    readonly List<Node> _children = new();
    Node _firstChild, _lastChild, _nextSibling, _prevSibling;

    public Node FirstChild => _firstChild;
    public Node LastChild => _lastChild;
    public Node NextSibling => _nextSibling;
    public Node PrevSibling => _prevSibling;

    // Transform (y-asagi 2D dunya; Z destekli — 3D/derinlik icin hazir).
    float _x, _y, _z;
    float _width, _height;
    float _pivotX, _pivotY; // 0..1: (0,0)=sol-ust, (0.5,0.5)=merkez
    float _rotation;        // Z ekseni derece
    float _scaleX = 1f, _scaleY = 1f;
    float _alpha = 1f;
    bool _visible = true;

    // Cizim durumu (mevcut Renderer alanlariyla birebir).
    public int SortingOrder;
    public SortingSpace SortingSpace;
    public BlendMode BlendMode;
    public List<PixelEffect> Effects;
    public Vec4 FxParams;

    // Girdi bayraklari (mevcut Pointer.cs modeli).
    public bool Interactive;
    public bool BlocksRaycast;
    public int Layer;

    // Lazy world matrix (Mat4.Multiply2D ile hizli yol).
    bool _localDirty = true;
    int _worldVersion;
    int _parentWorldVersion = -1;
    Mat4 _localMatrix;
    Mat4 _worldMatrix;

    // Her frame Stage yuruyusunde doldurulur (cizim = tiklama).
    internal float _effectiveAlpha = 1f;
    internal int _effectiveOrder;
    internal int _paintOrder;

    // Deterministik lifecycle + hata izolasyonu.
#if !DE_AOT
    // Dev Studio Inspector kaynak haritasi (AOT release build'de 0 byte).
    public string DebugSourceFile;
    public int DebugSourceLine;
    public string DebugCssFile;
    public int DebugCssLine;
    public string DebugCssClass;
#endif
    internal bool _entered;
    internal bool _ready;
    internal bool _destroyed;
    internal bool _pendingDestroy;
    internal int _faultCount;
    internal bool _faulted;

    public Node Parent => _parent;
    public Stage Stage => _stage;
    public int ChildCount => _children.Count;
    public Node ChildAt(int index) => _children[index];
    public bool IsEntered => _entered;
    public bool IsReady => _ready;
    public bool IsDestroyed => _destroyed;
    public bool Faulted => _faulted;
    public int FaultCount => _faultCount;
    public float EffectiveAlpha => _effectiveAlpha;
    public int EffectiveOrder => _effectiveOrder;
    public int PaintOrder => _paintOrder;

    public float X { get => _x; set { if (_x != value) { _x = value; MarkTransformDirty(); } } }
    public float Y { get => _y; set { if (_y != value) { _y = value; MarkTransformDirty(); } } }
    public float Z { get => _z; set { if (_z != value) { _z = value; MarkTransformDirty(); } } }
    public virtual float Width { get => _width; set { if (_width != value) { _width = value; MarkTransformDirty(); } } }
    public virtual float Height { get => _height; set { if (_height != value) { _height = value; MarkTransformDirty(); } } }
    public float PivotX { get => _pivotX; set { if (_pivotX != value) { _pivotX = value; MarkTransformDirty(); } } }
    public float PivotY { get => _pivotY; set { if (_pivotY != value) { _pivotY = value; MarkTransformDirty(); } } }
    public float Rotation { get => _rotation; set { if (_rotation != value) { _rotation = value; MarkTransformDirty(); } } }
    public float ScaleX { get => _scaleX; set { if (_scaleX != value) { _scaleX = value; MarkTransformDirty(); } } }
    public float ScaleY { get => _scaleY; set { if (_scaleY != value) { _scaleY = value; MarkTransformDirty(); } } }
    public float Alpha { get => _alpha; set => _alpha = Math.Clamp(value, 0f, 1f); }
    public virtual bool Visible { get => _visible; set => _visible = value; }

    public Vec2 Position
    {
        get => new(_x, _y);
        set { X = value.x; Y = value.y; }
    }

    public Vec2 Size
    {
        get => new(_width, _height);
        set { Width = value.x; Height = value.y; }
    }

    public void MarkTransformDirty()
    {
        _localDirty = true;
        _parentWorldVersion = -1;
    }

    public void ResetFault()
    {
        _faultCount = 0;
        _faulted = false;
    }

    // --- Agac yonetimi ---

    public T AddChild<T>(T child) where T : Node
    {
        if (child == null || child._destroyed || child == this)
            return child;
        if (child._parent == this)
            return child;
        child._parent?.RemoveChild(child);
        child._parent = this;
        _children.Add(child);
        child._prevSibling = _lastChild;
        child._nextSibling = null;
        if (_lastChild != null) _lastChild._nextSibling = child;
        else _firstChild = child;
        _lastChild = child;
        child.MarkTransformDirty();
        if (_stage != null)
            child.AttachToStage(_stage);
        child.OnParentChanged();
        OnChildrenChanged();
        return child;
    }

    public bool RemoveChild(Node child)
    {
        if (child == null || child._parent != this)
            return false;
        int idx = _children.IndexOf(child);
        if (idx < 0)
            return false;
        if (child._stage != null)
            child.DetachFromStage();
        _children.RemoveAt(idx);
        if (child._prevSibling != null) child._prevSibling._nextSibling = child._nextSibling;
        else _firstChild = child._nextSibling;
        if (child._nextSibling != null) child._nextSibling._prevSibling = child._prevSibling;
        else _lastChild = child._prevSibling;
        child._prevSibling = child._nextSibling = null;
        child._parent = null;
        child.MarkTransformDirty();
        child.OnParentChanged();
        OnChildrenChanged();
        return true;
    }

    public void RemoveAllChildren()
    {
        for (int i = _children.Count - 1; i >= 0; i--)
            RemoveChild(_children[i]);
    }

    // Frame ortasinda guvenli yikim: kuyruga alir, Tick sonunda temizler.
    public void Destroy()
    {
        if (_destroyed || _pendingDestroy)
            return;
        _pendingDestroy = true;
        if (_stage != null)
            _stage.EnqueueDestroy(this);
        else
            DestroyImmediate();
    }

    internal void DestroyImmediate()
    {
        if (_destroyed)
            return;
        for (int i = _children.Count - 1; i >= 0; i--)
            _children[i].DestroyImmediate();
        _parent?.RemoveChild(this);
        if (_stage != null)
            DetachFromStage();
        _destroyed = true;
        _pendingDestroy = false;
    }

    internal void AttachToStage(Stage stage)
    {
        if (_stage == stage && _entered)
            return;
        _stage = stage;
        _entered = true;
        if (!_faulted)
        {
            try { OnEnter(); }
            catch (Exception ex) { FaultGuard.RecordFault(this, "OnEnter", ex); }
        }
        if (!_ready)
            stage.EnqueueReady(this);
        for (int i = 0; i < _children.Count; i++)
            _children[i].AttachToStage(stage);
    }

    internal void DetachFromStage()
    {
        for (int i = _children.Count - 1; i >= 0; i--)
            _children[i].DetachFromStage();
        if (_entered)
        {
            if (!_faulted)
            {
                try { OnExit(); }
                catch (Exception ex) { FaultGuard.RecordFault(this, "OnExit", ex); }
            }
            _entered = false;
        }
        _stage = null;
    }

    internal void EnsureReady()
    {
        if (_ready || !_entered || _destroyed || _faulted)
            return;
        _ready = true;
        try { OnReady(); }
        catch (Exception ex) { FaultGuard.RecordFault(this, "OnReady", ex); }
    }

    // --- Dunya matrisi (lazy pull; mevcut Mat4.Multiply2D kullanir) ---

    public ref Mat4 GetWorldMatrix()
    {
        if (_parent != null)
        {
            ref var pm = ref _parent.GetWorldMatrix();
            int pv = _parent._worldVersion;
            if (_localDirty || _parentWorldVersion != pv)
            {
                RebuildLocal();
                if (_z == 0f && pm.m[14] == 0f)
                    Mat4.Multiply2D(ref pm, ref _localMatrix, out _worldMatrix);
                else
                    Mat4.Multiply(ref pm, ref _localMatrix, out _worldMatrix);
                _parentWorldVersion = pv;
                _worldVersion++;
            }
        }
        else if (_localDirty)
        {
            RebuildLocal();
            _worldMatrix = _localMatrix;
            _worldVersion++;
        }
        return ref _worldMatrix;
    }

    void RebuildLocal()
    {
        _localMatrix = default;
        if (_rotation == 0f)
        {
            _localMatrix.m[0] = _scaleX;
            _localMatrix.m[5] = _scaleY;
        }
        else
        {
            float rad = _rotation * (MathF.PI / 180f);
            float c = MathF.Cos(rad), s = MathF.Sin(rad);
            _localMatrix.m[0] = c * _scaleX;
            _localMatrix.m[1] = s * _scaleX;
            _localMatrix.m[4] = -s * _scaleY;
            _localMatrix.m[5] = c * _scaleY;
        }
        _localMatrix.m[10] = 1f;
        _localMatrix.m[12] = _x;
        _localMatrix.m[13] = _y;
        _localMatrix.m[14] = _z;
        _localMatrix.m[15] = 1f;
        _localDirty = false;
    }

    // Lokal secim/hit kutusu: Pivot'a gore merkez + yari boyut (mevcut Renderer sozlesmesiyle birebir).
    public virtual bool GetLocalBounds(out Vec2 center, out Vec2 halfSize)
    {
        if (_width <= 0f || _height <= 0f)
        {
            center = default;
            halfSize = default;
            return false;
        }
        center = new Vec2(_width * (0.5f - _pivotX), _height * (0.5f - _pivotY));
        halfSize = new Vec2(_width * 0.5f, _height * 0.5f);
        return true;
    }

    // Mevcut Renderer.HitTest algoritmasiyla birebir (Mat4.Inverse + z=0 duzlem kesisimi).
    public virtual bool HitTest(in Ray ray, out float distance, out Vec3 point)
    {
        distance = 0f;
        point = default;
        if (!GetLocalBounds(out var c, out var h))
            return false;
        ref var world = ref GetWorldMatrix();
        if (!Mat4.Inverse(ref world, out var inv))
            return false;
        var o = Mat4.TransformPoint(ref inv, ray.Origin);
        var d = Mat4.TransformVector(ref inv, ray.Dir);
        if (d.z > -1e-8f && d.z < 1e-8f)
            return false;
        float t = -o.z / d.z;
        if (t < 0f)
            return false;
        float lx = o.x + d.x * t, ly = o.y + d.y * t;
        if (lx < c.x - h.x || lx > c.x + h.x || ly < c.y - h.y || ly > c.y + h.y)
            return false;
        point = Mat4.TransformPoint(ref world, new Vec3(lx, ly, 0f));
        distance = Vec3.Distance(ray.Origin, point);
        return true;
    }

    public string GetPath()
    {
        string self = string.IsNullOrEmpty(Name) ? GetType().Name : Name;
        return _parent == null ? self : _parent.GetPath() + "/" + self;
    }

    // --- Deterministik Lifecycle ---
    public virtual void OnEnter() { }
    public virtual void OnReady() { }
    public virtual void OnUpdate(float dt) { }
    public virtual void OnLateUpdate(float dt) { }
    public virtual void OnExit() { }
    public virtual void OnValidate() { }
    protected internal virtual void OnParentChanged() { }
    protected internal virtual void OnChildrenChanged() { }

    // --- Render (mevcut instanced RenderQueue) ---
    public virtual void Encode(RenderQueue queue) { }

    // --- Pointer olaylari ---
    public virtual void OnPointerDown(PointerEvent e) { }
    public virtual void OnPointerUp(PointerEvent e) { }
    public virtual void OnPointerClick(PointerEvent e) { }
    public virtual void OnDragStart(PointerEvent e) { }
    public virtual void OnDrag(PointerEvent e) { }
}
