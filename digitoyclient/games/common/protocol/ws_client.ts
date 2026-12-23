// Digitoy WebSocket binary transport (digiplay/board/WsClient.cs + docs/server-protocol.md §3-4).
import { BinaryCodec } from "./codec_core.js";
import { defaultRegistry } from "./codec.g.js";
import { CloseReason, Endpoint } from "./models.g.js";

interface PendingReq {
  resolve: (val: unknown) => void;
  timer: ReturnType<typeof setTimeout>;
}

export class WsClient {
  static readonly PING_IDLE_MS = 5_000;
  static readonly PONG_TIMEOUT_MS = 4_000;
  static readonly LIVENESS_TICK_MS = 1_000;
  static readonly REQUEST_TIMEOUT_MS = 30_000;

  private readonly _codec = new BinaryCodec(defaultRegistry);
  private readonly _pingFrame: Uint8Array;
  private readonly _pending = new Map<bigint, PendingReq>();
  private _ws: WebSocket | null = null;
  private _nextReqId = 0n;
  private _isOpen = false;
  private _url = "";
  private _hbTimer: ReturnType<typeof setInterval> | null = null;
  private _lastRecvAt = 0;
  private _pingSentAt = 0;
  private _pingDeadline = 0;
  private _latencyMs = 0;

  onEvent: ((payload: unknown) => void) | null = null;
  onDisconnected: ((reason: CloseReason) => void) | null = null;

  constructor() {
    // Sabit ping paketi bir kez encode edilir, her heartbeat'te sifir-alloc reuse.
    this._pingFrame = this._codec.encodeRequest(0n, Endpoint.Ping, null).slice();
  }

  get isConnected(): boolean {
    return this._isOpen && this._ws != null && this._ws.readyState === WebSocket.OPEN;
  }

  get connectedUrl(): string {
    return this.isConnected ? this._url : "";
  }

  get latencyMs(): number {
    return this._latencyMs;
  }

  connect(url: string, timeoutMs = 10_000): Promise<boolean> {
    this.disconnect(CloseReason.Normal);
    this._url = url;

    return new Promise<boolean>((resolve) => {
      let settled = false;
      const done = (ok: boolean) => {
        if (settled) return;
        settled = true;
        clearTimeout(openTimer);
        resolve(ok);
      };

      const ws = new WebSocket(url);
      ws.binaryType = "arraybuffer";
      this._ws = ws;

      const openTimer = setTimeout(() => {
        if (!settled) {
          try { ws.close(); } catch { /* ignore */ }
          done(false);
        }
      }, timeoutMs);

      ws.onopen = () => {
        if (this._ws !== ws) return;
        this._isOpen = true;
        this._lastRecvAt = Date.now();
        this._pingDeadline = 0;
        done(true);
      };

      ws.onmessage = (ev: MessageEvent) => {
        if (this._ws !== ws) return;
        if (!(ev.data instanceof ArrayBuffer) || ev.data.byteLength === 0) return;
        this.handleIncoming(new Uint8Array(ev.data));
      };

      ws.onerror = () => {
        if (!settled) done(false);
      };

      ws.onclose = (ev: CloseEvent) => {
        if (this._ws !== ws) return;
        const wasOpen = this._isOpen;
        this._isOpen = false;
        this._pingDeadline = 0;
        this.stopLiveness();
        this.failAllPending();
        if (!settled) done(false);
        if (wasOpen) this.onDisconnected?.(mapCloseCode(ev.code));
      };
    });
  }

  // Cevap beklemeyen (fire-and-forget) gonderim: pending map ve timer olusturmaz.
  send(endpoint: number, request: unknown = null): boolean {
    if (!this.isConnected || !this._ws) return false;
    try {
      const bytes = this._codec.encodeRequest(0n, endpoint, request);
      this._ws.send(bytes);
      return true;
    } catch {
      this.forceDrop();
      return false;
    }
  }

