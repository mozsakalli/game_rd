using System;
using System.Text;

namespace Digiplay;

// DOBJ (baked asset) baslik okuyucu. Tam alan okuyucu Adim 4'te baglanacak.
public static class ObjectBinary
{
    public const int Magic = 0x4A424F44; // "DOBJ"
    public const int Version = 1;

    public static Func<byte[], object, AssetDatabase, bool> IntoReader;

    public static bool IsBaked(byte[] data)
        => data != null && data.Length >= 8 && I32(data, 0) == Magic;

    public static string TypeNameOf(byte[] data)
    {
        if (!IsBaked(data) || data.Length < 12)
            return null;
        int pos = 8;
        int nStr = I32(data, pos);
        pos += 4;
        if (nStr < 0 || nStr > 65536)
            return null;
        var strs = new string[nStr];
        for (int i = 0; i < nStr; i++)
        {
            if (pos + 2 > data.Length)
                return null;
            int len = data[pos] | (data[pos + 1] << 8);
            pos += 2;
            if (pos + len > data.Length)
                return null;
            strs[i] = len > 0 ? Encoding.UTF8.GetString(data, pos, len) : "";
            pos += len;
        }
        if (pos + 4 > data.Length)
            return null;
        int ti = I32(data, pos);
        return ti >= 0 && ti < nStr ? strs[ti] : null;
    }

    public static void ReadInto(byte[] data, object into, AssetDatabase assets = null)
        => IntoReader?.Invoke(data, into, assets);

    static int I32(byte[] b, int p)
        => b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24);
}
