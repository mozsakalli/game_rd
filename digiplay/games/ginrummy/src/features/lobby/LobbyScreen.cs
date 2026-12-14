using System.Threading.Tasks;
using Digiplay;
using Digiplay.Board;
using M;

namespace GinRummy.UI;

public partial class LobbyScreen
{
    public const int GameId = 7;

    public BoardClient Client;

    public string StatusText = "Connecting...";
    public string PlayerSummary = "";
    public string ServerText = "Server: -";
    public string ConfigText = "Config: -";
    public string TableText = "Tables: -";

    int _tableCount = -1;

    public override void OnUpdate(float dt)
    {
        if (Client != null)
        {
            StatusText = Client.State.ToString();
            ServerText = $"Server: {Client.ConnectedUrl ?? "-"}";
            if (Client.Player.PlayerId > 0)
            {
                string nick = string.IsNullOrEmpty(Client.Player.Nick) ? $"Player #{Client.Player.PlayerId}" : Client.Player.Nick;
                PlayerSummary = $"{nick}  |  ID: {Client.Player.PlayerId}";
            }
            ConfigText = Client.Config.DefinitionsVersion > 0
                ? $"Config: v{Client.Config.DefinitionsVersion}  |  Remote v{Client.Config.RemoteVersion}"
                : "Config: loading...";
            TableText = _tableCount >= 0
                ? $"Lobby tables: {_tableCount}  |  InTable: {Client.Table.InTable}"
                : $"InTable: {Client.Table.InTable}";
        }
        base.OnUpdate(dt);
    }

    void OnRefreshTables() => _ = FetchTablesAsync();
    void OnPlayNow() => _ = PlayNowAsync();

    async Task FetchTablesAsync()
    {
        if (Client == null || !Client.IsSessionReady) return;
        var res = await Client.RequestAsync<object>(Endpoint.LobbyGetTables, null);
        _tableCount = res != null ? 1 : 0;
        Log.Info("gin", $"LobbyGetTables -> {res?.GetType().Name ?? "null"}");
    }

    async Task PlayNowAsync()
    {
        if (Client == null || !Client.IsSessionReady) return;
        var res = await Client.RequestAsync<object>(Endpoint.TablePlayNow, null);
        Log.Info("gin", $"TablePlayNow -> {res?.GetType().Name ?? "null"}");
    }
}
