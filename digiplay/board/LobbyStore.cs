using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Digiplay;
using M;

namespace Digiplay.Board;

public enum LobbyLockReason
{
    None = 0,
    Level = 1,
    NotEnoughCoins = 2,
    TooRich = 3,
    PurchaseRequired = 4
}

// Sunucu EconomyDefinitions.Events ("lobby" tag'li) -> evrensel Lobby/Oda modeli.
public sealed class LobbyInfo
{
    public int Id;
    public string EventId = "";
    public string TitleKey = "";
    public string DescriptionKey = "";
    public string Asset = "";
    public long HandCount;
    public long Entry;
    public long MinBet;
    public long MaxBet;
    public long MaxBalance;
    public float Rake;
    public int RequiredLevel;
    public int OnlineCount;
    public int OnlineTables;
    public Event Event;

    public string Title => !string.IsNullOrEmpty(TitleKey) ? Localize.Get(TitleKey) : EventId;
    public string Description => !string.IsNullOrEmpty(DescriptionKey) ? Localize.Get(DescriptionKey) : "";

    public LobbyLockReason EvaluateLock(PlayerStore player)
    {
        if (player == null || player.State == null)
            return LobbyLockReason.None;
        if (RequiredLevel > 0 && player.Level < RequiredLevel)
            return LobbyLockReason.Level;
        if (MaxBalance > 0 && player.Coins > MaxBalance)
            return LobbyLockReason.TooRich;
        if (Entry > 0 && player.Coins < Entry)
            return LobbyLockReason.NotEnoughCoins;
        return LobbyLockReason.None;
    }

    public bool IsLocked(PlayerStore player) => EvaluateLock(player) != LobbyLockReason.None;
}

// Tum Digitoy board oyunlari icin ortak Lobby servisi:
//  - Definitions.Events("lobby") -> sirali LobbyInfo listesi
//  - Endpoint.LobbySubscribeOnlineStats push aboneligi (+ LobbyStats[id] canli oyuncu sayilari)
//  - Yaris-korumali (versioned) masa listesi (Endpoint.LobbyGetTables, BitCount=8, BitValue=lobbyId)
public sealed class LobbyStore
{
    public const string LobbyTag = "lobby";

    readonly BoardClient _client;
    readonly List<LobbyInfo> _lobbies = new();
    readonly List<TablePreview> _tables = new();

    long _cachedDefVersion = -1;
    int _activeIndex;
    int _tablesVersion;

    public IReadOnlyList<LobbyInfo> Lobbies => _lobbies;
    public IReadOnlyList<TablePreview> Tables => _tables;
    public int ActiveIndex => _activeIndex;
    public LobbyInfo ActiveLobby => (_activeIndex >= 0 && _activeIndex < _lobbies.Count) ? _lobbies[_activeIndex] : null;

    public int TotalOnline { get; private set; }
    public int TotalAvailable { get; private set; }
    public int TotalInGame { get; private set; }
    public bool IsStatsSubscribed { get; private set; }
    public bool TablesLoading { get; private set; }

    public event Action OnLobbiesChanged;
    public event Action<OnlineStatsResponse> OnOnlineStats;
    public event Action OnTablesChanged;

    internal LobbyStore(BoardClient client)
    {
        _client = client;
        _client.On<OnlineStatsResponse>(HandleOnlineStats);
    }

    // ConfigStore.Definitions.Events icinden "lobby" etiketli gercek odalari cikarir (Entry'ye gore sirali).
    public void RefreshLobbies(bool force = false)
    {
        var defs = _client.Config.Definitions;
        if (defs == null || defs.Events == null)
        {
            if (_lobbies.Count > 0) { _lobbies.Clear(); _activeIndex = 0; OnLobbiesChanged?.Invoke(); }
            return;
        }
        if (!force && _cachedDefVersion == defs.Version && _lobbies.Count > 0)
            return;
        _cachedDefVersion = defs.Version;

        int prevId = ActiveLobby?.Id ?? -1;
        _lobbies.Clear();

        foreach (var kv in defs.Events)
        {
            var evt = kv.Value;
            if (evt == null || evt.Tags == null || !HasTag(evt.Tags, LobbyTag))
                continue;

            var info = new LobbyInfo
            {
                Id = ParamInt(evt, "id"),
                EventId = evt.Id ?? "",
                TitleKey = evt.MetaData?.Title ?? "",
                DescriptionKey = evt.MetaData?.Description ?? "",
                Asset = evt.MetaData?.Asset ?? "",
                HandCount = ParamLong(evt, "hand"),
                Entry = ParamLong(evt, "entry"),
                MinBet = ParamLong(evt, "minBet"),
                MaxBet = ParamLong(evt, "maxBet"),
                MaxBalance = ParamLong(evt, "maxBalance"),
                Rake = Math.Clamp(ParamFloat(evt, "rake"), 0f, 100f),
                RequiredLevel = ExtractRequiredLevel(evt),
                Event = evt
            };
            _lobbies.Add(info);
        }

        _lobbies.Sort((a, b) => a.Entry != b.Entry ? a.Entry.CompareTo(b.Entry) : a.Id.CompareTo(b.Id));

        _activeIndex = 0;
        if (prevId >= 0)
        {
            for (int i = 0; i < _lobbies.Count; i++)
                if (_lobbies[i].Id == prevId) { _activeIndex = i; break; }
        }
        else
        {
            SelectPreferredLobby();
        }
        OnLobbiesChanged?.Invoke();
    }

