using System;
using Digiplay;

namespace Digiplay.Board;

// Tum Digitoy board oyunlari (Gin Rummy, Okey, 101, Batak, Poker...) icin ortak Login ekran tabani.
// Oyun yalniz kendi LoginScreen.html + .css gorunumunu yazar; tum akis, ortak diyaloglar (Dialogs.*),
// toast, platform/surum ve Web Studio [DevAction] mantigi buradan miras alinir.
public abstract class LoginScreenBase : UiView
{
    public readonly BoardClient Client;
    public readonly LoginFlow Flow;

    public string StatusText = "";
    public string VersionText => $"Version {AppInfo.Version}";
    public bool ShowForm;
    public bool ShowProgress;
    public bool ShowAppleLogin => Platform.IsIOS;

    protected virtual int GameId => AppInfo.GameId;
    protected virtual bool ForceChoiceInDev => true;
    protected virtual Box BarFillBox => null;
    protected virtual float BarMinWidth => 36f;
    protected virtual float BarMaxWidth => 372f;

    float _visualProgress;
    string _lastErrorKey;
    LoginPhase _shownModalPhase = LoginPhase.Idle;
    int _shownModalLocVer = -1;
    bool _handedOff;

    protected LoginScreenBase(BoardClient client = null)
    {
        Client = client ?? new BoardClient();
        Flow = new LoginFlow(Client, GameId);
    }

    public override void OnReady()
    {
        base.OnReady();
        Flow.OnReady += HandleLoginReady;
        bool forceChoice =
#if !DE_AOT
            ForceChoiceInDev;
#else
            false;
#endif
        _ = Flow.StartAsync(forceChoice: forceChoice);
    }

    void HandleLoginReady(bool resumeTable)
    {
        if (Stage == null) return;
        _handedOff = true;
        Dialogs.CloseModal();
        Log.Info("login", $"LoginFlow READY (playerId={Client.Player.PlayerId}, resumeTable={resumeTable})");
        OnLoginComplete(resumeTable);
    }

    protected abstract void OnLoginComplete(bool resumeTable);

    protected virtual void OnOpenStore()
        => Log.Info("login", $"ForceUpdate accepted -> Open Store (bundle={AppInfo.BundleId}, platform={Platform.Current})");

    public override void OnUpdate(float dt)
    {
        Client?.Tick(dt);
        if (Flow != null)
        {
            StatusText = Localize.Get(Flow.StatusKey);
            ShowForm = Flow.ShowForm;
            ShowProgress = Flow.ShowProgress;

            if (Flow.CanRetry)
            {
                if (_lastErrorKey != Flow.StatusKey)
                {
                    _lastErrorKey = Flow.StatusKey;
                    Dialogs.ShowToast(StatusText);
                }
            }
            else
            {
                _lastErrorKey = null;
            }

            float target = Flow.Progress;
            _visualProgress += (target - _visualProgress) * Math.Min(1f, dt * 8f);
            var bar = BarFillBox;
            if (bar != null)
                bar.Width = BarMinWidth + (BarMaxWidth - BarMinWidth) * Math.Clamp(_visualProgress, 0f, 1f);

            SyncBlockingModal();
        }
        base.OnUpdate(dt);
    }

