using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Digiplay;
using M;

namespace Digiplay.Board;

// Native Net.cs WebSocket + Digitoy.Common M.Codec(isClient: true) transport katmani.
// BestWebSockets / 3. parti bagimlilik YOK; AOT ve Desktop'ta birebir ayni native de_net kodu.
public sealed class WsClient : IDisposable
{
    public const float HeartbeatIntervalSec = 25f;

    readonly Codec _codec = new(isClient: true);
    readonly Dictionary<long, TaskCompletionSource<object>> _pending = new();

    WebSocket _ws;
    long _nextReqId;
    float _idleSendSec;
    bool _isOpen;
    string _url = "";

    public bool IsConnected => _isOpen && _ws != null && _ws.State == WebSocketState.Open;
    public string ConnectedUrl => IsConnected ? _url : "";

    public event Action<object> OnEvent;
    public event Action<CloseReason> OnDisconnected;

    // Sunucu wire formati (BestWebSocketClient ile bit-duzeyinde ayni):
    // [requestId (long)][endpoint (long)][payload (ICodecModel/object)]
    public byte[] EncodeRequest(long requestId, int endpoint, object request)
    {
        _codec.BeginEncoding();
        _codec.Encode(requestId);
        _codec.Encode((long)endpoint);
        _codec.EncodeObject(request);
        var seg = _codec.GetBuffer();
        var copy = new byte[seg.Count];
        Buffer.BlockCopy(seg.Array, seg.Offset, copy, 0, seg.Count);
        return copy;
    }

    // Gelen paket: [requestId (optional number)][payload (object)]
    public bool DecodePacket(byte[] data, int offset, int count, out long? requestId, out object payload)
    {
        requestId = null;
        payload = null;
        if (data == null || count <= 0)
            return false;
        _codec.BeginDecoding(data, count, offset);
        requestId = _codec.TryDecodeNumber();
        payload = _codec.DecodeObject();
        return true;
    }

    public async Task<bool> ConnectAsync(string url, int timeoutMs = 10000)
    {
        Disconnect(CloseReason.Normal);
        _url = url ?? "";
        try
        {
            var ws = await WebSocket.ConnectAsync(_url);
            if (ws == null || ws.State != WebSocketState.Open)
                return false;
            _ws = ws;
            _isOpen = true;
            _idleSendSec = 0f;
            ws.OnMessage = msg =>
            {
                if (!ReferenceEquals(_ws, ws)) return;
                HandleIncoming(msg.ToArray());
            };
            ws.OnClose = (code, reason) =>
            {
                if (!ReferenceEquals(_ws, ws)) return;
                bool wasOpen = _isOpen;
                _isOpen = false;
                FailAllPending("disconnected");
                if (wasOpen)
                    OnDisconnected?.Invoke(MapCloseCode(code));
            };
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("net", "WsClient.ConnectAsync failed: " + ex.Message);
            return false;
        }
    }

    public Task<TResponse> SendRequestAsync<TResponse>(int endpoint, object request = null) where TResponse : class
    {
        if (!IsConnected)
            return Task.FromResult<TResponse>(null);

        long reqId = ++_nextReqId;
        var tcs = new TaskCompletionSource<object>();
        _pending[reqId] = tcs;

        try
        {
            byte[] bytes = EncodeRequest(reqId, endpoint, request);
            _ws.Send(bytes);
            _idleSendSec = 0f;
        }
        catch (Exception ex)
        {
            _pending.Remove(reqId);
            Log.Error("net", $"SendRequestAsync({endpoint}) failed: {ex.Message}");
            return Task.FromResult<TResponse>(null);
        }

        return AwaitTyped<TResponse>(tcs.Task);
    }

    static async Task<TResponse> AwaitTyped<TResponse>(Task<object> task) where TResponse : class
    {
        var obj = await task;
        return obj as TResponse;
    }

    internal void HandleIncoming(byte[] bytes)
    {
        try
        {
            if (!DecodePacket(bytes, 0, bytes.Length, out long? reqId, out object payload))
                return;
            if (reqId.HasValue && reqId.Value > 0 && _pending.TryGetValue(reqId.Value, out var tcs))
            {
                _pending.Remove(reqId.Value);
                tcs.TrySetResult(payload);
                return;
            }
            if (payload != null)
                OnEvent?.Invoke(payload);
        }
        catch (Exception ex)
        {
            Log.Error("net", "WsClient decode error: " + ex.Message);
        }
    }

    // Frame basinda cagirilir: 25 sn boyunca gonderim olmadiysa Endpoint.Ping yollar.
    public void Tick(float dt)
    {
        if (!IsConnected || dt <= 0f)
            return;
        _idleSendSec += dt;
        if (_idleSendSec >= HeartbeatIntervalSec)
        {
            _idleSendSec = 0f;
            _ = SendRequestAsync<object>(Endpoint.Ping, null);
        }
    }

    public void Disconnect(CloseReason reason = CloseReason.Normal)
    {
        var ws = _ws;
        _ws = null;
        _isOpen = false;
        FailAllPending("disconnect");
        if (ws != null)
        {
            try { _ = ws.CloseAsync(1000, reason.ToString()); } catch { }
            try { ws.Dispose(); } catch { }
        }
    }

    void FailAllPending(string why)
    {
        if (_pending.Count == 0) return;
        foreach (var kv in _pending)
            kv.Value.TrySetResult(null);
        _pending.Clear();
    }

    static CloseReason MapCloseCode(int code) => code switch
    {
        1000 => CloseReason.Normal,
        _ => CloseReason.Aborted
    };

    public void Dispose() => Disconnect(CloseReason.Normal);
}
