using Digiplay;
using Digiplay.Board;
using GinRummy.UI;

namespace GinRummy;

public sealed class GinLoginScene : Scene
{
    public readonly BoardClient Client;
    public readonly LoginFlow Flow;
    public GinLoginScene(BoardClient client)
    {
        Client = client;
        Flow = new LoginFlow(client, LobbyScreen.GameId);
    }
    /*
    public readonly BoardClient Client;
    public readonly LoginFlow Flow;
    public LoginScreen Screen;
    bool _handedOff;

    public GinLoginScene(BoardClient client)
    {
        Client = client;
        Flow = new LoginFlow(client, LobbyScreen.GameId);
    }

    public override void OnEnter()
    {
        Screen = AddChild(new LoginScreen { Name = "LoginScreen", FitScreen = true, Flow = Flow });
        Flow.OnReady += OnLoginReady;
        _ = Flow.StartAsync(forceChoice: true);
    }

    void OnLoginReady(bool resumeTable)
    {
        if (Stage == null) return;
        _handedOff = true;
        Log.Info("gin", $"LoginFlow READY -> LobbyScene (playerId={Client.Player.PlayerId}, resumeTable={resumeTable})");
        Stage.Goto(new GinLobbyScene(Client));
    }

    public override void OnUpdate(float dt) => Client?.Tick(dt);

    public override void OnExit()
    {
        Flow.OnReady -= OnLoginReady;
        if (!_handedOff)
            Client?.Dispose();
    }
}*/
}
