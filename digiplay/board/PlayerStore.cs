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

    // Standart envanter kisayollari (tum Digitoy oyunlarinda ortak item anahtarlari)
    public long Coins => ItemAmount("coin");
    public long Gems => ItemAmount("gem");
    public int Level => (int)Math.Max(1, ItemAmount("level"));
    public long Xp => ItemAmount("xp");
    public int AvatarId => (int)ItemAmount("current_avatar");
    public float XpProgress { get; private set; }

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
        // XP yuzdesi (0..1): sunucu level tablosu yoksa xp % 1000 fallback
        long xp = Xp;
        XpProgress = Math.Clamp((xp % 1000L) / 1000f, 0f, 1f);
        OnUpdated?.Invoke(state);
    }

#if !DE_AOT
    // Dev Studio icin: UI alanlarini kopyalamadan gercek PlayerState + Apply() uzerinden test verisi surer.
    public void ApplyDevSnapshot(long playerId, string nick, long coins, long gems = 0, int level = 1, long xp = 450, int avatarId = 0)
    {
        var inv = new System.Collections.Generic.Dictionary<string, InventoryItem>
        {
            ["coin"] = new InventoryItem { Amount = coins },
            ["gem"] = new InventoryItem { Amount = gems },
            ["level"] = new InventoryItem { Amount = level },
            ["xp"] = new InventoryItem { Amount = xp },
            ["current_avatar"] = new InventoryItem { Amount = avatarId }
        };
        Apply(new PlayerState
        {
            PlayerId = playerId,
            Nick = nick ?? "Player",
            Inventory = inv
        });
    }
#endif

    internal void Clear() => State = null;
}
