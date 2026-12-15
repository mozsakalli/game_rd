using Digiplay;
using Digiplay.Board;

namespace GinRummy;

public sealed class GinEntry : IGameEntry
{
    public void Start(Stage stage, AssetDatabase assets)
    {
        BoardDialogs.Register();
        Dialogs.Bind(stage);
        var client = new BoardClient();
        stage.Goto(new GinRummy.UI.LoginScreen(client));
    }
}
