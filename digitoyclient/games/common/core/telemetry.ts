import { DevicePlatform } from "../protocol/models.g.js";
import type { FetchLike, ServerConfig } from "./bootstrap.js";

export type LogCategory =
  | "ui"
  | "iap"
  | "ad"
  | "auth"
  | "perm"
  | "sdk"
  | "content"
  | "net"
  | "game"
  | "app"
  | "error";

interface QueueEntry {
  id: string;
  detail?: string;
  atMs: number;
}

export interface TelemetryOptions {
  config: ServerConfig;
  isAuthenticated: () => boolean;
  sendWsLog: (source: string) => void;
  fetchFn?: FetchLike;
  firstFlushMs?: number;
  flushIntervalMs?: number;
  timeoutMs?: number;
  consoleEcho?: boolean;
}

const MAX_QUEUE = 100;
const MAX_BATCH = 20;
const MAX_WS_DETAIL = 120;
const MAX_HTTP_DETAIL = 256;

function generateLaunchId(): string {
  let out = "";
  for (let i = 0; i < 8; i++) {
    out += Math.floor(Math.random() * 0x10000).toString(16).padStart(4, "0");
  }
  return out;
}

function cleanEventId(raw: string): string {
  const s = raw.toLowerCase().replace(/[^a-z0-9_]/g, "_");
  return s.length > 32 ? s.slice(0, 32) : s;
}

function shorten(s: string, max: number): string {
  const flat = s.replace(/[\r\n]+/g, " ");
  return flat.length > max ? flat.slice(0, max) : flat;
}

function platformLabel(p: DevicePlatform): string {
  switch (p) {
    case DevicePlatform.Android: return "Android";
    case DevicePlatform.Ios: return "Ios";
    case DevicePlatform.Web: return "Web";
    case DevicePlatform.Windows: return "Windows";
    case DevicePlatform.Macos: return "Macos";
    case DevicePlatform.Linux: return "Linux";
    case DevicePlatform.Facebook: return "Facebook";
    default: return "Unknown";
  }
}

function postWithTimeout(fetchFn: FetchLike, url: string, body: string, timeoutMs: number): Promise<number> {
  return new Promise((resolve) => {
    let settled = false;
    const timer = setTimeout(() => {
      if (!settled) { settled = true; resolve(0); }
    }, timeoutMs);
    fetchFn(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body,
    }).then(
      (res) => { if (!settled) { settled = true; clearTimeout(timer); resolve(res.status); } },
      () => { if (!settled) { settled = true; clearTimeout(timer); resolve(0); } },
    );
  });
}

// core.upm Log.Write + ClientTelemetry ile birebir uyumlu log & telemetri katmani:
// - Authenticated iken WS EventExecute("log", Source="cat:reason[:detail]")
// - Bagli degilken HTTP POST {baseUrl}/api/events/{gameId} (pid=0, launchId ile report_connect JOIN)
export class TelemetryLogger {
  readonly launchId: string = generateLaunchId();

  private readonly _cfg: ServerConfig;
  private readonly _isAuthenticated: () => boolean;
  private readonly _sendWsLog: (source: string) => void;
  private readonly _fetchFn: FetchLike;
  private readonly _firstFlushMs: number;
  private readonly _flushIntervalMs: number;
  private readonly _timeoutMs: number;
  private readonly _consoleEcho: boolean;

  private readonly _queue: QueueEntry[] = [];
  private _allowedCategories: Set<string> | null = null;
  private _categoriesRaw: string | null = null;
  private _timer: ReturnType<typeof setTimeout> | null = null;
  private _sending = false;
  private _disabled = false;
  private _disposed = false;
  private _detachErrors: (() => void) | null = null;

  constructor(opts: TelemetryOptions) {
    this._cfg = opts.config;
    this._isAuthenticated = opts.isAuthenticated;
    this._sendWsLog = opts.sendWsLog;
    this._fetchFn = opts.fetchFn ?? ((u, init) => globalThis.fetch(u, init));
    this._firstFlushMs = opts.firstFlushMs ?? 1_000;
    this._flushIntervalMs = opts.flushIntervalMs ?? 3_000;
    this._timeoutMs = opts.timeoutMs ?? 10_000;
    this._consoleEcho = opts.consoleEcho ?? false;

    this.attachGlobalErrorHandlers();
  }

  get pending(): number {
    return this._queue.length;
  }

  get isDisabled(): boolean {
    return this._disabled;
  }

