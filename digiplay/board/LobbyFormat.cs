using System;
using System.Globalization;

namespace Digiplay.Board;

// Tum oyunlarda ortak sayi/bakiye/sure bicimleyicileri (AOT-uyumlu).
public static class LobbyFormat
{
    public static string ShortNumber(long v)
    {
        long abs = v < 0 ? -v : v;
        string sign = v < 0 ? "-" : "";
        if (abs >= 1_000_000_000L)
            return sign + (abs / 1_000_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "B";
        if (abs >= 1_000_000L)
            return sign + (abs / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M";
        if (abs >= 10_000L)
            return sign + (abs / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
        return v.ToString("N0", CultureInfo.InvariantCulture);
    }

    public static string Countdown(int totalSeconds)
    {
        if (totalSeconds <= 0) return "00:00";
        int h = totalSeconds / 3600;
        int m = (totalSeconds % 3600) / 60;
        int s = totalSeconds % 60;
        return h > 0 ? $"{h:D2}:{m:D2}:{s:D2}" : $"{m:D2}:{s:D2}";
    }
}
