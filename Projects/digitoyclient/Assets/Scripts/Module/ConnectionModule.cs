using DigitoyEngine;

namespace Digitoy;

// MODUL ORNEGI: BindingContext'ten turer; public property'leri alt agactaki "<alan>@bind: yol" baglari okur.
// Sahnede: TextSprite "Text@bind: Status", Online ikonu "Active@bind: IsConnected", spinner "Active@bind: IsBusy".
// Setter/event/Update YOK — Server degisir, gorunum sonraki Sync'te kendiliginden guncellenir.
public class ConnectionModule : BindingContext
{
    public string Status => Server.Current.ToString();
    public bool IsConnected => Server.IsConnected;
    public bool IsBusy => !Server.IsConnected;   // donusturucu yok: ters property yaz
    public string Error => Server.LastError;
}
