using Digiplay;
using Digiplay.Board;
using GinRummy.UI;

namespace GinRummy;

public sealed class GinLobbyScene : Scene
{
    public readonly BoardClient Client;
    public LobbyScreen Screen;

    public GinLobbyScene(BoardClient client) => Client = client;

    public override void OnEnter()
    {
        Screen = AddChild(new LobbyScreen { Name = "LobbyScreen", FitScreen = true, Client = Client });
    }

    public override void OnUpdate(float dt) => Client?.Tick(dt);

    public override void OnExit() => Client?.Dispose();
}
