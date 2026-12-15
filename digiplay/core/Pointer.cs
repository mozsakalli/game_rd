using System;

namespace Digiplay;

// Dunya isini (ortho'da Z eksenine paralel, perspektifte kameradan gecer).
public struct Ray
{
    public Vec3 Origin;
    public Vec3 Dir;
    public readonly Vec3 At(float t) => Origin + Dir * t;
}

// Picking sonucu (3D alanlari rezerve — MeshNode / Viewport3D geldiginde ayni API).
public struct RayHit
{
    public Node Node;
    public float Distance;
    public Vec3 Point;
    public Vec3 Normal;
    public int TriIndex;
    public Vec2 Uv;
}

// TEK INSTANCE, yerinde mutate (sifir alloc). Jest bitince referans alanlari bosaltilir.
public sealed class PointerEvent
{
    public Node target;          // asil hit alan dugum (bubble'da degismez)
    public RayHit hit;           // down anindaki vurus
    public Vec2 screenPos;       // guncel konum (mantiksal piksel)
    public Vec2 screenTotal;     // down'dan beri toplam (piksel)
    public bool dragged;         // esik asildi mi (up'ta drag/click ayrimi)
    public bool dragConsumed;    // OnDragStart'ta bir ScrollBox/draggable e.Use() ile suruklemeyi devraldi mi

    internal PointerInput _owner;
    internal bool _used;
    internal bool _worldValid;
    internal Vec3 _worldTotal;

    public bool Used => _used;
    public void Use() => _used = true;

    // Down'dan beri DUNYA uzayinda toplam hareket (drag duzleminde, tembel hesap).
    public Vec3 worldTotal
    {
        get
        {
            if (!_worldValid && _owner != null)
            {
                _worldTotal = _owner.ComputeWorldTotal();
                _worldValid = true;
            }
            return _worldTotal;
        }
    }

    // worldTotal'i verilen dugumun PARENT uzayina cevirir (dogrudan localPosition'a eklenir).
    public Vec3 TotalInParentOf(Node node)
    {
        var w = worldTotal;
        var parent = node?.Parent;
        if (parent == null)
            return w;
        ref var pw = ref parent.GetWorldMatrix();
        return Mat4.Inverse(ref pw, out var inv) ? Mat4.TransformVector(ref inv, w) : w;
    }

    internal void ClearRefs()
    {
        target = null;
        hit = default;
    }
}

// Sahne pointer boru hatti: mevcut Pointer.cs kalitesinin Node/Stage + FaultGuard uzerindeki hali.
// Tarama YALNIZ Down aninda (bosta Move sifir maliyet); capture + click/drag esigi + bubble + e.Use().
public sealed class PointerInput
{
    readonly Stage _stage;
    readonly PointerEvent _ev = new();

    bool _pressed, _dragged, _dragConsumed;
    Node _captured;
    Vec2 _downScreen, _curScreen;
    Vec3 _downWorld;
    float _planeZ;

    // Mantiksal nokta (dp/pt) cinsinden dokunma esigi: 1x/2x/3x HiDPI ekranlarda ayni fiziksel mesafe (~2.2mm).
    public float DragThreshold = 14f;

    // Son jest teshisi (AI RPC / debug). Alloc'suz; Up'ta temizlenmez.
    public Node LastDownTarget;
    public int LastGestureHandlers;
    public bool LastDownMissed;

    internal PointerInput(Stage stage) => _stage = stage;

    public void Down(float x, float y)
    {
        if (_pressed)
            return;
        _ev._used = false;
        LastGestureHandlers = 0;

        if (!Pick(x, y, out var hit))
        {
            LastDownTarget = null;
            LastDownMissed = true;
            return;
        }

        LastDownMissed = false;
        _pressed = true;
        _dragged = false;
        _captured = hit.Node;
        LastDownTarget = _captured;
        _downScreen = _curScreen = new Vec2(x, y);
        _planeZ = hit.Point.z;
        _downWorld = hit.Point;

        _ev._owner = this;
        _ev.target = _captured;
        _ev.hit = hit;
        _ev.dragged = false;
        _ev.dragConsumed = false;
        _dragConsumed = false;
        SyncEvent();
        Bubble(EvDown);
    }

    public void Move(float x, float y)
    {
        if (!_pressed)
            return; // bosta move sifir maliyet
        _curScreen = new Vec2(x, y);
        SyncEvent();
        if (!_dragged)
        {
            float dx = _curScreen.x - _downScreen.x, dy = _curScreen.y - _downScreen.y;
            if (dx * dx + dy * dy < DragThreshold * DragThreshold)
                return;
            _dragged = true;
            _ev.dragged = true;
            Bubble(EvDragStart);
            _dragConsumed = _ev._used;
            _ev.dragConsumed = _dragConsumed;
        }
        Bubble(EvDrag);
    }

