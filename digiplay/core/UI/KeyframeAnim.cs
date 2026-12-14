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
    Rotation = 1 << 2
}

public readonly struct KeyframeStop
{
    public readonly float Offset; // 0..1
    public readonly KeyframeMask Mask;
    public readonly float Opacity;
    public readonly float ScaleX, ScaleY;
    public readonly float Rotation;

    public KeyframeStop(float offset, KeyframeMask mask, float opacity = 1f, float scaleX = 1f, float scaleY = 1f, float rotation = 0f)
    {
        Offset = offset;
        Mask = mask;
        Opacity = opacity;
        ScaleX = scaleX;
        ScaleY = scaleY;
        Rotation = rotation;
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

// Dugum uzerinde calisan tekil keyframe animasyon durumu (Node._anim).
// DevHost slow-mo / pause icin global TimeScale ve Paused destekler.
public sealed class KeyframePlayer
{
    public static float TimeScale = 1f;
    public static bool Paused;

    public KeyframeClip Clip;
    public float Duration;
    public Ease Ease = Ease.OutCubic;
    public bool Loop;
    public bool Alternate;

    float _elapsed;
    bool _playing;

    public bool IsPlaying => _playing;
    public float NormalizedTime => Duration > 0f ? Math.Clamp(_elapsed / Duration, 0f, 1f) : 1f;

    public void Play(KeyframeClip clip, float duration, Ease ease = Ease.OutCubic, bool loop = false, bool alternate = false)
    {
        Clip = clip;
        Duration = duration > 0f ? duration : 0.001f;
        Ease = ease;
        Loop = loop;
        Alternate = alternate;
        _elapsed = 0f;
        _playing = clip != null && clip.Stops.Length > 0;
    }

    public void Replay()
    {
        if (Clip == null || Clip.Stops.Length == 0)
            return;
        _elapsed = 0f;
        _playing = true;
    }

    public void Step(Node target, float dt)
    {
        if (!_playing || Clip == null || Clip.Stops.Length == 0 || target == null || target._destroyed)
            return;
        if (!Paused && dt > 0f)
            _elapsed += dt * TimeScale;

        float cycle = _elapsed / Duration;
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
                t = 1f;
                _playing = false;
            }
            else
            {
                t = cycle;
            }
        }

        float e = Easing.Evaluate(Ease, Math.Clamp(t, 0f, 1f));
        Apply(target, Clip.Stops, e);
    }

    static void Apply(Node target, KeyframeStop[] stops, float t)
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
        float u = span > 1e-6f ? Math.Clamp((t - a.Offset) / span, 0f, 1f) : 1f;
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
    }

    static void WriteStop(Node target, in KeyframeStop s)
    {
        if ((s.Mask & KeyframeMask.Opacity) != 0) target.Alpha = s.Opacity;
        if ((s.Mask & KeyframeMask.Scale) != 0) { target.ScaleX = s.ScaleX; target.ScaleY = s.ScaleY; }
        if ((s.Mask & KeyframeMask.Rotation) != 0) target.Rotation = s.Rotation;
    }
}
