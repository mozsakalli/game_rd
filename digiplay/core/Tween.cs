using System;

namespace Digiplay;

// Tween hedef kanallari (reflection yok, 0 alloc, AOT-safe).
public enum TweenProp : byte
{
    Value = 0,
    X,
    Y,
    Pos,
    ScaleX,
    ScaleY,
    Scale,
    Rotation,
    Alpha,
    Width,
    Height,
    Size
}

// 0-alloc struct tween tutamagi: bayat handle -> no-op; hedef Destroy -> sessiz iptal.
public readonly struct TweenHandle
{
    internal readonly TweenPool Pool;
    internal readonly int Index;
    internal readonly int Gen;

    internal TweenHandle(TweenPool pool, int index, int gen)
    {
        Pool = pool;
        Index = index;
        Gen = gen;
    }

    public bool IsActive => Pool != null && Pool.IsActive(Index, Gen);
    public float Value => Pool?.ValueOf(Index, Gen) ?? 0f;

    public void Cancel() => Pool?.Cancel(Index, Gen);

    public TweenHandle Ease(Ease e) { Pool?.SetEase(Index, Gen, e); return this; }
    public TweenHandle Delay(float seconds) { Pool?.SetDelay(Index, Gen, seconds); return this; }
    public TweenHandle From(float v) { Pool?.SetFrom(Index, Gen, v, v); return this; }
    public TweenHandle From(Vec2 v) { Pool?.SetFrom(Index, Gen, v.x, v.y); return this; }
    public TweenHandle Loops(int count, bool yoyo = false) { Pool?.SetLoops(Index, Gen, count, yoyo); return this; }
    public TweenHandle OnStep(Action<float> cb) { Pool?.SetOnStep(Index, Gen, cb); return this; }
    public TweenHandle OnDone(Action done) { Pool?.SetOnDone(Index, Gen, done); return this; }

    // Zincir: bu tween bitince siradaki baslar (uyuyan slot uyanir) — nesne yok.
    public TweenHandle Then(TweenHandle next)
    {
        if (Pool != null && next.Pool == Pool)
            Pool.Link(Index, Gen, next.Index, next.Gen);
        return next;
    }
}

// Stage'e ait struct tween havuzu — hot path'te sifir alloc, OnDone/OnStep FaultGuard korumali.
public sealed class TweenPool
{
    struct Slot
    {
        public int Gen;
        public bool Alive;
        public bool Waiting;
        public bool HasFrom;
        public bool Yoyo;
        public bool Forward;
        public TweenProp Prop;
        public Ease Ease;
        public short LoopsLeft; // -1 = sonsuz
        public float Delay;
        public float T;
        public float Duration;
        public float FromX, FromY;
        public float ToX, ToY;
        public float CurX;
        public Node Target;
        public Action<float> OnStep;
        public Action OnDone;
        public int Next;
        public int NextGen;
    }

    Slot[] _slots = new Slot[64];
    int _count;
    int[] _free = new int[64];
    int _freeCount;

