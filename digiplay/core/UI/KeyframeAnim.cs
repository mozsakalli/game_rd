using System;

namespace Digiplay;

// CSS @keyframes'in derlenmis, 0-alloc runtime karsiligi.
// Yalniz compositor alanlarini (Alpha, Scale, Rotation) surer -> 0 relayout.
[Flags]
public enum KeyframeMask : byte
{
    None = 0,
    Opacity = 1 << 0,
    Scale = 1 << 1,
    Rotation = 1 << 2,
    Translate = 1 << 3
}

public readonly struct KeyframeStop
{
    public readonly float Offset; // 0..1
    public readonly KeyframeMask Mask;
    public readonly float Opacity;
    public readonly float ScaleX, ScaleY;
    public readonly float Rotation;
    public readonly float TranslateX, TranslateY;
    public readonly float TranslateXPct, TranslateYPct;

    public KeyframeStop(float offset, KeyframeMask mask, float opacity = 1f, float scaleX = 1f, float scaleY = 1f, float rotation = 0f,
        float translateX = 0f, float translateY = 0f, float translateXPct = 0f, float translateYPct = 0f)
    {
        Offset = offset;
        Mask = mask;
        Opacity = opacity;
        ScaleX = scaleX;
        ScaleY = scaleY;
        Rotation = rotation;
        TranslateX = translateX;
        TranslateY = translateY;
        TranslateXPct = translateXPct;
        TranslateYPct = translateYPct;
    }
}

public sealed class KeyframeClip
{
    public readonly string Name;
    public readonly KeyframeStop[] Stops;

    public KeyframeClip(string name, params KeyframeStop[] stops)
    {
        Name = name ?? "";
        Stops = stops ?? Array.Empty<KeyframeStop>();
    }
}

// Standart CSS animation-fill-mode (varsayilan None).
[Flags]
public enum AnimFillMode : byte
{
    None = 0,
    Forwards = 1,
    Backwards = 2,
    Both = Forwards | Backwards,
}

// Dugum uzerinde calisan tekil keyframe animasyon durumu (Node._anim).
// DevHost slow-mo / pause icin global TimeScale ve Paused destekler.
public sealed class KeyframePlayer
{
    public static float TimeScale = 1f;
    public static bool Paused;

    public KeyframeClip Clip;
    public float Duration;
    public float Delay;
    public Ease Ease = Ease.OutCubic;
    public bool Loop;
    public bool Alternate;
    public AnimFillMode FillMode = AnimFillMode.None;

    float _elapsed;
    bool _playing;
    bool _primed;
    bool _baseCaptured;
    float _baseAlpha = 1f, _baseScaleX = 1f, _baseScaleY = 1f, _baseRot;
    bool _basePosCaptured;
    Vec2 _basePos;

    public bool IsPlaying => _playing;
    public float NormalizedTime => Duration > 0f ? Math.Clamp((_elapsed - Delay) / Duration, 0f, 1f) : 1f;

    public void Play(KeyframeClip clip, float duration, Ease ease = Ease.OutCubic, bool loop = false, bool alternate = false, float delay = 0f, AnimFillMode fillMode = AnimFillMode.None)
    {
        Clip = clip;
        Duration = duration > 0f ? duration : 0.001f;
        Delay = delay > 0f ? delay : 0f;
        Ease = ease;
        Loop = loop;
        Alternate = alternate;
        FillMode = fillMode;
        _elapsed = 0f;
        _primed = false;
        _baseCaptured = false;
        _basePosCaptured = false;
        _playing = clip != null && clip.Stops.Length > 0;
    }

    public void Replay()
    {
        if (Clip == null || Clip.Stops.Length == 0)
            return;
        _elapsed = 0f;
        _primed = false;
        _playing = true;
    }

    void CaptureBase(Node target)
    {
        if (_baseCaptured) return;
        _baseCaptured = true;
        _baseAlpha = target.Alpha;
        _baseScaleX = target.ScaleX;
        _baseScaleY = target.ScaleY;
        _baseRot = target.Rotation;
    }

    void RestoreBase(Node target)
    {
        if (!_baseCaptured) return;
        KeyframeMask all = KeyframeMask.None;
        for (int i = 0; i < Clip.Stops.Length; i++)
            all |= Clip.Stops[i].Mask;
        if ((all & KeyframeMask.Opacity) != 0) target.Alpha = _baseAlpha;
        if ((all & KeyframeMask.Scale) != 0) { target.ScaleX = _baseScaleX; target.ScaleY = _baseScaleY; }
        if ((all & KeyframeMask.Rotation) != 0) target.Rotation = _baseRot;
        if ((all & KeyframeMask.Translate) != 0 && _basePosCaptured) { target.X = _basePos.x; target.Y = _basePos.y; }
    }

