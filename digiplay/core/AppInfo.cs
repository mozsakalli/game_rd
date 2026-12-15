using System;

namespace Digiplay;

// Platforma gore generic uygulama kimligi ve surum bilgisi (AOT-uyumlu, 0 alloc).
// Oncelik sirasi:
//   1. Dev Studio'da (#if !DE_AOT) AppInfo.VersionOverride (ForceUpdate testi icin)
//   2. Native platform host (iOS Info.plist CFBundleShortVersionString, Android PackageInfo.versionName)
//   3. Tek kaynak proje manifesti (digiplay.json -> game.pak meta / Studio HotReloadHost)
public static class AppInfo
{
    static string _name = "Digiplay";
    static int _gameId;
    static string _version = "1.0.0";
    static string _buildNumber = "1";
    static string _bundleId = "";

    // Platform host (iOS/Android/Desktop) kendi bundle surum okuyucusunu buraya baglar.
    public static Func<string> NativeVersionProvider;
    public static Func<string> NativeBuildProvider;

    public static string Name => _name;
    public static int GameId => _gameId;
    public static string BundleId => _bundleId;

#if !DE_AOT
    // Dev Studio'da eski surum taklidi (orn. "1.0.0") ile gercek ForceUpdate akisini test etmek icin.
    public static string VersionOverride { get; set; }
#endif

    public static string Version
    {
        get
        {
#if !DE_AOT
            if (!string.IsNullOrEmpty(VersionOverride))
                return VersionOverride;
#endif
            string native = NativeVersionProvider?.Invoke();
            return !string.IsNullOrEmpty(native) ? native : _version;
        }
    }

    public static string BuildNumber
    {
        get
        {
            string native = NativeBuildProvider?.Invoke();
            return !string.IsNullOrEmpty(native) ? native : _buildNumber;
        }
    }

    public static void Set(string name, string version, string buildNumber = null, string bundleId = null, int gameId = 0)
    {
        if (!string.IsNullOrEmpty(name)) _name = name;
        if (!string.IsNullOrEmpty(version)) _version = version;
        if (!string.IsNullOrEmpty(buildNumber)) _buildNumber = buildNumber;
        if (bundleId != null) _bundleId = bundleId;
        if (gameId > 0) _gameId = gameId;
    }
}