    public int ActiveCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _count; i++)
                if (_slots[i].Alive) n++;
            return n;
        }
    }

    public TweenHandle Start(Node target, TweenProp prop, float toX, float toY, float duration)
    {
        if (prop != TweenProp.Value && (target == null || target._destroyed))
            return default;
        int idx = AllocSlot();
        ref var s = ref _slots[idx];
        int gen = ++s.Gen;
        if (gen == 0) gen = ++s.Gen;
        s.Alive = true;
        s.Waiting = false;
        s.HasFrom = false;
        s.Yoyo = false;
        s.Forward = true;
        s.Prop = prop;
        s.Ease = Digiplay.Ease.OutCubic;
        s.LoopsLeft = 1;
        s.Delay = 0f;
        s.T = 0f;
        s.Duration = duration > 1e-5f ? duration : 0f;
        s.FromX = s.FromY = 0f;
        s.ToX = toX;
        s.ToY = toY;
        s.CurX = 0f;
        s.Target = target;
        s.OnStep = null;
        s.OnDone = null;
        s.Next = -1;
        s.NextGen = 0;
        return new TweenHandle(this, idx, gen);
    }

    public TweenHandle Value(float from, float to, float duration, Action<float> onStep = null)
    {
        var h = Start(null, TweenProp.Value, to, 0f, duration).From(from);
        if (onStep != null) h.OnStep(onStep);
        return h;
    }

    int AllocSlot()
    {
        if (_freeCount > 0)
            return _free[--_freeCount];
        if (_count == _slots.Length)
            Array.Resize(ref _slots, _slots.Length * 2);
        return _count++;
    }

    void FreeSlot(int idx)
    {
        ref var s = ref _slots[idx];
        s.Alive = false;
        s.Waiting = false;
        s.Target = null;
        s.OnStep = null;
        s.OnDone = null;
        s.Next = -1;
        s.Gen++;
        if (_freeCount == _free.Length)
            Array.Resize(ref _free, _free.Length * 2);
        _free[_freeCount++] = idx;
    }

    bool Valid(int idx, int gen) => (uint)idx < (uint)_count && _slots[idx].Alive && _slots[idx].Gen == gen;

    internal bool IsActive(int idx, int gen) => Valid(idx, gen);
    internal float ValueOf(int idx, int gen) => Valid(idx, gen) ? _slots[idx].CurX : 0f;

    internal void Cancel(int idx, int gen)
    {
        if (Valid(idx, gen))
            FreeSlot(idx);
    }

    public void CancelTarget(Node target)
    {
        if (target == null) return;
        for (int i = 0; i < _count; i++)
            if (_slots[i].Alive && ReferenceEquals(_slots[i].Target, target))
                FreeSlot(i);
    }

    public void Clear()
    {
        for (int i = 0; i < _count; i++)
            if (_slots[i].Alive)
                FreeSlot(i);
    }

    internal void SetEase(int idx, int gen, Ease e) { if (Valid(idx, gen)) _slots[idx].Ease = e; }
    internal void SetDelay(int idx, int gen, float sec) { if (Valid(idx, gen)) _slots[idx].Delay = sec > 0f ? sec : 0f; }
    internal void SetFrom(int idx, int gen, float x, float y)
    {
        if (!Valid(idx, gen)) return;
        _slots[idx].FromX = x;
        _slots[idx].FromY = y;
        _slots[idx].CurX = x;
        _slots[idx].HasFrom = true;
    }
    internal void SetLoops(int idx, int gen, int count, bool yoyo)
    {
        if (!Valid(idx, gen)) return;
        _slots[idx].LoopsLeft = count < 0 ? (short)-1 : (short)Math.Max(1, count);
        _slots[idx].Yoyo = yoyo;
    }
    internal void SetOnStep(int idx, int gen, Action<float> cb) { if (Valid(idx, gen)) _slots[idx].OnStep = cb; }
    internal void SetOnDone(int idx, int gen, Action done) { if (Valid(idx, gen)) _slots[idx].OnDone = done; }

    internal void Link(int idx, int gen, int nextIdx, int nextGen)
    {
        if (!Valid(idx, gen) || !Valid(nextIdx, nextGen))
            return;
        _slots[idx].Next = nextIdx;
        _slots[idx].NextGen = nextGen;
        _slots[nextIdx].Waiting = true;
    }

    public void Tick(float dt)
    {
        if (dt <= 0f || _count == 0)
            return;

        int n = _count; // tick sirasinda eklenenler bir sonraki frame baslar
        for (int i = 0; i < n; i++)
        {
            ref var s = ref _slots[i];
            if (!s.Alive || s.Waiting)
                continue;
            if (s.Prop != TweenProp.Value && (s.Target == null || s.Target._destroyed || s.Target._faulted))
            {
                FreeSlot(i);
                continue;
            }
            if (s.Delay > 0f)
            {
                s.Delay -= dt;
                if (s.Delay > 0f)
                    continue;
            }
            if (!s.HasFrom)
            {
                CaptureFrom(ref s);
                s.HasFrom = true;
            }

            bool finishedCycle;
            if (s.Duration <= 0f)
            {
                s.T = 1f;
                finishedCycle = true;
            }
            else
            {
                s.T += dt / s.Duration;
                finishedCycle = s.T >= 1f;
                if (finishedCycle) s.T = 1f;
            }

            float norm = s.Forward ? s.T : 1f - s.T;
            float e = Easing.Evaluate(s.Ease, Math.Clamp(norm, 0f, 1f));
            float vx = s.FromX + (s.ToX - s.FromX) * e;
            float vy = s.FromY + (s.ToY - s.FromY) * e;
            s.CurX = vx;

            Apply(ref s, vx, vy);

            if (!finishedCycle)
                continue;

            // Dongu / yoyo kontrolu
            if (s.LoopsLeft < 0 || s.LoopsLeft > 1)
            {
                if (s.LoopsLeft > 1) s.LoopsLeft--;
                if (s.Yoyo) s.Forward = !s.Forward;
                s.T = 0f;
                continue;
            }

            // Tamamlandi: callback + zincir uyandirma (once slot bilgisini al, sonra serbest birak)
            var target = s.Target;
            var onDone = s.OnDone;
            int nextIdx = s.Next;
            int nextGen = s.NextGen;
            FreeSlot(i);

            if (nextIdx >= 0 && Valid(nextIdx, nextGen))
                _slots[nextIdx].Waiting = false;

            if (onDone != null)
            {
                try { onDone(); }
                catch (Exception ex) { FaultGuard.RecordFault(target, "Tween.OnDone", ex); }
            }
        }
    }

    static void CaptureFrom(ref Slot s)
    {
        var n = s.Target;
        if (n == null) return;
        switch (s.Prop)
        {
            case TweenProp.X: s.FromX = n.X; break;
            case TweenProp.Y: s.FromX = n.Y; break;
            case TweenProp.Pos: s.FromX = n.X; s.FromY = n.Y; break;
            case TweenProp.ScaleX: s.FromX = n.ScaleX; break;
            case TweenProp.ScaleY: s.FromX = n.ScaleY; break;
            case TweenProp.Scale: s.FromX = n.ScaleX; s.FromY = n.ScaleY; break;
            case TweenProp.Rotation: s.FromX = n.Rotation; break;
            case TweenProp.Alpha: s.FromX = n.Alpha; break;
            case TweenProp.Width: s.FromX = n.Width; break;
            case TweenProp.Height: s.FromX = n.Height; break;
            case TweenProp.Size: s.FromX = n.Width; s.FromY = n.Height; break;
        }
    }

    static void Apply(ref Slot s, float vx, float vy)
    {
        var n = s.Target;
        switch (s.Prop)
        {
            case TweenProp.Value:
                if (s.OnStep != null)
                {
                    try { s.OnStep(vx); }
                    catch (Exception ex) { FaultGuard.RecordFault(null, "Tween.OnStep", ex); }
                }
                break;
            case TweenProp.X: n.X = vx; break;
            case TweenProp.Y: n.Y = vx; break;
            case TweenProp.Pos: n.X = vx; n.Y = vy; break;
            case TweenProp.ScaleX: n.ScaleX = vx; break;
            case TweenProp.ScaleY: n.ScaleY = vx; break;
            case TweenProp.Scale: n.ScaleX = vx; n.ScaleY = vy; break;
            case TweenProp.Rotation: n.Rotation = vx; break;
            case TweenProp.Alpha: n.Alpha = vx; break;
            case TweenProp.Width: n.Width = vx; break;
            case TweenProp.Height: n.Height = vx; break;
            case TweenProp.Size: n.Width = vx; n.Height = vy; break;
        }
    }
}

