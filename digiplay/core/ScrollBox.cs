using System;

namespace Digiplay;

// Mevcut ScrollView.cs algoritmasiyla birebir: LayoutBox alt sinifi olarak scroll jesti + atalet + lastik kenar.
public class ScrollBox : LayoutBox
{
    public bool Inertia = true;
    public float Friction = 4f;         // 1/sn: hiz *= exp(-Friction*dt)
    public float OverscrollDrag = 0.5f; // sinir disinda parmak hareketinin orani (0 = sert sinir)
    public float SpringSpeed = 12f;     // 1/sn: sinir disindan geri donus
    public float MinVelocity = 5f;      // px/sn: altinda atalet biter

    Vec2 _startOffset;
    Vec2 _vel;
    Vec2 _prevOffset;
    bool _dragMoved;
    bool _dragging;

    public Vec2 Velocity => _vel;
    public bool IsDragging => _dragging;

    public ScrollBox()
    {
        Interactive = true;
        OverflowY = OverflowMode.Scroll;
    }

    public override void OnEnter()
    {
        base.OnEnter();
        _vel = default;
        _dragging = false;
    }

    public override void OnExit()
    {
        _dragging = false;
        _vel = default;
        base.OnExit();
    }

    public override void OnPointerDown(PointerEvent e)
    {
        _vel = default;
        _startOffset = _prevOffset = ScrollOffset;
    }

    public override void OnDragStart(PointerEvent e)
    {
        _dragging = true;
        _dragMoved = true;
        e.Use(); // Suruklemeyi scroll devraldi -> icindeki butonlar click iptal eder
    }

    public override void OnDrag(PointerEvent e)
    {
        if (!_dragging)
            return;
        var w = e.worldTotal;
        ref var wm = ref GetWorldMatrix();
        Vec3 local = Mat4.Inverse(ref wm, out var inv) ? Mat4.TransformVector(ref inv, w) : w;
        var max = ScrollMax;
        var cur = ScrollOffset;
        float nx = ScrollsX ? Resist(_startOffset.x - local.x, max.x) : cur.x;
        float ny = ScrollsY ? Resist(_startOffset.y - local.y, max.y) : cur.y;
        var next = new Vec2(nx, ny);
        float dt = Time.deltaTime;
        if (dt > 0f)
        {
            float vx = (next.x - _prevOffset.x) / dt, vy = (next.y - _prevOffset.y) / dt;
            _vel = new Vec2(_vel.x * 0.4f + vx * 0.6f, _vel.y * 0.4f + vy * 0.6f);
        }
        _prevOffset = next;
        _dragMoved = true;
        ScrollOffset = next;
    }

    public override void OnPointerUp(PointerEvent e)
    {
        _dragging = false;
        if (!Inertia)
            _vel = default;
    }

    float Resist(float v, float max)
    {
        if (v < 0f) return v * OverscrollDrag;
        if (v > max) return max + (v - max) * OverscrollDrag;
        return v;
    }

    public override void OnUpdate(float dt)
    {
        if (dt <= 0f)
            return;
        if (_dragging)
        {
            if (!_dragMoved)
                _vel = new Vec2(_vel.x * 0.5f, _vel.y * 0.5f);
            _dragMoved = false;
            return;
        }
        var cur = ScrollOffset;
        var max = ScrollMax;
        float x = cur.x, y = cur.y;
        bool moved = false;
        if (ScrollsX) moved |= Step(ref x, ref _vel.x, max.x, dt);
        if (ScrollsY) moved |= Step(ref y, ref _vel.y, max.y, dt);
        if (moved)
            ScrollOffset = new Vec2(x, y);
    }

    bool Step(ref float v, ref float vel, float max, float dt)
    {
        float target = v < 0f ? 0f : (v > max ? max : v);
        if (target != v)
        {
            vel = 0f;
            float k = 1f - MathF.Exp(-SpringSpeed * dt);
            float nv = v + (target - v) * k;
            if (MathF.Abs(target - nv) < 0.25f) nv = target;
            v = nv;
            return true;
        }
        if (vel == 0f)
            return false;
        if (MathF.Abs(vel) < MinVelocity)
        {
            vel = 0f;
            return false;
        }
        float next = v + vel * dt;
        if (next < 0f) { next = 0f; vel = 0f; }
        else if (next > max) { next = max; vel = 0f; }
        else vel *= MathF.Exp(-Friction * dt);
        v = next;
        return true;
    }
}
