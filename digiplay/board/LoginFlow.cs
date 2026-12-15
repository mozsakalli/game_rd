using System;
using System.Threading.Tasks;
using Digiplay;
using M;

namespace Digiplay.Board;

public enum LoginPhase
{
    Idle,
    LoadingSettings,
    ForceUpdate,
    Maintenance,
    PrivacyChanged,
    WaitingForChoice,
    Connecting,
    Authenticating,
    LoadingSession,
    DeletionPending,
    Ready,
    Failed,
    Banned,
    AccountConflict,
    AccountConflictConfirm
}

// Tum board oyunlari icin ortak, UI'siz, reusable login akisi (Unity LoginController + Server.cs eslenigi).
// Her oyun kendi HTML/CSS LoginScreen'ini bu state makinesine baglar.
public sealed class LoginFlow
{
    public readonly BoardClient Client;
    public readonly int GameId;
    public readonly string BootstrapUrl;
    public readonly string FallbackHost;

    public GameSettings Settings => Client.Directory.Settings;
    public LoginPhase Phase { get; private set; } = LoginPhase.Idle;
    public float Progress { get; private set; }
    public string StatusKey { get; private set; } = "login.connecting";
    public ErrorCode? LastError { get; private set; }
    public BanInfo Ban { get; private set; }
    public AccountSummary ConflictCurrent { get; private set; }
    public AccountSummary ConflictTarget { get; private set; }

    public bool IsBusy => Phase is LoginPhase.LoadingSettings or LoginPhase.Connecting or LoginPhase.Authenticating or LoginPhase.LoadingSession;
    public bool CanRetry => Phase == LoginPhase.Failed;
    public bool ShowForm => Phase is LoginPhase.WaitingForChoice or LoginPhase.Failed or LoginPhase.ForceUpdate or LoginPhase.Maintenance or LoginPhase.PrivacyChanged or LoginPhase.Banned or LoginPhase.AccountConflict or LoginPhase.AccountConflictConfirm or LoginPhase.DeletionPending;
    public bool ShowProgress => IsBusy || Phase == LoginPhase.Ready;
    public bool HasBlockingModal => Phase is LoginPhase.ForceUpdate or LoginPhase.Maintenance or LoginPhase.PrivacyChanged or LoginPhase.Banned or LoginPhase.AccountConflict or LoginPhase.AccountConflictConfirm or LoginPhase.DeletionPending;

    // resumeTable = true ise oyuncu bir masada kalmis (Player.CurrentTableId > 0) -> dogrudan masaya don.
    public event Action<bool> OnReady;

    string _deviceKey;
    bool _forceChoice;
    bool _running;

    public LoginFlow(BoardClient client, int gameId, string bootstrapUrl = "https://api.digitoy.co", string fallbackHost = "node0.digitoy.co")
    {
        Client = client;
        GameId = gameId;
        BootstrapUrl = bootstrapUrl;
        FallbackHost = fallbackHost;
    }

    string AuthTypePrefKey => $"digiplay_auth_type_{GameId}";
    public string SavedAuthType => PlayerPrefs.GetString(AuthTypePrefKey, "");

    // 1) GameSettings yukle -> ForceUpdate / Maintenance / PrivacyChanged kapilarini denetle -> Form veya AutoLogin.
    public Task StartAsync(bool forceChoice = false, string deviceKey = null)
    {
        if (_running) return Task.CompletedTask;
        _forceChoice = forceChoice;
        _deviceKey = string.IsNullOrEmpty(deviceKey) ? GetOrCreateDeviceKey() : deviceKey;
        return RunPreLoginAsync();
    }

    public Task RetrySettingsAsync()
    {
        if (_running) return Task.CompletedTask;
        return RunPreLoginAsync();
    }

    public Task AcceptPrivacyAsync()
    {
        Settings.AcceptPrivacy();
        return ProceedAfterGatesAsync();
    }

    async Task RunPreLoginAsync()
    {
        _running = true;
        try
        {
            SetPhase(LoginPhase.LoadingSettings, 0.25f, "login.connecting");
            await Client.Directory.FetchAsync(GameId, BootstrapUrl);

            if (Settings.ShouldForceUpdate())
            {
                SetPhase(LoginPhase.ForceUpdate, 0.25f, "login.force_update.title");
                return;
            }
            if (Settings.Maintenance)
            {
                SetPhase(LoginPhase.Maintenance, 0.25f, "login.maintenance.title");
                return;
            }
            if (Settings.IsPrivacyChanged())
            {
                SetPhase(LoginPhase.PrivacyChanged, 0.25f, "login.privacy.title");
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"Pre-login settings check failed: {ex.Message}");
        }
        finally
        {
            _running = false;
        }
        await ProceedAfterGatesAsync();
    }

    Task ProceedAfterGatesAsync()
    {
        if (_forceChoice || string.IsNullOrEmpty(SavedAuthType))
        {
            SetPhase(LoginPhase.WaitingForChoice, 0f, "login.choose");
            return Task.CompletedTask;
        }
        return RunCoreAsync();
    }

    public Task LoginAsGuestAsync()
    {
        if (_running) return Task.CompletedTask;
        if (string.IsNullOrEmpty(_deviceKey))
            _deviceKey = GetOrCreateDeviceKey();
        PlayerPrefs.SetString(AuthTypePrefKey, "guest");
        PlayerPrefs.Save();
        return RunCoreAsync();
    }

    public Task RetryAsync()
    {
        if (_running) return Task.CompletedTask;
        return RunCoreAsync();
    }

    public void RequestSwitchToTarget()
    {
        if (Phase != LoginPhase.AccountConflict || ConflictTarget == null) return;
        SetPhase(LoginPhase.AccountConflictConfirm, 0f, "login.conflict.confirm.title");
    }

