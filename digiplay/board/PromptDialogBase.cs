using System;
using Digiplay;

namespace Digiplay.Board;

// Evrensel onay/uyari diyalogu headless tabani (ForceUpdate, Maintenance, Privacy, Ban, Deletion, SwitchConfirm...).
public abstract class PromptDialogBase : UiView
{
    public string Title = "";
    public string Body = "";
    public string PrimaryText = "";
    public string SecondaryText = "";
    public bool ShowSecondary;

    Action _onPrimary;
    Action _onSecondary;
    bool _closeOnPrimary = true;
    bool _closeOnSecondary = true;

    public void Configure(
        string title,
        string body,
        string primaryText,
        string secondaryText,
        Action onPrimary,
        Action onSecondary,
        bool closeOnPrimary = true,
        bool closeOnSecondary = true)
    {
        Title = title ?? "";
        Body = body ?? "";
        PrimaryText = primaryText ?? "";
        SecondaryText = secondaryText ?? "";
        ShowSecondary = !string.IsNullOrEmpty(secondaryText);
        _onPrimary = onPrimary;
        _onSecondary = onSecondary;
        _closeOnPrimary = closeOnPrimary;
        _closeOnSecondary = closeOnSecondary;
    }

    protected virtual void OnPrimary()
    {
        var cb = _onPrimary;
        if (_closeOnPrimary) Close();
        cb?.Invoke();
    }

    protected virtual void OnSecondary()
    {
        var cb = _onSecondary;
        if (_closeOnSecondary) Close();
        cb?.Invoke();
    }

    public void Close()
    {
        Dialogs.NotifyClosed(this);
        if (!IsDestroyed) Destroy();
    }
}
