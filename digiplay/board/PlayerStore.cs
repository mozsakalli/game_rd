using System;
using System.Threading.Tasks;
using M;

namespace Digiplay.Board;

// Oyuncu durumu deposu (M.PlayerState): bakiye, seviye, envanter, aktif masa id, otomatik TimeSync.
public sealed class PlayerStore
{
    readonly BoardClient _client;

    public PlayerState State { get; private set; }
    public long PlayerId => State?.PlayerId ?? 0;
    public string Nick => State?.Nick ?? "";
    public int CurrentTableId => State?.CurrentTableId ?? 0;
    public bool HasActiveTable => CurrentTableId > 0;

    public event Action<PlayerState> OnUpdated;

    internal PlayerStore(BoardClient client)
    {
        _client = client;
        _client.On<PlayerState>(Apply);
    }

    public async Task<PlayerState> LoadAsync()
    {
        var state = await _client.RequestAsync<PlayerState>(Endpoint.PlayerGetState);
        if (state != null)
            Apply(state);
        return state;
    }

    public long ItemAmount(string key)
    {
        if (State?.Inventory == null || string.IsNullOrEmpty(key))
            return 0;
        return State.Inventory.TryGetValue(key, out var item) && item != null ? item.EffectiveAmount : 0;
    }

    public void Apply(PlayerState state)
    {
        if (state == null) return;
        State = state;
        if (state.ServerTime > 0)
            _client.Time.Sync(state.ServerTime);
        OnUpdated?.Invoke(state);
    }

    internal void Clear() => State = null;
}
