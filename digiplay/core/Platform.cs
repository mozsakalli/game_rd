using System;

namespace Digiplay;

public enum RuntimePlatform
{
    Unknown = 0,
    Windows = 1,
    MacOS = 2,
    Linux = 3,
    IOS = 4,
    Android = 5,
    Web = 6
}

// AOT-uyumlu (NoStdLib, 0 FFI, 0 alloc) calisma zamani platform bilgisi.
// AOT release derlemelerinde AotIl.TargetDefines tarafindan sabitlenir;
// Studio'da (#if !DE_AOT) Platform.Override ile anlik iOS/Android/Web taklidi yapilabilir.
public static class Platform
{
    public static RuntimePlatform Native =>
#if DE_IOS
        RuntimePlatform.IOS;
#elif DE_ANDROID
        RuntimePlatform.Android;
#elif DE_WASM
        RuntimePlatform.Web;
#elif DE_MACOS
        RuntimePlatform.MacOS;
#elif DE_WINDOWS
        RuntimePlatform.Windows;
#else
        DetectHost();
#endif

#if !DE_AOT
    static RuntimePlatform DetectHost()
    {
        if (OperatingSystem.IsWindows()) return RuntimePlatform.Windows;
        if (OperatingSystem.IsMacOS()) return RuntimePlatform.MacOS;
        if (OperatingSystem.IsLinux()) return RuntimePlatform.Linux;
        if (OperatingSystem.IsIOS()) return RuntimePlatform.IOS;
        if (OperatingSystem.IsAndroid()) return RuntimePlatform.Android;
        if (OperatingSystem.IsBrowser()) return RuntimePlatform.Web;
        return RuntimePlatform.Unknown;
    }

    // Dev Studio platform taklidi (null = gercek Native platform).
    public static RuntimePlatform? Override { get; set; }
    public static RuntimePlatform Current => Override ?? Native;
#else
    static RuntimePlatform DetectHost() => RuntimePlatform.Unknown;
    public static RuntimePlatform Current => Native;
#endif

    public static bool IsIOS => Current == RuntimePlatform.IOS;
    public static bool IsAndroid => Current == RuntimePlatform.Android;
    public static bool IsMobile => IsIOS || IsAndroid;
    public static bool IsWeb => Current == RuntimePlatform.Web;
    public static bool IsDesktop => Current is RuntimePlatform.Windows or RuntimePlatform.MacOS or RuntimePlatform.Linux;
}
