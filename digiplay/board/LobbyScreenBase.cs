using System;
using System.Collections.Generic;
using Digiplay;
using M;

namespace Digiplay.Board;

// Tum Digitoy board oyunlari icin ortak, yerlesimsiz (headless) prod Lobby tabani.
// Oyuncu, envanter, LobbyStore (Definitions.Events("lobby")), gercek OnlineStats push aboneligi
// ve yaris-korumali masa listesi tum oyunlarda tek yerden standart olarak saglanir.
public abstract class LobbyScreenBase : UiView
{
    public BoardClient Client { get; set; }

    // Oyuncu & envanter alanlari (PlayerStore.OnUpdated ile canli akar)
    public long PlayerId;
    public string Nick = "";
    public string PlayerSummary = "";
    public int Level = 1;
    public string LevelText = "1";
    public float XpProgress;
    public int AvatarId;
    public long Coins;
    public string CoinsText = "0";
    public long Gems;
    public string GemsText = "0";

    // Canli online istatistik (LobbyStore push aboneliginden)
    public int OnlineCount;
    public string OnlineText = "0";
    public string ServerText = "";

    // Aktif Lobi / Oda (LobbyStore -> gercek EconomyDefinitions.Events("lobby"))
    public string ActiveLobbyTitle = "—";
    public string ActiveLobbyDesc = "";
    public string ActiveLobbyBetText = "";
    public string ActiveLobbyEntryText = "";
    public string ActiveLobbyOnlineText = "0";
    public bool ActiveLobbyLocked;
    public string ActiveLobbyLockText = "";
    public string LobbyPageText = "";

    // Canli Masa Listesi (LobbyStore -> gercek Endpoint.LobbyGetTables)
    public int TableCount;
    public string TablesStatusText = "";
    public bool HasTable0;
    public string Table0Title = "";
    public string Table0Bet = "";
    public string Table0Players = "";
    public bool HasTable1;
    public string Table1Title = "";
    public string Table1Bet = "";
    public string Table1Players = "";

    // Evrensel feature rozetleri / durumlari (kullanan oyun baglar)
    public bool DailyBonusReady;
    public string DailyBonusTimer = "";
    public string DailyBonusBtnText = "";
    public int FriendsBadge;
    public int InboxBadge;
    public int MissionsBadge;
    public bool HasFriendsBadge => FriendsBadge > 0;
    public bool HasInboxBadge => InboxBadge > 0;
    public bool HasMissionsBadge => MissionsBadge > 0;
    public string FriendsBadgeText => FriendsBadge.ToString();
    public string InboxBadgeText => InboxBadge.ToString();
    public string MissionsBadgeText => MissionsBadge.ToString();

    protected virtual int GameId => AppInfo.GameId;
    protected virtual float TablePollIntervalSec => 5f;
    protected virtual bool AutoPollTables => false;

    float _tablePollTimer;
    bool _disconnectedPromptShown;
    int _locVersion = -1;

    protected LobbyScreenBase(BoardClient client = null) => Client = client;

    public override void OnReady()
    {
        base.OnReady();
        if (Client != null)
        {
            Client.Player.OnUpdated += HandlePlayerUpdated;
            Client.OnDisconnected += HandleDisconnected;
            Client.Lobby.OnLobbiesChanged += SyncLobbyState;
            Client.Lobby.OnOnlineStats += HandleOnlineStats;
            Client.Lobby.OnTablesChanged += SyncTablesState;

            SyncFromPlayer();
            Client.Lobby.RefreshLobbies();
            SyncLobbyState();
            SyncTablesState();

            if (Client.IsConnected)
            {
                _ = Client.Lobby.SubscribeOnlineStatsAsync(15, bitCount: 8);
                if (AutoPollTables)
                    _ = Client.Lobby.RefreshTablesAsync();
            }
        }
    }

    public override void OnExit()
    {
        if (Client != null)
        {
            Client.Player.OnUpdated -= HandlePlayerUpdated;
            Client.OnDisconnected -= HandleDisconnected;
            Client.Lobby.OnLobbiesChanged -= SyncLobbyState;
            Client.Lobby.OnOnlineStats -= HandleOnlineStats;
            Client.Lobby.OnTablesChanged -= SyncTablesState;
            _ = Client.Lobby.UnsubscribeOnlineStatsAsync();
        }
        base.OnExit();
    }

