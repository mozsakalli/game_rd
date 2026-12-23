using Digiplay;
using Digiplay.Board;

namespace GinRummy.UI;

// Tum standart login akisi, modallar, toast ve DevAction'lar Digiplay.Board.LoginScreenBase'ten gelir.
// Gin Rummy sadece kendi HTML/CSS gorunumunu, logo partikullerini ve lobby gecisini baglar.
[UiTemplate("./LoginScreen.html")]
public partial class LoginScreen : LoginScreenBase
{
    bool _fxCreated;

    protected override Box BarFillBox => BarFill;

    public LoginScreen(BoardClient client = null) : base(client) { }

    public override void OnReady()
    {
        base.OnReady();
        if (!_fxCreated && FxLayer != null)
        {
            _fxCreated = true;
            FxLayer.AddChild(ParticlePreset.Load(Assets, "features/login/fx/logo_fx.particle.json"));
        }
    }

    protected override void OnLoginComplete(bool resumeTable)
        => Stage?.Goto(new GinLobbyScene(Client));
}
