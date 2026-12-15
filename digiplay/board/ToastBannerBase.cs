using Digiplay;

namespace Digiplay.Board;

// Evrensel ust-orta toast tabani: giris/bekleme/cikis hareketi %100 CSS @keyframes (ToastBanner.css) ile calisir.
// Animasyon bitince kendini otomatik Destroy() eder (sifir C# tween, sifir bosta node).
public abstract class ToastBannerBase : UiView
{
    public string Message = "";
    bool _sawPlaying;

    public void Show(string message, float holdSeconds = 4f)
    {
        Message = message ?? "";
        _sawPlaying = false;
    }

    public override void OnUpdate(float dt)
    {
        base.OnUpdate(dt);
        if (HasPlayingAnimations)
        {
            _sawPlaying = true;
            return;
        }
        if (_sawPlaying)
        {
            Dialogs.NotifyClosed(this);
            if (!IsDestroyed) Destroy();
        }
    }
}
