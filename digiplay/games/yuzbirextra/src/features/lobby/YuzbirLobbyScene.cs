using Digiplay;
using Digiplay.Board;
using YuzbirExtra.UI;

namespace YuzbirExtra;

public sealed class YuzbirLobbyScene : Scene
{
    public readonly BoardClient Client;

    public YuzbirLobbyScene(BoardClient client) => Client = client;

    public override void OnEnter()
    {
        AddChild(new LobbyScreen { Name = "LobbyScreen", Client = Client });
    }

    public override void OnUpdate(float dt) => Client?.Tick(dt);

    public override void OnExit() => Client?.Dispose();
}
