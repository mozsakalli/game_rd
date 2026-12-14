using System;

namespace Digiplay;

public enum LogLevel { Debug = 0, Info = 1, Warn = 2, Error = 3, Fault = 4 }

public readonly struct LogEntry
{
    public readonly long TimestampMs;
    public readonly LogLevel Level;
    public readonly string Tag;
    public readonly string Message;
    public readonly string Context;

    public LogEntry(long ts, LogLevel level, string tag, string message, string context)
    {
        TimestampMs = ts;
        Level = level;
        Tag = tag;
        Message = message;
        Context = context;
    }

    public override string ToString()
        => string.IsNullOrEmpty(Context)
            ? $"[{Level}] [{Tag}] {Message}"
            : $"[{Level}] [{Tag}] ({Context}) {Message}";
}

// Sabit kapasiteli, hot-path alloc'suz yapisal logger.
public static class Log
{
    const int Capacity = 512;
    static readonly LogEntry[] _ring = new LogEntry[Capacity];
    static int _head;
    static int _count;

    public static bool EchoToConsole = true;
    public static Action<LogEntry> OnEntry;

    public static int Count => _count;

    public static void Write(LogLevel level, string tag, string message, string context = null)
    {
        var entry = new LogEntry((long)(Time.time * 1000f), level, tag ?? "core", message ?? "", context);
        _ring[_head] = entry;
        _head = (_head + 1) % Capacity;
        if (_count < Capacity)
            _count++;

        if (EchoToConsole)
        {
            if (level >= LogLevel.Error)
                Console.Error.WriteLine(entry.ToString());
            else
                Console.WriteLine(entry.ToString());
        }
        OnEntry?.Invoke(entry);
    }

    public static void Info(string tag, string msg, string ctx = null) => Write(LogLevel.Info, tag, msg, ctx);
    public static void Warn(string tag, string msg, string ctx = null) => Write(LogLevel.Warn, tag, msg, ctx);
    public static void Error(string tag, string msg, string ctx = null) => Write(LogLevel.Error, tag, msg, ctx);
    public static void Fault(string tag, string msg, string ctx = null) => Write(LogLevel.Fault, tag, msg, ctx);

    public static int Tail(LogEntry[] dest, int maxCount)
    {
        if (dest == null || maxCount <= 0 || _count == 0)
            return 0;
        int n = Math.Min(Math.Min(maxCount, dest.Length), _count);
        int start = (_head - n + Capacity) % Capacity;
        for (int i = 0; i < n; i++)
            dest[i] = _ring[(start + i) % Capacity];
        return n;
    }

    public static void Clear()
    {
        _head = 0;
        _count = 0;
    }
}
