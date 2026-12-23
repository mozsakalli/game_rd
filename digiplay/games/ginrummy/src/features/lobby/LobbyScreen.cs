using Digiplay;
using Digiplay.Board;

namespace GinRummy.UI;

// Gin Rummy Extra Lobby ekrani: tum oyuncu, envanter, lobi listesi (Definitions.Events("lobby")),
// OnlineStats push ve aksiyonlar Digiplay.Board.LobbyScreenBase'ten gelir.
[UiTemplate("./LobbyScreen.html")]
public partial class LobbyScreen : LobbyScreenBase
{
    public new const int GameId = 7;

    public string OnlinePlayersLabel => $"{OnlineText} {Localize.Get("lobby.players")}";

    public LobbyScreen(BoardClient client = null) : base(client) { }

    protected override void SyncFromPlayer()
    {
        base.SyncFromPlayer();
        if (XpFill != null)
            XpFill.Width = 14f + 86f * XpProgress;
    }

    protected override void OnBackToLogin()
        => Stage?.Goto(new LoginScreen(Client));
}