    public void BackToConflictChoice()
    {
        if (Phase != LoginPhase.AccountConflictConfirm) return;
        SetPhase(LoginPhase.AccountConflict, 0f, "login.conflict");
    }

    public Task CancelConflictAsync()
    {
        // Unity Kural #1: conflict diyaloğundan her cikis bir login ile biter (KeepCurrent).
        long curId = ConflictCurrent?.PlayerId ?? 0;
        return ResolveConflictAsync(curId);
    }

    public Task ResolveConflictAsync(long keepPlayerId)
    {
        if (_running) return Task.CompletedTask;
        Log.Info("login", $"Resolving account conflict: keepPlayerId={keepPlayerId}");
        ConflictCurrent = null;
        ConflictTarget = null;
        return RunCoreAsync(keepPlayerId);
    }

    public Task CancelDeletionAsync()
    {
        if (_running) return Task.CompletedTask;
        Log.Info("login", "Account deletion cancelled -> proceeding to Ready");
        SetPhase(LoginPhase.Ready, 1f, "login.ready");
        OnReady?.Invoke(Client.Player.HasActiveTable);
        return Task.CompletedTask;
    }

#if !DE_AOT
    // Dev Studio / QA icin: UI alanlarini kopyalamadan dogrudan gercek LoginFlow durumunu surer.
    public void ForcePhase(LoginPhase phase, string statusKey = null, float progress = 0f)
    {
        _running = false;
        Phase = phase;
        Progress = Math.Clamp(progress, 0f, 1f);
        if (phase == LoginPhase.Banned && Ban == null)
            Ban = new BanInfo { ExpiresAt = DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds() };
        if ((phase == LoginPhase.AccountConflict || phase == LoginPhase.AccountConflictConfirm) && ConflictCurrent == null)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ConflictCurrent = new AccountSummary { PlayerId = 1351190, Nick = "Guest_1351", CurrencyAmount = 2500, LastPlayedAt = nowMs };
            ConflictTarget = new AccountSummary { PlayerId = 998120, Nick = "ProPlayer", FacebookId = 1029384756, CurrencyAmount = 48000, LastPlayedAt = nowMs - 86400000L * 2 };
        }
        StatusKey = statusKey ?? phase switch
        {
            LoginPhase.LoadingSettings => "login.connecting",
            LoginPhase.ForceUpdate => "login.force_update.title",
            LoginPhase.Maintenance => "login.maintenance.title",
            LoginPhase.PrivacyChanged => "login.privacy.title",
            LoginPhase.WaitingForChoice => "login.choose",
            LoginPhase.Connecting => "login.connecting",
            LoginPhase.Authenticating => "login.authenticating",
            LoginPhase.LoadingSession => "login.loading",
            LoginPhase.DeletionPending => "login.deletion.title",
            LoginPhase.Ready => "login.ready",
            LoginPhase.Failed => "login.error_connect",
            LoginPhase.Banned => "login.banned",
            LoginPhase.AccountConflict => "login.conflict",
            _ => "login.connecting"
        };
    }
#endif

    async Task RunCoreAsync(long keepPlayerId = 0)
    {
        _running = true;
        LastError = null;
        Ban = null;
        ConflictCurrent = null;
        ConflictTarget = null;

        try
        {
            SetPhase(LoginPhase.Connecting, 0.2f, "login.connecting");
            await Client.Directory.FetchAsync(GameId, BootstrapUrl);

            SetPhase(LoginPhase.Authenticating, 0.5f, "login.authenticating");
            var res = await Client.ConnectAutoAsync(GameId, _deviceKey, BootstrapUrl, FallbackHost, keepPlayerId);

            if (res == null)
            {
                SetPhase(LoginPhase.Failed, 0f, "login.error_connect");
                return;
            }
            if (!res.Ok)
            {
                LastError = res.Error;
                if (res.Error == ErrorCode.Banned)
                {
                    Ban = res.Ban;
                    SetPhase(LoginPhase.Banned, 0f, "login.banned");
                }
                else if (res.Error == ErrorCode.AccountConflict)
                {
                    ConflictCurrent = res.Current;
                    ConflictTarget = res.Target;
                    SetPhase(LoginPhase.AccountConflict, 0f, "login.conflict");
                }
                else
                {
                    SetPhase(LoginPhase.Failed, 0f, "login.error_auth");
                }
                return;
            }

            SetPhase(LoginPhase.LoadingSession, 0.85f, "login.loading");
            if (Client.Player.State == null)
                await Client.Player.LoadAsync();
            if (Client.Config.Definitions == null)
                await Client.Config.LoadAsync();

            SetPhase(LoginPhase.Ready, 1f, "login.ready");
            OnReady?.Invoke(Client.Player.HasActiveTable);
        }
        catch (Exception ex)
        {
            Log.Error("login", $"{ex.GetType().Name}: {ex.Message}");
            SetPhase(LoginPhase.Failed, 0f, "login.error_connect");
        }
        finally
        {
            _running = false;
        }
    }

    void SetPhase(LoginPhase phase, float progress, string statusKey)
    {
        Phase = phase;
        Progress = progress;
        StatusKey = statusKey;
    }

    static string GetOrCreateDeviceKey()
    {
        const string pref = "digiplay_device_key";
        string dk = PlayerPrefs.GetString(pref, "");
        if (string.IsNullOrEmpty(dk))
        {
            dk = "dp-" + Guid.NewGuid().ToString("N");
            PlayerPrefs.SetString(pref, dk);
            PlayerPrefs.Save();
        }
        return dk;
    }
}