    public override void OnUpdate(float dt)
    {
        Client?.Tick(dt);
        if (_locVersion != Localize.Version)
        {
            _locVersion = Localize.Version;
            SyncLobbyState();
            SyncTablesState();
        }
        DailyBonusBtnText = string.IsNullOrEmpty(DailyBonusTimer) ? Localize.Get("lobby.daily_bonus") : DailyBonusTimer;

        if (AutoPollTables && Client != null && Client.IsConnected && !Client.Lobby.TablesLoading && TablePollIntervalSec > 0f)
        {
            _tablePollTimer += dt;
            if (_tablePollTimer >= TablePollIntervalSec)
            {
                _tablePollTimer = 0f;
                _ = Client.Lobby.RefreshTablesAsync();
            }
        }
        base.OnUpdate(dt);
    }

    void HandlePlayerUpdated(PlayerState _)
    {
        SyncFromPlayer();
        SyncLobbyState();
    }

    void HandleOnlineStats(OnlineStatsResponse stats)
    {
        if (stats == null) return;
        OnlineCount = stats.TotalOnline;
        OnlineText = LobbyFormat.ShortNumber(OnlineCount);
        SyncLobbyState();
        OnOnlineStatsUpdated(stats);
    }

    protected virtual void OnOnlineStatsUpdated(OnlineStatsResponse stats) { }

    protected virtual void SyncFromPlayer()
    {
        if (Client == null) return;
        PlayerId = Client.Player.PlayerId;
        Nick = string.IsNullOrEmpty(Client.Player.Nick) ? $"Player #{PlayerId}" : Client.Player.Nick;
        PlayerSummary = $"{Nick} (#{PlayerId})";
        Level = Client.Player.Level;
        LevelText = Level.ToString();
        XpProgress = Client.Player.XpProgress;
        AvatarId = Client.Player.AvatarId;
        Coins = Client.Player.Coins;
        CoinsText = LobbyFormat.ShortNumber(Coins);
        Gems = Client.Player.Gems;
        GemsText = LobbyFormat.ShortNumber(Gems);
        ServerText = Client.IsConnected ? $"Connected: {Client.ConnectedUrl}" : "";
    }

    protected virtual void SyncLobbyState()
    {
        if (Client == null) return;
        var l = Client.Lobby.ActiveLobby;
        if (l == null)
        {
            ActiveLobbyTitle = "—";
            ActiveLobbyDesc = "";
            ActiveLobbyBetText = "";
            ActiveLobbyEntryText = "";
            ActiveLobbyOnlineText = "0";
            ActiveLobbyLocked = false;
            ActiveLobbyLockText = "";
            LobbyPageText = "";
            return;
        }
        ActiveLobbyTitle = l.Title;
        ActiveLobbyDesc = l.Description;
        ActiveLobbyBetText = l.MinBet == l.MaxBet
            ? LobbyFormat.ShortNumber(l.MinBet)
            : $"{LobbyFormat.ShortNumber(l.MinBet)} - {LobbyFormat.ShortNumber(l.MaxBet)}";
        ActiveLobbyEntryText = LobbyFormat.ShortNumber(l.Entry > 0 ? l.Entry : l.MinBet);
        ActiveLobbyOnlineText = LobbyFormat.ShortNumber(l.OnlineCount);
        var reason = l.EvaluateLock(Client.Player);
        ActiveLobbyLocked = reason != LobbyLockReason.None;
        ActiveLobbyLockText = reason switch
        {
            LobbyLockReason.Level => $"LVL {l.RequiredLevel}",
            LobbyLockReason.NotEnoughCoins => Localize.Get("lobby.shop"),
            LobbyLockReason.TooRich => "MAX",
            _ => ""
        };
        LobbyPageText = $"{Client.Lobby.ActiveIndex + 1} / {Client.Lobby.Lobbies.Count}";
    }

    protected virtual void SyncTablesState()
    {
        if (Client == null) return;
        var list = Client.Lobby.Tables;
        TableCount = list.Count;
        HasTable0 = list.Count > 0;
        if (HasTable0)
        {
            var t = list[0];
            Table0Title = $"#{t.TableId}";
            Table0Bet = LobbyFormat.ShortNumber(t.Bet);
            Table0Players = $"{t.Players?.Count ?? 0} / 4";
        }
        HasTable1 = list.Count > 1;
        if (HasTable1)
        {
            var t = list[1];
            Table1Title = $"#{t.TableId}";
            Table1Bet = LobbyFormat.ShortNumber(t.Bet);
            Table1Players = $"{t.Players?.Count ?? 0} / 4";
        }
        TablesStatusText = !Client.IsConnected ? ""
            : Client.Lobby.TablesLoading ? Localize.Get("login.loading")
            : list.Count == 0 ? $"{Localize.Get("lobby.tables")}: 0"
            : "";
    }