    public void Up(float x, float y)
    {
        if (!_pressed)
            return;
        _curScreen = new Vec2(x, y);
        SyncEvent();
        Bubble(EvUp);
        // Gercek bir surukleme/scroll devralmadiysa ve parmak hala dugumun icindeyse (veya esik asilmadiysa) click at.
        if (!_dragConsumed && (!_dragged || IsOver(_captured, x, y)))
            Bubble(EvClick);

        _pressed = false;
        _dragged = false;
        _dragConsumed = false;
        _captured = null;
        _ev.ClearRefs();
    }

    public bool IsOver(Node node, float sx, float sy)
    {
        if (node == null || node._destroyed || !node.Visible)
            return false;
        var ray = ScreenPointToRay(sx, sy);
        return node.HitTest(in ray, out _, out _);
    }

    void SyncEvent()
    {
        _ev.screenPos = _curScreen;
        _ev.screenTotal = new Vec2(_curScreen.x - _downScreen.x, _curScreen.y - _downScreen.y);
        _ev._worldValid = false;
    }

    Ray ScreenPointToRay(float sx, float sy)
    {
        float wx = sx, wy = sy;
        _stage.Camera.ScreenToWorld(sx, sy, _stage.ViewportWidth, _stage.ViewportHeight, out wx, out wy);
        if (_stage.Projection == CameraMode.FitPerspective && _stage.CameraDistance > 1e-3f)
        {
            float cx = _stage.ViewportWidth * 0.5f;
            float cy = _stage.ViewportHeight * 0.5f;
            float d = _stage.CameraDistance;
            return new Ray
            {
                Origin = new Vec3(cx, cy, -d),
                Dir = Vec3.Normalize(new Vec3(wx - cx, wy - cy, d))
            };
        }
        return new Ray { Origin = new Vec3(wx, wy, -16384f), Dir = new Vec3(0f, 0f, 1f) };
    }

    internal Vec3 ComputeWorldTotal()
    {
        var ray = ScreenPointToRay(_curScreen.x, _curScreen.y);
        if (ray.Dir.z > -1e-8f && ray.Dir.z < 1e-8f)
            return default;
        float t = (_planeZ - ray.Origin.z) / ray.Dir.z;
        return ray.At(t) - _downWorld;
    }

    bool TryMapToGameViewport(float sx, float sy, out float gx, out float gy)
    {
        if (_stage.HasGameViewport && _stage.GameRectW > 0f && _stage.GameRectH > 0f)
        {
            gx = (sx - _stage.GameRectX) / _stage.GameRectW * _stage.ViewportWidth;
            gy = (sy - _stage.GameRectY) / _stage.GameRectH * _stage.ViewportHeight;
            return sx >= _stage.GameRectX && sx <= _stage.GameRectX + _stage.GameRectW
                && sy >= _stage.GameRectY && sy <= _stage.GameRectY + _stage.GameRectH;
        }
        gx = sx;
        gy = sy;
        return true;
    }

    bool Pick(float sx, float sy, out RayHit best)
    {
        best = default;
        if (!TryMapToGameViewport(sx, sy, out float gx, out float gy))
            return false;
        var list = _stage.ResolveDrawList();
        var ray = ScreenPointToRay(gx, gy);

        bool found = false;
        int bestOrder = 0, bestPaint = 0;
        const float eps = 1e-4f;

        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            if (n == null || n._destroyed || n._faulted || !n.Visible)
                continue;
            if (n._effectiveAlpha <= 0f)
                continue;
            if (!n.BlocksRaycast && !HasHandlerInChain(n))
                continue;
            if (!n.HitTest(in ray, out float dist, out var point))
                continue;

            bool win = !found
                || dist < best.Distance - eps
                || (dist <= best.Distance + eps
                    && (n._effectiveOrder > bestOrder
                        || (n._effectiveOrder == bestOrder && n._paintOrder > bestPaint)));
            if (!win)
                continue;

            found = true;
            bestOrder = n._effectiveOrder;
            bestPaint = n._paintOrder;
            best = new RayHit { Node = n, Distance = dist, Point = point };
        }
        return found;
    }

    static bool HasHandlerInChain(Node node)
    {
        for (var n = node; n != null; n = n.Parent)
        {
            if (!n._destroyed && !n._faulted && n.Interactive)
                return true;
        }
        return false;
    }

    const int EvDown = 0, EvUp = 1, EvClick = 2, EvDragStart = 3, EvDrag = 4;
    static readonly string[] EvNames = { "OnPointerDown", "OnPointerUp", "OnPointerClick", "OnDragStart", "OnDrag" };

    void Bubble(int evCode)
    {
        _ev._used = false;
        for (var n = _captured; n != null && !_ev._used; n = n.Parent)
        {
            if (n._destroyed || n._faulted || !n.Visible || !n.Interactive)
                continue;
            LastGestureHandlers++;
            try
            {
                switch (evCode)
                {
                    case EvDown: n.OnPointerDown(_ev); break;
                    case EvUp: n.OnPointerUp(_ev); break;
                    case EvClick: n.OnPointerClick(_ev); break;
                    case EvDragStart: n.OnDragStart(_ev); break;
                    case EvDrag: n.OnDrag(_ev); break;
                }
            }
            catch (Exception ex)
            {
                FaultGuard.RecordFault(n, EvNames[evCode], ex);
            }
        }
    }
}
