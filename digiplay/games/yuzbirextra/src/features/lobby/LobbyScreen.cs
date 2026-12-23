using Digiplay;
using Digiplay.Board;

namespace YuzbirExtra.UI;

// 101 Okey Extra Lobby ekrani: tum oyuncu, lobi listesi, online stats push ve masa listesi LobbyScreenBase'ten gelir.
[UiTemplate("./LobbyScreen.html")]
public partial class LobbyScreen : LobbyScreenBase
{
    public string Leader1 = "—";
    public string Leader2 = "—";
    public string Leader3 = "—";

    protected override bool AutoPollTables => true;

    public LobbyScreen(BoardClient client = null) : base(client) { }

    protected override void SyncFromPlayer()
    {
        base.SyncFromPlayer();
        if (XpFill != null)
            XpFill.Width = 16f + 114f * XpProgress;
    }

    void OnToggleMusic() => Log.Info("yuzbir", "ToggleMusic clicked");

    protected override void OnBackToLogin()
        => Stage?.Goto(new LoginScreen(Client));
}
