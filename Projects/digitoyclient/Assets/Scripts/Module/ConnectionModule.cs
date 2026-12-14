using DigitoyEngine;

namespace Digitoy;

// MODUL ORNEGI: BindingContext'ten turer; public property'leri alt agactaki "<alan>@bind: yol" baglari okur.
// Setter/event/Update YOK — Server degisir, gorunum sonraki Sync'te kendiliginden guncellenir.
// Login sahnesi: BUTTONS "Active@bind: ShowButtons", STATUS "Active@bind: IsBusy" + "Text@bind: Status",
// STATUS klibi "Label@bind: State" (enum adi = klip etiketi), ERROR "Active@bind: HasError" + "Text@bind: Error".
public class ConnectionModule : BindingContext
{
    public Server.State State => Server.Current;
    public string Status => Server.Current.ToString();
    public bool IsConnected => Server.IsConnected;
    public bool IsBusy => Server.Current is Server.State.LoadingSettings or Server.State.Connecting or Server.State.Reconnecting;
    public bool ShowButtons => !IsBusy && !IsConnected;   // Stopped/Offline/Killed: giris butonlari
    public string Error => Server.LastError;
    public bool HasError => !string.IsNullOrEmpty(Server.LastError);

    // Giris: sunucuya baglan (gercek auth akisi Server icinde; buton turu simdilik yalniz log).
    public void Connect(string provider)
    {
        Debug.Log("[login] " + provider);
        Server.GameId = 7;
        Server.Start();
    }
}
