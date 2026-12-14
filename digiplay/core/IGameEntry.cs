namespace Digiplay;

// Oyun DLL'inin giris sozlesmesi (DevHost ALC hot-reload + Release player ortak giris noktasi).
public interface IGameEntry
{
    void Start(Stage stage, AssetDatabase assets);
}
