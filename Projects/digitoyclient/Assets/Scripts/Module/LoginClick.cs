using DigitoyEngine;

namespace Digitoy;

// GECICI: buton GO'suna takilir, tiklaninca en yakin ConnectionModule.Connect(Provider). Button/Call tasarimi
// kararlasinca silinecek (motorda tik→modul bagi yok).
[AddComponentMenu("Login/Login Click (temp)")]
public class LoginClick : Component
{
    public string Provider = "guest";

    protected override void OnPointerClick(PointerEvent e)
    {
        if (BindingSystem.FindContext(transform) is ConnectionModule m)
            m.Connect(Provider);
        else
            Debug.LogWarning("[login] ConnectionModule yok (ebeveyn zinciri)");
    }
}
