using System;
using Digiplay;
using M;

namespace Digiplay.Board;

// Tum Digitoy oyunlari icin ortak, dinamik overlay/dialog yoneticisi (0 bosta node).
// Diyaloglar ihtiyac aninda Stage.Root'a mount edilir, kapaninca Destroy() edilir.
// Varsayilan UI digiplay/board/ui/*.html'den gelir; isteyen oyun Register* ile override edebilir.
public static class Dialogs
{
    static Stage _stage;
    static Func<PromptDialogBase> _promptFactory;
    static Func<AccountConflictDialogBase> _conflictFactory;
    static Func<ToastBannerBase> _toastFactory;

    static Node _activeModal;
    static ToastBannerBase _activeToast;

    public static void Bind(Stage stage)
    {
        _stage = stage;
        _activeModal = null;
        _activeToast = null;
    }

    public static void RegisterPrompt(Func<PromptDialogBase> factory) => _promptFactory = factory;
    public static void RegisterConflict(Func<AccountConflictDialogBase> factory) => _conflictFactory = factory;
    public static void RegisterToast(Func<ToastBannerBase> factory) => _toastFactory = factory;

    public static void CloseModal()
    {
        if (_activeModal != null && !_activeModal.IsDestroyed)
            _activeModal.Destroy();
        _activeModal = null;
    }

    public static PromptDialogBase ShowPrompt(
        string title,
        string body,
        string primaryText,
        string secondaryText = null,
        Action onPrimary = null,
        Action onSecondary = null,
        bool closeOnPrimary = true,
        bool closeOnSecondary = true)
    {
        if (_stage == null || _promptFactory == null)
        {
            Log.Warn("dialogs", "ShowPrompt skipped: Dialogs.Bind / BoardDialogs.Register missing");
            return null;
        }
        CloseModal();
        var dlg = _promptFactory();
        dlg.Configure(title, body, primaryText, secondaryText, onPrimary, onSecondary, closeOnPrimary, closeOnSecondary);
        _activeModal = dlg;
        _stage.Root.AddChild(dlg);
        return dlg;
    }

    public static AccountConflictDialogBase ShowConflict(
        AccountSummary current,
        AccountSummary target,
        Action onKeepCurrent,
        Action onSelectTarget,
        Action onCancel)
    {
        if (_stage == null || _conflictFactory == null)
        {
            Log.Warn("dialogs", "ShowConflict skipped: Dialogs.Bind / BoardDialogs.Register missing");
            return null;
        }
        CloseModal();
        var dlg = _conflictFactory();
        dlg.Configure(current, target, onKeepCurrent, onSelectTarget, onCancel);
        _activeModal = dlg;
        _stage.Root.AddChild(dlg);
        return dlg;
    }

    public static ToastBannerBase ShowToast(string message, float holdSeconds = 4f)
    {
        if (_stage == null || _toastFactory == null || string.IsNullOrEmpty(message))
            return null;
        if (_activeToast != null && !_activeToast.IsDestroyed)
            _activeToast.Destroy();
        var toast = _toastFactory();
        toast.Show(message, holdSeconds);
        _activeToast = toast;
        _stage.Root.AddChild(toast);
        return toast;
    }

    internal static void NotifyClosed(Node modal)
    {
        if (ReferenceEquals(_activeModal, modal))
            _activeModal = null;
        if (ReferenceEquals(_activeToast, modal))
            _activeToast = null;
    }
}
