using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using M;

namespace Digiplay.Board;

// Aktif masa durumu (M.TableState) + masa listesi / katilma / aksiyon istekleri.
public sealed class TableStore
{
    readonly BoardClient _client;

    public TableState Current { get; private set; }
    public bool InTable => Current != null && Current.TableId > 0;

    public event Action<TableState> OnStateChanged;

    internal TableStore(BoardClient client)
    {
        _client = client;
        _client.On<TableState>(Apply);
    }

    public Task<TableListResponse> GetTablesAsync(TableListRequest req)
        => _client.RequestAsync<TableListResponse>(Endpoint.LobbyGetTables, req);

    public Task<OnlineStatsResponse> GetOnlineStatsAsync(OnlineStatsRequest req)
        => _client.RequestAsync<OnlineStatsResponse>(Endpoint.LobbyGetOnlineStats, req);

    public async Task<GameActionResult> PlayNowAsync(GameActionRequest req)
    {
        var res = await _client.RequestAsync<GameActionResult>(Endpoint.TablePlayNow, req);
        if (res != null && res.Ok && res.TableState != null)
            Apply(res.TableState);
        return res;
    }

    public async Task<GameActionResult> CreateAsync(GameActionRequest req)
    {
        var res = await _client.RequestAsync<GameActionResult>(Endpoint.TableCreate, req);
        if (res != null && res.Ok && res.TableState != null)
            Apply(res.TableState);
        return res;
    }

    public async Task<GameActionResult> JoinAsync(int gameId, int tableId)
    {
        var res = await _client.RequestAsync<GameActionResult>(Endpoint.TableJoin,
            new GameActionRequest { GameId = gameId, TableId = tableId, Action = GameAction.JoinTable });
        if (res != null && res.Ok && res.TableState != null)
            Apply(res.TableState);
        return res;
    }

    public async Task<GameActionResult> LeaveAsync(int gameId)
    {
        int tid = Current?.TableId ?? 0;
        var res = await _client.RequestAsync<GameActionResult>(Endpoint.TableLeave,
            new GameActionRequest { GameId = gameId, TableId = tid > 0 ? tid : null, Action = GameAction.LeaveTable });
        if (res != null && res.Ok)
        {
            Current = null;
            OnStateChanged?.Invoke(null);
        }
        return res;
    }

    public async Task<GameActionResult> ActionAsync(GameActionRequest req)
    {
        var res = await _client.RequestAsync<GameActionResult>(Endpoint.TableAction, req);
        if (res != null && res.Ok && res.TableState != null)
            Apply(res.TableState);
        return res;
    }

    public void Apply(TableState state)
    {
        Current = state;
        OnStateChanged?.Invoke(state);
    }

    internal void Clear() => Current = null;
}
