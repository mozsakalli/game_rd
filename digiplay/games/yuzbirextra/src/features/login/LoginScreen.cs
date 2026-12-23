using Digiplay;
using Digiplay.Board;

namespace YuzbirExtra.UI;

// 101 Okey Extra Login ekrani: tum akis, ortak diyaloglar, toast ve DevAction'lar LoginScreenBase'ten gelir.
[UiTemplate("./LoginScreen.html")]
public partial class LoginScreen : LoginScreenBase
{
    protected override Box BarFillBox => BarFill;
    protected override float BarMinWidth => 36f;
    protected override float BarMaxWidth => 352f;

    public LoginScreen(BoardClient client = null) : base(client) { }

    protected override void OnLoginComplete(bool resumeTable)
        => Stage?.Goto(new YuzbirLobbyScene(Client));
}
