using System;
using System.Collections.Generic;
using Digiplay;
using Digiplay.Board;

namespace GinRummy.UI;

public partial class LoginScreen
{
    public LoginFlow Flow;

    public string StatusText = "";
    public string VersionText = "Version 5.0.6";
    public bool ShowForm;
    public bool ShowProgress;
    public bool HasError;

    float _visualProgress;
    bool _fxCreated;

    public override void OnReady()
    {
        base.OnReady();
        if (!_fxCreated && FxLayer != null)
        {
            _fxCreated = true;
            FxLayer.AddChild(ParticlePreset.Load(Assets, "features/login/fx/logo_fx.particle.json"));
        }
    }

    public override void OnUpdate(float dt)
    {
        if (Flow != null)
        {
            StatusText = Localize.Get(Flow.StatusKey);
            ShowForm = Flow.ShowForm;
            ShowProgress = Flow.ShowProgress;
            HasError = Flow.CanRetry;

            float target = Flow.Progress;
            _visualProgress += (target - _visualProgress) * Math.Min(1f, dt * 8f);
            if (BarFill != null)
                BarFill.Width = 36f + (372f - 36f) * Math.Clamp(_visualProgress, 0f, 1f);
        }
        base.OnUpdate(dt);
    }

    void OnGuest() => _ = Flow?.LoginAsGuestAsync();

    void OnFacebook()
    {
        Log.Info("gin", "Facebook button tapped (falling back to guest auth for now)");
        _ = Flow?.LoginAsGuestAsync();
    }

    void OnApple()
    {
        Log.Info("gin", "Apple button tapped (falling back to guest auth for now)");
        _ = Flow?.LoginAsGuestAsync();
    }
}