  setAllowedCategories(csv: string | null | undefined): void {
    const val = csv ?? null;
    if (val === this._categoriesRaw) return;
    this._categoriesRaw = val;
    if (!val || !val.trim()) {
      this._allowedCategories = null;
      return;
    }
    const set = new Set<string>();
    for (const part of val.split(",")) {
      const t = part.trim().toLowerCase();
      if (t) set.add(t);
    }
    this._allowedCategories = set.size > 0 ? set : null;
  }

  resetForServerChange(): void {
    this._disabled = false;
  }

  write(category: LogCategory, reason: string, detail?: string | null): void {
    if (this._disposed || !reason) return;
    const source = detail ? `${category}:${reason}:${shorten(detail, MAX_WS_DETAIL)}` : `${category}:${reason}`;
    if (this._consoleEcho) {
      console.log(`[LOG] ${source}`);
    }
    if (this._allowedCategories && !this._allowedCategories.has(category)) return;

    if (this._isAuthenticated()) {
      this._sendWsLog(source);
      return;
    }
    if (this._disabled) return;

    const id = cleanEventId(`${category}_${reason}`);
    if (!id) return;
    if (this._queue.length >= MAX_QUEUE) this._queue.shift();
    this._queue.push({
      id,
      detail: detail ? shorten(detail, MAX_HTTP_DETAIL) : undefined,
      atMs: Date.now(),
    });
    this.schedule(this._firstFlushMs);
  }

  flush(): void {
    if (this._disposed || this._disabled || this._queue.length === 0) return;
    if (this._timer != null) {
      clearTimeout(this._timer);
      this._timer = null;
    }
    void this.sendBatch();
  }

  dispose(): void {
    this._disposed = true;
    if (this._timer != null) {
      clearTimeout(this._timer);
      this._timer = null;
    }
    this._detachErrors?.();
    this._detachErrors = null;
    this._queue.length = 0;
  }

  private schedule(delayMs: number): void {
    if (this._disposed || this._disabled || this._timer != null || this._queue.length === 0) return;
    this._timer = setTimeout(() => {
      this._timer = null;
      void this.sendBatch();
    }, delayMs);
  }

  private async sendBatch(): Promise<void> {
    if (this._disposed || this._disabled || this._sending || this._queue.length === 0) return;
    const baseUrl = (this._cfg.customServerUrl || this._cfg.remoteUrl || "").trim().replace(/\/+$/, "");
    if (!baseUrl) return;

    const batch = this._queue.slice(0, MAX_BATCH);
    const now = Date.now();
    const events = batch.map((e) => {
      const ev: Record<string, unknown> = { id: e.id, age: Math.max(0, now - e.atMs) };
      if (e.detail) ev.params = { d: e.detail };
      return ev;
    });
    const payload = JSON.stringify({
      launchId: this.launchId,
      deviceKey: `${this._cfg.cloneEnabled ? "clone_" : ""}${this._cfg.deviceKey}`,
      appVersion: this._cfg.appVersion,
      platform: platformLabel(this._cfg.platform),
      os: this._cfg.os ?? "",
      model: this._cfg.model ?? "",
      events,
    });

    this._sending = true;
    try {
      const status = await postWithTimeout(this._fetchFn, `${baseUrl}/api/events/${this._cfg.gameId}`, payload, this._timeoutMs);
      if (status === 200 || status === 204) {
        this._queue.splice(0, Math.min(batch.length, this._queue.length));
      } else if (status === 400 || status === 404 || status === 413) {
        this._disabled = true;
        this._queue.length = 0;
      }
    } finally {
      this._sending = false;
      if (!this._disposed && !this._disabled && this._queue.length > 0) {
        this.schedule(this._flushIntervalMs);
      }
    }
  }

  private attachGlobalErrorHandlers(): void {
    const win = (globalThis as { window?: { addEventListener?: Function; removeEventListener?: Function } }).window;
    if (!win || typeof win.addEventListener !== "function" || typeof win.removeEventListener !== "function") return;
    const onErr = (ev: { message?: string; filename?: string; lineno?: number }) => {
      const msg = ev?.message ? `${ev.message}${ev.lineno ? `@${ev.lineno}` : ""}` : "unknown_error";
      this.write("error", "js", msg);
      this.flush();
    };
    const onRej = (ev: { reason?: unknown }) => {
      const r = ev?.reason;
      const msg = r instanceof Error ? r.message : String(r ?? "unhandled_rejection");
      this.write("error", "promise", msg);
      this.flush();
    };
    win.addEventListener("error", onErr);
    win.addEventListener("unhandledrejection", onRej);
    this._detachErrors = () => {
      win.removeEventListener!("error", onErr);
      win.removeEventListener!("unhandledrejection", onRej);
    };
  }
}