    public void Step(Node target, float dt)
    {
        if (!_playing || Clip == null || Clip.Stops.Length == 0 || target == null || target._destroyed)
            return;
        CaptureBase(target);
        if (!Paused && dt > 0f)
        {
            if (!_primed)
            {
                // Ilk gercek kare: sahne/diyalog yukleme dt'si animasyonun basini yutmasin;
                // once t=0 ekrana cizilsin, zaman bir sonraki kareden aksin.
                _primed = true;
            }
            else
            {
                float stepDt = dt > (1f / 30f) ? (1f / 30f) : dt;
                _elapsed += stepDt * TimeScale;
            }
        }

        float activeElapsed = _elapsed - Delay;
        if (activeElapsed < 0f)
        {
            // CSS animation-fill-mode: yalniz backwards/both iken delay sirasinda 0% uygulanir.
            if ((FillMode & AnimFillMode.Backwards) != 0)
                Apply(target, Clip.Stops, 0f, Ease);
            return;
        }
        if (activeElapsed == 0f)
        {
            Apply(target, Clip.Stops, 0f, Ease);
            return;
        }

        float cycle = activeElapsed / Duration;
        float t;
        if (Loop)
        {
            if (Alternate)
            {
                int seg = (int)MathF.Floor(cycle);
                float frac = cycle - seg;
                t = (seg & 1) == 1 ? 1f - frac : frac;
            }
            else
            {
                t = cycle - MathF.Floor(cycle);
            }
        }
        else
        {
            if (cycle >= 1f)
            {
                _playing = false;
                if ((FillMode & AnimFillMode.Forwards) != 0)
                    Apply(target, Clip.Stops, 1f, Ease);
                else
                    RestoreBase(target);
                return;
            }
            else
            {
                t = cycle;
            }
        }

        Apply(target, Clip.Stops, Math.Clamp(t, 0f, 1f), Ease);
    }

    void Apply(Node target, KeyframeStop[] stops, float t, Ease ease)
    {
        if (stops.Length == 1)
        {
            WriteStop(target, in stops[0]);
            return;
        }
        int hi = stops.Length - 1;
        for (int i = 0; i < stops.Length; i++)
        {
            if (stops[i].Offset >= t)
            {
                hi = i;
                break;
            }
        }
        int lo = hi > 0 ? hi - 1 : 0;
        if (lo == hi)
        {
            WriteStop(target, in stops[hi]);
            return;
        }
        ref readonly var a = ref stops[lo];
        ref readonly var b = ref stops[hi];
        float span = b.Offset - a.Offset;
        float rawU = span > 1e-6f ? Math.Clamp((t - a.Offset) / span, 0f, 1f) : 1f;
        // Standart CSS: timing-function iki stop arasina uygulanir; Scale/Rotation overshoot clamp edilmez.
        float u = Easing.Evaluate(ease, rawU);
        var mask = a.Mask | b.Mask;
        if ((mask & KeyframeMask.Opacity) != 0)
            target.Alpha = a.Opacity + (b.Opacity - a.Opacity) * u;
        if ((mask & KeyframeMask.Scale) != 0)
        {
            target.ScaleX = a.ScaleX + (b.ScaleX - a.ScaleX) * u;
            target.ScaleY = a.ScaleY + (b.ScaleY - a.ScaleY) * u;
        }
        if ((mask & KeyframeMask.Rotation) != 0)
            target.Rotation = a.Rotation + (b.Rotation - a.Rotation) * u;
        if ((mask & KeyframeMask.Translate) != 0)
        {
            float tx = a.TranslateX + (b.TranslateX - a.TranslateX) * u;
            float ty = a.TranslateY + (b.TranslateY - a.TranslateY) * u;
            float txp = a.TranslateXPct + (b.TranslateXPct - a.TranslateXPct) * u;
            float typ = a.TranslateYPct + (b.TranslateYPct - a.TranslateYPct) * u;
            ApplyTranslate(target, tx, ty, txp, typ);
        }
    }

    void WriteStop(Node target, in KeyframeStop s)
    {
        if ((s.Mask & KeyframeMask.Opacity) != 0) target.Alpha = s.Opacity;
        if ((s.Mask & KeyframeMask.Scale) != 0) { target.ScaleX = s.ScaleX; target.ScaleY = s.ScaleY; }
        if ((s.Mask & KeyframeMask.Rotation) != 0) target.Rotation = s.Rotation;
        if ((s.Mask & KeyframeMask.Translate) != 0)
            ApplyTranslate(target, s.TranslateX, s.TranslateY, s.TranslateXPct, s.TranslateYPct);
    }

    void ApplyTranslate(Node target, float tx, float ty, float txPct, float tyPct)
    {
        if (target is LayoutBox lb)
        {
            if (!_basePosCaptured) { _basePos = lb.AnchoredPos; _basePosCaptured = true; }
            float w = lb.Width > 1f ? lb.Width : 100f;
            float h = lb.Height > 1f ? lb.Height : 64f;
            lb.AnchoredPos = new Vec2(_basePos.x + tx + txPct * w, _basePos.y + ty + tyPct * h);
        }
        else
        {
            if (!_basePosCaptured) { _basePos = new Vec2(target.X, target.Y); _basePosCaptured = true; }
            target.X = _basePos.x + tx + txPct * target.Width;
            target.Y = _basePos.y + ty + tyPct * target.Height;
        }
    }
}