    // Oyuncunun mevcut bakiyesi/seviyesi ile girebilecegi en uygun acik lobiyi secer.
    public void SelectPreferredLobby()
    {
        if (_lobbies.Count == 0) { _activeIndex = 0; return; }
        for (int i = _lobbies.Count - 1; i >= 0; i--)
        {
            if (!_lobbies[i].IsLocked(_client.Player))
            {
                _activeIndex = i;
                return;
            }
        }
        _activeIndex = 0;
    }

    public bool SelectLobby(int index)
    {
        if (_lobbies.Count == 0) return false;
        int wrapped = ((index % _lobbies.Count) + _lobbies.Count) % _lobbies.Count;
        if (wrapped == _activeIndex) return false;
        _activeIndex = wrapped;
        _tables.Clear();
        OnLobbiesChanged?.Invoke();
        OnTablesChanged?.Invoke();
        return true;
    }

    public bool PrevLobby() => SelectLobby(_activeIndex - 1);
    public bool NextLobby() => SelectLobby(_activeIndex + 1);

    // Gercek sunucu push aboneligi (Endpoint.LobbySubscribeOnlineStats).
    public async Task<OnlineStatsResponse> SubscribeOnlineStatsAsync(int intervalSeconds = 15, int bitCount = 8)
    {
        if (!_client.IsConnected) return null;
        try
        {
            var req = new OnlineStatsSubscribeRequest
            {
                IntervalSeconds = Math.Max(10, intervalSeconds),
                BitCount = bitCount
            };
            var res = await _client.RequestAsync<OnlineStatsResponse>(Endpoint.LobbySubscribeOnlineStats, req);
            if (res != null)
            {
                IsStatsSubscribed = true;
                HandleOnlineStats(res);
            }
            return res;
        }
        catch (Exception ex)
        {
            Log.Warn("lobby", $"SubscribeOnlineStats failed: {ex.Message}");
            return null;
        }
    }

    public async Task UnsubscribeOnlineStatsAsync()
    {
        if (!IsStatsSubscribed) return;
        IsStatsSubscribed = false;
        if (!_client.IsConnected) return;
        try { await _client.RequestAsync<object>(Endpoint.LobbyUnsubscribeOnlineStats); }
        catch { }
    }

    void HandleOnlineStats(OnlineStatsResponse stats)
    {
        if (stats == null) return;
        TotalOnline = stats.TotalOnline;
        TotalAvailable = stats.TotalAvailable;
        TotalInGame = stats.TotalInGame;
        if (stats.LobbyStats != null)
        {
            for (int i = 0; i < _lobbies.Count; i++)
            {
                var l = _lobbies[i];
                if (stats.LobbyStats.TryGetValue(l.Id, out var bs) && bs != null)
                {
                    l.OnlineCount = bs.PlayerCount;
                    l.OnlineTables = bs.TableCount;
                }
            }
        }
        OnOnlineStats?.Invoke(stats);
    }

    // Secili lobi icin yaris-korumali masa listesi cekimi (kilitli lobide gereksiz istek atmaz).
    public async Task<IReadOnlyList<TablePreview>> RefreshTablesAsync(long? flags = null, TablePhase? phase = null, int limit = 50)
    {
        int ver = ++_tablesVersion;
        var active = ActiveLobby;
        if (!_client.IsConnected || (active != null && active.IsLocked(_client.Player)))
        {
            _tables.Clear();
            TablesLoading = false;
            OnTablesChanged?.Invoke();
            return _tables;
        }

        TablesLoading = true;
        OnTablesChanged?.Invoke();
        try
        {
            var req = new TableListRequest
            {
                Flags = flags,
                BitCount = active != null ? 8 : null,
                BitValue = active?.Id,
                Phase = phase,
                Limit = limit
            };
            var res = await _client.Table.GetTablesAsync(req);
            if (ver != _tablesVersion)
                return _tables; // Lobi degisti: eski cevabi at
            _tables.Clear();
            if (res?.Tables != null)
                _tables.AddRange(res.Tables);
        }
        catch (Exception ex)
        {
            Log.Warn("lobby", $"RefreshTables failed: {ex.Message}");
        }
        finally
        {
            if (ver == _tablesVersion)
            {
                TablesLoading = false;
                OnTablesChanged?.Invoke();
            }
        }
        return _tables;
    }

    public Task<GameActionResult> PlayNowAsync(int gameId)
        => _client.Table.PlayNowAsync(new GameActionRequest { GameId = gameId, Action = GameAction.PlayNow });

    public Task<GameActionResult> JoinTableAsync(int gameId, int tableId)
        => _client.Table.JoinAsync(gameId, tableId);

    internal void Clear()
    {
        _lobbies.Clear();
        _tables.Clear();
        _cachedDefVersion = -1;
        _activeIndex = 0;
        _tablesVersion++;
        TotalOnline = TotalAvailable = TotalInGame = 0;
        IsStatsSubscribed = false;
        TablesLoading = false;
    }

    static bool HasTag(List<string> tags, string target)
    {
        for (int i = 0; i < tags.Count; i++)
            if (string.Equals(tags[i], target, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static int ParamInt(Event e, string key)
        => int.TryParse(e.Param(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    static long ParamLong(Event e, string key)
        => long.TryParse(e.Param(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

    static float ParamFloat(Event e, string key)
        => float.TryParse(e.Param(key), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

    static int ExtractRequiredLevel(Event e)
    {
        if (e.Cost == null) return 0;
        int maxLvl = 0;
        for (int i = 0; i < e.Cost.Count; i++)
        {
            var opt = e.Cost[i];
            if (opt == null) continue;
            if (opt.TryGetValue("level", out long lvl) && lvl > maxLvl) maxLvl = (int)lvl;
        }
        return maxLvl;
    }
}