  // Foreground / resume aninda soketin hala canli olup olmadigini hemen yoklar.
  probeNow(timeoutMs = 2_500): void {
    if (!this.isConnected) return;
    const now = Date.now();
    if (this._pingDeadline > 0) {
      const tighter = now + timeoutMs;
      if (tighter < this._pingDeadline) this._pingDeadline = tighter;
      return;
    }
    this.sendPing(timeoutMs);
  }

  sendRequest<TResponse>(endpoint: number, request: unknown = null, timeoutMs = WsClient.REQUEST_TIMEOUT_MS): Promise<TResponse | null> {
    if (!this.isConnected || !this._ws) return Promise.resolve(null);

    const reqId = ++this._nextReqId;
    return new Promise<TResponse | null>((resolve) => {
      const timer = setTimeout(() => {
        this._pending.delete(reqId);
        resolve(null);
      }, timeoutMs);

      this._pending.set(reqId, { resolve: (v) => resolve((v as TResponse | null) ?? null), timer });

      try {
        const bytes = this._codec.encodeRequest(reqId, endpoint, request);
        this._ws!.send(bytes);
      } catch {
        clearTimeout(timer);
        this._pending.delete(reqId);
        resolve(null);
        this.forceDrop();
      }
    });
  }

  disconnect(reason: CloseReason = CloseReason.Normal): void {
    const ws = this._ws;
    this._ws = null;
    const wasOpen = this._isOpen;
    this._isOpen = false;
    this._pingDeadline = 0;
    this.stopLiveness();
    this.failAllPending();
    if (ws) {
      try { ws.close(reason); } catch { /* ignore */ }
    }
    if (wasOpen) this.onDisconnected?.(reason);
  }

  private forceDrop(): void {
    if (!this._isOpen && !this._ws) return;
    this.disconnect(CloseReason.Aborted);
  }

  private sendPing(timeoutMs = WsClient.PONG_TIMEOUT_MS): void {
    if (!this.isConnected || !this._ws) return;
    const now = Date.now();
    this._pingSentAt = now;
    this._pingDeadline = now + timeoutMs;
    try {
      this._ws.send(this._pingFrame);
    } catch {
      this.forceDrop();
    }
  }

  private handleIncoming(bytes: Uint8Array): void {
    const now = Date.now();
    this._lastRecvAt = now;
    if (this._pingDeadline > 0) {
      this._latencyMs = Math.max(0, now - this._pingSentAt);
      this._pingDeadline = 0;
    }

    try {
      const { requestId, payload } = this._codec.decodePacket(bytes);
      if (requestId > 0n) {
        const entry = this._pending.get(requestId);
        if (entry) {
          clearTimeout(entry.timer);
          this._pending.delete(requestId);
          entry.resolve(payload);
        }
        return;
      }
      if (requestId === 0n) return; // ping cevabi
      if (payload != null) this.onEvent?.(payload);
    } catch (err) {
      console.error("[WsClient] decode error:", err);
    }
  }

  // AuthLogin onaylandiktan sonra cagirilir (sunucu PlayerId==0 iken Ping gorurse Unauthorized ile kapatir).
  startLiveness(): void {
    this.stopLiveness();
    this._lastRecvAt = Date.now();
    this._pingDeadline = 0;
    this._hbTimer = setInterval(() => {
      if (!this.isConnected) return;
      const now = Date.now();
      if (this._pingDeadline > 0) {
        if (now >= this._pingDeadline) this.forceDrop();
        return;
      }
      if (now - this._lastRecvAt >= WsClient.PING_IDLE_MS) {
        this.sendPing();
      }
    }, WsClient.LIVENESS_TICK_MS);
  }

  private stopLiveness(): void {
    if (this._hbTimer != null) {
      clearInterval(this._hbTimer);
      this._hbTimer = null;
    }
  }

  private failAllPending(): void {
    for (const [, p] of this._pending) {
      clearTimeout(p.timer);
      p.resolve(null);
    }
    this._pending.clear();
  }
}

function mapCloseCode(code: number): CloseReason {
  if (code >= 4000 && code <= 4010) return code as CloseReason;
  if (code === 1000) return CloseReason.Normal;
  return CloseReason.Aborted;
}
