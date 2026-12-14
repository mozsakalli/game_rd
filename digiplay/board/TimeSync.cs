using System;
using M;

namespace Digiplay.Board;

// Sunucu-istemci saat senkronizasyonu (client saat hilesini onler; InventoryItem.GetCurrentTimeCallback'i besler).
public sealed class TimeSync
{
    long _offset;
    bool _synced;

    public bool IsSynced => _synced;
    public long Offset => _offset;

    public long Now
    {
        get
        {
            long clientNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return _synced ? clientNow + _offset : clientNow;
        }
    }

    public TimeSync()
    {
        InventoryItem.GetCurrentTimeCallback = () => Now;
    }

    public void Sync(long serverUnixSeconds)
    {
        long clientNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long nextOffset = serverUnixSeconds - clientNow;
        if (!_synced || Math.Abs(nextOffset - _offset) > 5)
        {
            _offset = nextOffset;
            _synced = true;
        }
    }

    public void Reset()
    {
        _offset = 0;
        _synced = false;
    }

    public long GetRemainingSeconds(long targetUnixSeconds)
    {
        long rem = targetUnixSeconds - Now;
        return rem > 0 ? rem : 0;
    }
}