    void SyncBlockingModal()
    {
        if (!Flow.HasBlockingModal)
        {
            if (_shownModalPhase != LoginPhase.Idle)
            {
                _shownModalPhase = LoginPhase.Idle;
                Dialogs.CloseModal();
            }
            return;
        }
        if (_shownModalPhase == Flow.Phase && _shownModalLocVer == Localize.Version)
            return;
        _shownModalPhase = Flow.Phase;
        _shownModalLocVer = Localize.Version;

        switch (Flow.Phase)
        {
            case LoginPhase.ForceUpdate:
                Dialogs.ShowPrompt(
                    Localize.Get("login.force_update.title"),
                    Localize.Get("login.force_update.body"),
                    Localize.Get("login.force_update.btn"),
                    onPrimary: OnOpenStore,
                    closeOnPrimary: false);
                break;
            case LoginPhase.Maintenance:
                Dialogs.ShowPrompt(
                    Localize.Get("login.maintenance.title"),
                    Localize.Get("login.maintenance.body"),
                    Localize.Get("login.retry"),
                    onPrimary: () => _ = Flow.RetrySettingsAsync());
                break;
            case LoginPhase.PrivacyChanged:
                Dialogs.ShowPrompt(
                    Localize.Get("login.privacy.title"),
                    Localize.Get("login.privacy.body"),
                    Localize.Get("login.privacy.accept"),
                    Localize.Get("login.privacy.cancel"),
                    onPrimary: () => _ = Flow.AcceptPrivacyAsync(),
                    onSecondary: () => Log.Info("login", "Privacy update cancelled"),
                    closeOnSecondary: false);
                break;
            case LoginPhase.Banned:
                string banBody = Flow.Ban?.ExpiresAt is long exp
                    ? $"{Localize.Get("login.banned")} ({DateTimeOffset.FromUnixTimeMilliseconds(exp).UtcDateTime:yyyy-MM-dd HH:mm} UTC)"
                    : Localize.Get("login.banned");
                Dialogs.ShowPrompt(
                    Localize.Get("login.banned.title"),
                    banBody,
                    Localize.Get("login.ok"),
                    onPrimary: () => Log.Info("login", "Banned acknowledged"),
                    closeOnPrimary: false);
                break;
            case LoginPhase.DeletionPending:
                Dialogs.ShowPrompt(
                    Localize.Get("login.deletion.title"),
                    Localize.Get("login.deletion.body"),
                    Localize.Get("login.deletion.continue"),
                    Localize.Get("login.privacy.cancel"),
                    onPrimary: () => _ = Flow.CancelDeletionAsync(),
                    onSecondary: () => Log.Info("login", "Account deletion cancel declined"),
                    closeOnSecondary: false);
                break;
            case LoginPhase.AccountConflict:
                Dialogs.ShowConflict(
                    Flow.ConflictCurrent,
                    Flow.ConflictTarget,
                    onKeepCurrent: () => _ = Flow.ResolveConflictAsync(Flow.ConflictCurrent?.PlayerId ?? 0),
                    onSelectTarget: () => Flow.RequestSwitchToTarget(),
                    onCancel: () => _ = Flow.CancelConflictAsync());
                break;
            case LoginPhase.AccountConflictConfirm:
                Dialogs.ShowPrompt(
                    Localize.Get("login.conflict.confirm.title"),
                    Localize.Get("login.conflict.confirm.body"),
                    Localize.Get("login.conflict.confirm.btn"),
                    Localize.Get("login.privacy.cancel"),
                    onPrimary: () => _ = Flow.ResolveConflictAsync(Flow.ConflictTarget?.PlayerId ?? 0),
                    onSecondary: () => Flow.BackToConflictChoice());
                break;
        }
    }

    public override void OnExit()
    {
        Flow.OnReady -= HandleLoginReady;
        Dialogs.CloseModal();
        if (!_handedOff)
            Client?.Dispose();
        base.OnExit();
    }

    // HTML onclick handler'lari (alt sinif isterse override edebilir)
    protected virtual void OnGuest() => _ = Flow?.LoginAsGuestAsync();

    protected virtual void OnFacebook()
    {
        Log.Info("login", "Facebook button tapped (falling back to guest auth for now)");
        _ = Flow?.LoginAsGuestAsync();
    }

    protected virtual void OnApple()
    {
        Log.Info("login", "Apple button tapped (falling back to guest auth for now)");
        _ = Flow?.LoginAsGuestAsync();
    }

#if !DE_AOT
    [DevAction("Choice")]           void DevChoice()    => Flow.ForcePhase(LoginPhase.WaitingForChoice);
    [DevAction("Connecting 35%")]   void DevConnect()   => Flow.ForcePhase(LoginPhase.Connecting, null, 0.35f);
    [DevAction("Loading 80%")]      void DevLoading()   => Flow.ForcePhase(LoginPhase.LoadingSession, null, 0.80f);
    [DevAction("Error: Network")]   void DevErrorNet()  { _lastErrorKey = null; Flow.ForcePhase(LoginPhase.Failed, "login.error_connect"); }
    [DevAction("Error: Auth")]      void DevErrorAuth() { _lastErrorKey = null; Flow.ForcePhase(LoginPhase.Failed, "login.error_auth"); }
    [DevAction("Force Update")]     void DevForceUpd()  { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.ForceUpdate); }
    [DevAction("Maintenance")]      void DevMaint()     { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.Maintenance); }
    [DevAction("Privacy Update")]   void DevPrivacy()   { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.PrivacyChanged); }
    [DevAction("Banned")]           void DevBanned()    { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.Banned); }
    [DevAction("Account Conflict")] void DevConflict()  { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.AccountConflict); }
    [DevAction("Deletion Pending")] void DevDeletion()  { _shownModalPhase = LoginPhase.Idle; Flow.ForcePhase(LoginPhase.DeletionPending); }
    [DevAction("Skip to Lobby")]    void DevSkipLobby()
    {
        Client.Player.ApplyDevSnapshot(1351190, "DevPlayer", 48_500, 120, level: 12, xp: 640, avatarId: 2);
        HandleLoginReady(false);
    }
#endif
}
