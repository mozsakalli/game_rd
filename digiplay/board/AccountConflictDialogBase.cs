using System;
using System.Globalization;
using Digiplay;
using M;

namespace Digiplay.Board;

// Evrensel hesap cakisma diyalogu headless tabani (Login + Lobby Settings'te ortak).
public abstract class AccountConflictDialogBase : UiView
{
    public string CurrentBadge = "";
    public string CurrentNick = "";
    public string CurrentChips = "";
    public string CurrentMeta = "";

    public string TargetBadge = "";
    public string TargetNick = "";
    public string TargetChips = "";
    public string TargetMeta = "";

    AccountSummary _current;
    AccountSummary _target;
    Action _onKeepCurrent;
    Action _onSelectTarget;
    Action _onCancel;
    int _locVersion = -1;

    public void Configure(AccountSummary current, AccountSummary target, Action onKeepCurrent, Action onSelectTarget, Action onCancel)
    {
        _current = current;
        _target = target;
        _onKeepCurrent = onKeepCurrent;
        _onSelectTarget = onSelectTarget;
        _onCancel = onCancel;
        _locVersion = -1;
        RefreshLabels();
    }

    public override void OnUpdate(float dt)
    {
        if (_locVersion != Localize.Version)
            RefreshLabels();
        base.OnUpdate(dt);
    }

    void RefreshLabels()
    {
        _locVersion = Localize.Version;
        FillCard(_current, Localize.Get("login.conflict.current"), out CurrentBadge, out CurrentNick, out CurrentChips, out CurrentMeta);
        FillCard(_target, Localize.Get("login.conflict.target"), out TargetBadge, out TargetNick, out TargetChips, out TargetMeta);
    }

    static void FillCard(AccountSummary acc, string role, out string badge, out string nick, out string chips, out string meta)
    {
        if (acc == null)
        {
            badge = role; nick = "-"; chips = "0"; meta = "";
            return;
        }
        string provider = acc.FacebookId > 0 ? "Facebook" : !string.IsNullOrEmpty(acc.AppleId) ? "Apple" : "Guest";
        badge = $"{role} · {provider}";
        nick = !string.IsNullOrEmpty(acc.Nick) ? acc.Nick : $"Player #{acc.PlayerId}";
        chips = acc.CurrencyAmount.ToString("N0", CultureInfo.InvariantCulture);
        string played = acc.LastPlayedAt > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(acc.LastPlayedAt).UtcDateTime.ToString("yyyy-MM-dd")
            : "-";
        meta = $"ID #{acc.PlayerId}  ·  {played}";
    }

    protected virtual void OnKeepCurrent() { var cb = _onKeepCurrent; Close(); cb?.Invoke(); }
    protected virtual void OnSelectTarget() { var cb = _onSelectTarget; Close(); cb?.Invoke(); }
    protected virtual void OnCancel() { var cb = _onCancel; Close(); cb?.Invoke(); }

    public void Close()
    {
        Dialogs.NotifyClosed(this);
        if (!IsDestroyed) Destroy();
    }
}
