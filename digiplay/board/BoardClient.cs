using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Digiplay;
using M;

namespace Digiplay.Board;

public enum ConnectionState
{
    Idle,
    Connecting,
    Healthy,
    Reconnecting,
    Dead,
    Killed
}

public enum LoginStep
{
    Auth,
    Loading,
    Ready
}

// Tum board oyunlari icin tek, static-singleton'siz sunucu istemcisi:
// - Native WsClient + M.Codec
// - Otomatik backoff reconnect (1s / 2s / 4s) + 25s heartbeat + TimeSync
// - Tipli RPC: RequestAsync<TRes>(endpoint, req)
// - Tipli Event: On<TEvent>(handler) + Node.Listen(...) (OnExit'te otomatik unsubscribe, FaultGuard korumali)
public sealed class BoardClient : IDisposable
{
    static readonly float[] BackoffSec = { 1f, 2f, 4f };

    readonly WsClient _ws = new();
    readonly Dictionary<Type, List<Action<object>>> _handlers = new();

    public readonly TimeSync Time = new();
    public readonly ServerDirectory Directory = new();
    public readonly PlayerStore Player;
    public readonly ConfigStore Config;
    public readonly TableStore Table;
    public readonly LobbyStore Lobby;

    public ConnectionState State { get; private set; } = ConnectionState.Idle;
    public bool IsConnected => _ws.IsConnected;
    public bool IsSessionReady { get; private set; }
    public string ConnectedUrl => _ws.ConnectedUrl;

    public event Action<bool> OnConnected;
    public event Action<CloseReason> OnDisconnected;
    public event Action<int, int> OnReconnecting;
    public event Action<LoginStep> OnLoginProgress;

    string _lastUrl;
    AuthRequest _lastAuth;
    int _reconnectAttempt;
    float _reconnectTimer;
    bool _reconnectingNow;

    public BoardClient()
    {
        Player = new PlayerStore(this);
        Config = new ConfigStore(this);
        Table = new TableStore(this);
        Lobby = new LobbyStore(this);
        _ws.OnEvent += DispatchEvent;
        _ws.OnDisconnected += HandleWsDisconnected;
    }

    // Settings'ten gateway cek -> WS baglan -> AuthLogin -> PlayerState + Config yukle.
    public async Task<AuthResult> ConnectAutoAsync(
        int gameId,
        string deviceKey,
        string bootstrapUrl = "https://api.digitoy.co",
        string fallbackHost = "node0.digitoy.co",
        long keepPlayerId = 0)
    {
        State = ConnectionState.Connecting;
        IsSessionReady = false;
        OnLoginProgress?.Invoke(LoginStep.Auth);

        await Directory.FetchAsync(gameId, bootstrapUrl);

        var auth = new AuthRequest
        {
            GameId = gameId,
            Params = new Dictionary<string, string>
            {
                [AuthRequestParams.DeviceKey] = deviceKey ?? "digiplay-dev",
                [AuthRequestParams.DeviceKeyMethod] = "digiplay",
                [AuthRequestParams.OS] = Platform.Current.ToString(),
                [AuthRequestParams.AppVersion] = AppInfo.Version,
                [AuthRequestParams.Platform] = Platform.IsMobile ? Platform.Current.ToString() : "Desktop"
            }
        };
        if (keepPlayerId > 0)
            auth.Params[AuthRequestParams.Keep] = keepPlayerId.ToString();

        AuthResult res = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            string wsUrl = Directory.CurrentWebSocketUrl(fallbackHost);
            Log.Info("board", $"Connecting to {wsUrl} (gameId={gameId})...");
            res = await ConnectAndLoginAsync(wsUrl, auth);
            if (res != null)
                break; // baglanti kuruldu (basarili veya sunucu auth cevabi dondu)
            if (!Directory.MarkUnreachable())
                break;
        }

