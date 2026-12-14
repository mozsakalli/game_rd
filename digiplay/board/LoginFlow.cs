using System;
using System.Threading.Tasks;
using Digiplay;
using M;

namespace Digiplay.Board;

public enum LoginPhase
{
    Idle,
    WaitingForChoice,
    Connecting,
    Authenticating,
    LoadingSession,
    Ready,
    Failed,
    Banned,
    AccountConflict
}

// Tum board oyunlari icin ortak, UI'siz, reusable login akisi.
// Her oyun kendi HTML/CSS LoginScreen'ini bu state makinesine baglar.
public sealed class LoginFlow
{
    public readonly BoardClient Client;
    public readonly int GameId;
    public readonly string BootstrapUrl;
    public readonly string FallbackHost;

    public LoginPhase Phase { get; private set; } = LoginPhase.Idle;
    public float Progress { get; private set; }
    public string StatusKey { get; private set; } = "login.connecting";
    public ErrorCode? LastError { get; private set; }
    public BanInfo Ban { get; private set; }
    public AccountSummary ConflictCurrent { get; private set; }
    public AccountSummary ConflictTarget { get; private set; }

    public bool IsBusy => Phase is LoginPhase.Connecting or LoginPhase.Authenticating or LoginPhase.LoadingSession;
    public bool CanRetry => Phase == LoginPhase.Failed;
    public bool ShowForm => Phase == LoginPhase.WaitingForChoice || Phase == LoginPhase.Failed;
    public bool ShowProgress => IsBusy || Phase == LoginPhase.Ready;

    // resumeTable = true ise oyuncu bir masada kalmis (Player.CurrentTableId > 0) -> dogrudan masaya don.
    public event Action<bool> OnReady;

    string _deviceKey;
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

    // forceChoice=true veya kayitli oturum yoksa LoginForm gosterir; varsa otomatik baglanir.
    public Task StartAsync(bool forceChoice = false, string deviceKey = null)
    {
        if (_running) return Task.CompletedTask;
        _deviceKey = string.IsNullOrEmpty(deviceKey) ? GetOrCreateDeviceKey() : deviceKey;
        if (forceChoice || string.IsNullOrEmpty(SavedAuthType))
        {
            Phase = LoginPhase.WaitingForChoice;
            Progress = 0f;
            StatusKey = "login.choose";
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

    async Task RunCoreAsync()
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
            var res = await Client.ConnectAutoAsync(GameId, _deviceKey, BootstrapUrl, FallbackHost);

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
