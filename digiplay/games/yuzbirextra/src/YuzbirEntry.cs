using Digiplay;
using Digiplay.Board;

namespace YuzbirExtra;

public sealed class YuzbirEntry : IGameEntry
{
    public void Start(Stage stage, AssetDatabase assets)
    {
        BoardDialogs.Register();
        Dialogs.Bind(stage);
        var client = new BoardClient();
        stage.Goto(new YuzbirExtra.UI.LoginScreen(client));
    }
}