        if (res != null && res.Ok)
        {
            await Player.LoadAsync();
            await Config.LoadAsync();
            Log.Info("board", $"Session ready: playerId={Player.PlayerId}, nick='{Player.Nick}', table={Player.CurrentTableId}");
        }
        return res;
    }

    public async Task<AuthResult> ConnectAndLoginAsync(string wsUrl, AuthRequest auth)
    {
        _lastUrl = wsUrl;
        _lastAuth = auth;
        _reconnectAttempt = 0;
        State = ConnectionState.Connecting;
        IsSessionReady = false;
        OnLoginProgress?.Invoke(LoginStep.Auth);

        bool opened = await _ws.ConnectAsync(wsUrl);
        if (!opened)
        {
            State = ConnectionState.Dead;
            OnDisconnected?.Invoke(CloseReason.Aborted);
            return null;
        }

        var res = await _ws.SendRequestAsync<AuthResult>(Endpoint.AuthLogin, auth);
        if (res == null || !res.Ok)
        {
            State = ConnectionState.Killed;
            _ws.Disconnect(CloseReason.Normal);
            return res;
        }

        OnLoginProgress?.Invoke(LoginStep.Loading);
        State = ConnectionState.Healthy;
        IsSessionReady = true;
        OnLoginProgress?.Invoke(LoginStep.Ready);
        OnConnected?.Invoke(false);
        return res;
    }

    public Task<TResponse> RequestAsync<TResponse>(int endpoint, object request = null) where TResponse : class
        => _ws.SendRequestAsync<TResponse>(endpoint, request);

    public void Disconnect(CloseReason reason = CloseReason.Normal)
    {
        State = ConnectionState.Killed;
        IsSessionReady = false;
        _reconnectingNow = false;
        _ws.Disconnect(reason);
        Player.Clear();
        Config.Clear();
        Table.Clear();
        Time.Reset();
    }

    // --- Tipli Event Aboneligi (FaultGuard korumali) ---

    public IDisposable On<TEvent>(Action<TEvent> handler)
    {
        if (handler == null) return EmptySub.Instance;
        var t = typeof(TEvent);
        if (!_handlers.TryGetValue(t, out var list))
            _handlers[t] = list = new List<Action<object>>();
        Action<object> wrapper = obj => handler((TEvent)obj);
        list.Add(wrapper);
        return new Sub(this, t, wrapper);
    }

    void Unsubscribe(Type t, Action<object> wrapper)
    {
        if (_handlers.TryGetValue(t, out var list))
            list.Remove(wrapper);
    }

    // Sunucudan gelen (veya testte enjekte edilen) herhangi bir M.* event'ini tipli abonelere dagitir.
    public void DispatchEvent(object ev)
    {
        if (ev == null) return;
        var t = ev.GetType();
        if (!_handlers.TryGetValue(t, out var list) || list.Count == 0)
            return;
        int count = list.Count;
        for (int i = 0; i < count && i < list.Count; i++)
        {
            var fn = list[i];
            try { fn(ev); }
            catch (Exception ex) { FaultGuard.RecordFault(null, "BoardEvent:" + t.Name, ex); }
        }
    }

    void HandleWsDisconnected(CloseReason reason)
    {
        IsSessionReady = false;
        if (State == ConnectionState.Killed)
            return;
        if (string.IsNullOrEmpty(_lastUrl) || _lastAuth == null)
        {
            State = ConnectionState.Dead;
            OnDisconnected?.Invoke(reason);
            return;
        }
        State = ConnectionState.Reconnecting;
        _reconnectAttempt = 0;
        _reconnectTimer = BackoffSec[0];
        OnReconnecting?.Invoke(1, BackoffSec.Length);
    }

    public void Tick(float dt)
    {
        _ws.Tick(dt);
        if (State == ConnectionState.Reconnecting && !_reconnectingNow && dt > 0f)
        {
            _reconnectTimer -= dt;
            if (_reconnectTimer <= 0f)
                _ = TryReconnectOnceAsync();
        }
    }

    async Task TryReconnectOnceAsync()
    {
        _reconnectingNow = true;
        try
        {
            bool opened = await _ws.ConnectAsync(_lastUrl);
            if (opened)
            {
                var res = await _ws.SendRequestAsync<AuthResult>(Endpoint.AuthLogin, _lastAuth);
                if (res != null && res.Ok)
                {
                    State = ConnectionState.Healthy;
                    IsSessionReady = true;
                    OnConnected?.Invoke(true);
                    return;
                }
            }
            _reconnectAttempt++;
            if (_reconnectAttempt >= BackoffSec.Length)
            {
                State = ConnectionState.Dead;
                OnDisconnected?.Invoke(CloseReason.Aborted);
            }
            else
            {
                _reconnectTimer = BackoffSec[_reconnectAttempt];
                OnReconnecting?.Invoke(_reconnectAttempt + 1, BackoffSec.Length);
            }
        }
        finally
        {
            _reconnectingNow = false;
        }
    }

    public void Dispose()
    {
        Disconnect(CloseReason.Normal);
        _handlers.Clear();
    }

    sealed class EmptySub : IDisposable
    {
        public static readonly EmptySub Instance = new();
        public void Dispose() { }
    }

    sealed class Sub : IDisposable
    {
        BoardClient _owner;
        readonly Type _type;
        readonly Action<object> _handler;
        public Sub(BoardClient owner, Type type, Action<object> handler) { _owner = owner; _type = type; _handler = handler; }
        public void Dispose()
        {
            var o = _owner;
            _owner = null;
            o?.Unsubscribe(_type, _handler);
        }
    }
}

// Sizintisiz Node event dinleyici: Node yok edildiginde veya sahneden ciktiginda handler otomatik dusurulur.
public static class NodeBoardExtensions
{
    public static IDisposable Listen<TEvent>(this Node owner, BoardClient client, Action<TEvent> handler)
    {
        if (owner == null || client == null || handler == null)
            return null;
        IDisposable sub = null;
        sub = client.On<TEvent>(ev =>
        {
            if (owner.IsDestroyed || !owner.IsEntered)
            {
                sub?.Dispose();
                return;
            }
            try { handler(ev); }
            catch (Exception ex) { FaultGuard.RecordFault(owner, "Listen:" + typeof(TEvent).Name, ex); }
        });
        return sub;
    }
}