    protected virtual void HandleDisconnected(CloseReason reason)
    {
        if (_disconnectedPromptShown || IsDestroyed) return;
        _disconnectedPromptShown = true;
        Dialogs.ShowToast(Localize.Get("login.error_connect"));
    }

    // Standart lobi / masa / feature aksiyonlari
    protected virtual void OnPrevLobby()
    {
        if (Client != null && Client.Lobby.PrevLobby() && AutoPollTables)
            _ = Client.Lobby.RefreshTablesAsync();
    }

    protected virtual void OnNextLobby()
    {
        if (Client != null && Client.Lobby.NextLobby() && AutoPollTables)
            _ = Client.Lobby.RefreshTablesAsync();
    }

    protected virtual void OnPlayNow()
    {
        if (Client != null && Client.IsConnected)
            _ = Client.Lobby.PlayNowAsync(GameId);
        else
            Log.Info("lobby", $"PlayNow clicked (gameId={GameId})");
    }

    protected virtual void OnPlayActiveLobby()
    {
        if (ActiveLobbyLocked) { OnOpenShop(); return; }
        OnPlayNow();
    }

    protected virtual void OnJoinTable0()
    {
        if (Client != null && Client.Lobby.Tables.Count > 0)
            _ = Client.Lobby.JoinTableAsync(GameId, Client.Lobby.Tables[0].TableId);
    }

    protected virtual void OnJoinTable1()
    {
        if (Client != null && Client.Lobby.Tables.Count > 1)
            _ = Client.Lobby.JoinTableAsync(GameId, Client.Lobby.Tables[1].TableId);
    }

    protected virtual void OnCreateTable() => Log.Info("lobby", "CreateTable clicked");
    protected virtual void OnFilterTables() => Log.Info("lobby", "FilterTables clicked");
    protected virtual void OnOpenShop() => Log.Info("lobby", "Shop clicked");
    protected virtual void OnOpenSettings() => Log.Info("lobby", "Settings clicked");
    protected virtual void OnOpenProfile() => Log.Info("lobby", "Profile clicked");
    protected virtual void OnOpenLeaderboard() => Log.Info("lobby", "Leaderboard clicked");
    protected virtual void OnOpenFriends() => Log.Info("lobby", "Friends clicked");
    protected virtual void OnOpenInbox() => Log.Info("lobby", "Inbox clicked");
    protected virtual void OnOpenMissions() => Log.Info("lobby", "Missions clicked");
    protected virtual void OnOpenDailyBonus() => Log.Info("lobby", "DailyBonus clicked");
    protected virtual void OnWatchAd() => Log.Info("lobby", "WatchAd clicked");
    protected virtual void OnOpenHowToPlay() => Log.Info("lobby", "HowToPlay clicked");
    protected virtual void OnInviteFriends() => Log.Info("lobby", "Invite clicked");
    protected virtual void OnBackToLogin() => Log.Info("lobby", "BackToLogin requested");

#if !DE_AOT
    [DevAction("Rich Player (1.25M)")] void DevRich()
    {
        Client?.Player.ApplyDevSnapshot(1351190, "ProPlayer", 1_250_000, 480, level: 28, xp: 760, avatarId: 3);
        OnlineCount = 14_820; OnlineText = LobbyFormat.ShortNumber(OnlineCount);
    }

    [DevAction("Low Coins (250)")] void DevLowCoins()
        => Client?.Player.ApplyDevSnapshot(1351190, "Newbie_42", 250, 0, level: 2, xp: 180, avatarId: 0);

    [DevAction("Toggle Badges")] void DevBadges()
    {
        bool on = FriendsBadge == 0;
        FriendsBadge = on ? 3 : 0;
        InboxBadge = on ? 2 : 0;
        MissionsBadge = on ? 1 : 0;
        DailyBonusReady = on;
        DailyBonusTimer = on ? "" : LobbyFormat.Countdown(3725);
    }

    [DevAction("Simulate Disconnect")] void DevDisconnect()
    {
        _disconnectedPromptShown = false;
        HandleDisconnected(CloseReason.Aborted);
    }

    [DevAction("Back to Login")] void DevBackToLogin() => OnBackToLogin();
#endif
}