// Ergonomik Node tween kisayollari: node.TweenX(400, 0.3f).Ease(Ease.OutBack).OnDone(...);
public static class NodeTweenExtensions
{
    static TweenPool PoolOf(Node n) => n?.Stage?.Tweens ?? Stage.Current?.Tweens;

    public static TweenHandle TweenX(this Node n, float to, float dur) => PoolOf(n)?.Start(n, TweenProp.X, to, 0f, dur) ?? default;
    public static TweenHandle TweenY(this Node n, float to, float dur) => PoolOf(n)?.Start(n, TweenProp.Y, to, 0f, dur) ?? default;
    public static TweenHandle TweenPos(this Node n, Vec2 to, float dur) => PoolOf(n)?.Start(n, TweenProp.Pos, to.x, to.y, dur) ?? default;
    public static TweenHandle TweenScale(this Node n, float to, float dur) => PoolOf(n)?.Start(n, TweenProp.Scale, to, to, dur) ?? default;
    public static TweenHandle TweenScale(this Node n, Vec2 to, float dur) => PoolOf(n)?.Start(n, TweenProp.Scale, to.x, to.y, dur) ?? default;
    public static TweenHandle TweenRotation(this Node n, float toDeg, float dur) => PoolOf(n)?.Start(n, TweenProp.Rotation, toDeg, 0f, dur) ?? default;
    public static TweenHandle TweenAlpha(this Node n, float to, float dur) => PoolOf(n)?.Start(n, TweenProp.Alpha, to, 0f, dur) ?? default;
    public static TweenHandle TweenSize(this Node n, Vec2 to, float dur) => PoolOf(n)?.Start(n, TweenProp.Size, to.x, to.y, dur) ?? default;
}
