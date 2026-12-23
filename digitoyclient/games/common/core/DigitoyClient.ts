import { TypedEmitter, type EventHandler } from "./events.js";
import { AppModel, type ConnectionState, type LoginStep, type LoginType } from "./model.js";
import { TelemetryLogger } from "./telemetry.js";
import {
  checkAppUpdate,
  ConfigCache,
  defaultStorage,
  GatewayRing,
  loadGameSettings,
  type FetchLike,
  type IStorage,
  type LoadSettingsResult,
  type ServerConfig,
  type UpdateRequirement,
} from "./bootstrap.js";
import {
  AuthRequestParams,
  CloseReason,
  ConfigKey,
  DevicePlatform,
  Endpoint,
  ErrorCode,
  type AccountSummary,
  type AuthRequest,
  type AuthResult,
  type ConfigRequest,
  type ConfigResult,
  type EventExecutionResult,
  type EventRequest,
  type PlayerState,
  type TableState,
} from "../protocol/models.g.js";
import { WsClient } from "../protocol/ws_client.js";

export interface ITransport {
  readonly isConnected: boolean;
  onEvent: ((payload: unknown) => void) | null;
  onDisconnected: ((reason: CloseReason) => void) | null;
  connect(url: string, timeoutMs?: number): Promise<boolean>;
  sendRequest<TResponse>(endpoint: number, request?: unknown, timeoutMs?: number): Promise<TResponse | null>;
  send?(endpoint: number, request?: unknown): boolean;
  startLiveness?(): void;
  probeNow?(timeoutMs?: number): void;
  disconnect(reason?: CloseReason): void;
}

export interface ClientEvents {
  connection: ConnectionState;
  loginStep: LoginStep;
  disconnected: { reason: CloseReason; willReconnect: boolean };
  reconnecting: { attempt: number; maxAttempts: number };
  auth: AuthResult;
  sessionReady: void;
  config: { key: ConfigKey; result: ConfigResult };
  player: { next: PlayerState; prev: PlayerState | null };
  event: { eventId: string; result: EventExecutionResult };
  error: { endpoint: number; code: ErrorCode };
  push: { payload: unknown };
}

export interface LoginOptions {
  fbToken?: string | null;
  fbLinkToken?: string | null;
  appleToken?: string | null;
  keepPlayerId?: bigint;
  referralCode?: string | null;
}

export interface DigitoyClientOptions {
  config: ServerConfig;
  transport?: ITransport;
  model?: AppModel;
  storage?: IStorage;
  fetchFn?: FetchLike;
  autoReconnect?: boolean;
  backoffMs?: readonly number[];
  connectTimeoutMs?: number;
  settingsTimeoutMs?: number;
  settingsRetryDelayMs?: number;
  telemetryFirstFlushMs?: number;
  telemetryFlushIntervalMs?: number;
  consoleEchoLogs?: boolean;
}

const KEY_STORED_DK = "__digitoy_sdevice_key__";
const KEY_STORED_DK_METHOD = "__digitoy_sdk_method__";
const KEY_LAST_AUTH_TYPE = "__digitoy_last_auth_type__";
const KEY_PRIVACY_VER = "privacy_policy_date";

function isErrorCode(code: ErrorCode | null | undefined): code is ErrorCode {
  return code != null && code !== ErrorCode.None;
}

function isAuthSuccess(res: AuthResult | null): boolean {
  return res != null && (!isErrorCode(res.Error) || res.Error === ErrorCode.AlreadyLoggedIn);
}

function isTerminalAuthError(code: ErrorCode | null | undefined): boolean {
  return code === ErrorCode.Banned
    || code === ErrorCode.Unauthorized
    || code === ErrorCode.ForceUpdate;
}

function isTerminalClose(reason: CloseReason): boolean {
  return reason === CloseReason.Logout
    || reason === CloseReason.Unauthorized
    || reason === CloseReason.Forbidden
    || reason === CloseReason.AnotherLogin
    || reason === CloseReason.Kicked
    || reason === CloseReason.IdleTimeout
    || reason === CloseReason.Normal;
}

function platformName(p: DevicePlatform): string {
  switch (p) {
    case DevicePlatform.Ios: return "Ios";
    case DevicePlatform.Android: return "Android";
    case DevicePlatform.Web: return "Web";
    case DevicePlatform.Windows: return "Windows";
    case DevicePlatform.Macos: return "Macos";
    case DevicePlatform.Linux: return "Linux";
    case DevicePlatform.Facebook: return "Facebook";
    default: return "Unknown";
  }
}

function resolveLoginType(account: AccountSummary, preferred: LoginType): LoginType {
  if (preferred === "instantGame") return "instantGame";
  const hasApple = !!account.AppleId;
  const hasFb = (account.FacebookId ?? 0n) !== 0n;
  if (preferred === "apple" && hasApple) return "apple";
  if (preferred === "facebook" && hasFb) return "facebook";
  if (hasApple) return "apple";
  if (hasFb) return "facebook";
  return "guest";
}

export class DigitoyClient {
  readonly config: ServerConfig;
  readonly model: AppModel;
  readonly ring: GatewayRing;
  readonly log: TelemetryLogger;

  private readonly _storage: IStorage;
  private readonly _cache: ConfigCache;
  private readonly _transport: ITransport;
  private readonly _fetchFn?: FetchLike;
  private readonly _events = new TypedEmitter<ClientEvents>();
  private readonly _autoReconnect: boolean;
  private readonly _backoffMs: readonly number[];
  private readonly _connectTimeoutMs: number;
  private readonly _settingsTimeoutMs: number;
  private readonly _settingsRetryDelayMs: number;
  private readonly _sessionLoaders: Array<() => Promise<void>> = [];

  private _token: string | null = null; // Prod kurali: JWT yalniz bellekte yasar
  private _sessionPlayerId: bigint | null = null;
  private _cachedAuthReq: AuthRequest | null = null;
  private _controlVersion = -1n;
  private _controlPushEpoch = 0;
  private _reconnecting = false;
  private _manualClose = false;
  private _detachLifecycle: (() => void) | null = null;

  constructor(opts: DigitoyClientOptions) {
    this.config = { ...opts.config };
    this.model = opts.model ?? new AppModel();
    this._storage = opts.storage ?? defaultStorage();
    this._cache = new ConfigCache(this._storage, opts.config.appVersion);
    this.ring = new GatewayRing(this._storage);
    this._transport = opts.transport ?? new WsClient();
    this._fetchFn = opts.fetchFn;
    this._autoReconnect = opts.autoReconnect ?? true;
    this._backoffMs = opts.backoffMs ?? [500, 1_500, 3_000, 5_000];
    this._connectTimeoutMs = opts.connectTimeoutMs ?? 4_000;
    this._settingsTimeoutMs = opts.settingsTimeoutMs ?? 3_000;
    this._settingsRetryDelayMs = opts.settingsRetryDelayMs ?? 1_000;

    this.log = new TelemetryLogger({
      config: this.config,
      isAuthenticated: () => this.model.connection.value === "healthy" && this._transport.isConnected,
      sendWsLog: (source) => {
        const req: EventRequest = { $type: "EventRequest", EventId: "log", Source: source };
        this.fire(Endpoint.EventExecute, req);
      },
      fetchFn: this._fetchFn,
      firstFlushMs: opts.telemetryFirstFlushMs,
      flushIntervalMs: opts.telemetryFlushIntervalMs,
      consoleEcho: opts.consoleEchoLogs,
    });

    this._transport.onEvent = (payload) => this.handlePush(payload);
    this._transport.onDisconnected = (reason) => this.handleDisconnect(reason);
    this.attachLifecycleListeners();
    this.log.write("app", "open");
  }

  dispose(): void {
    this._detachLifecycle?.();
    this._detachLifecycle = null;
    this.log.dispose();
    this.logout();
    this._events.clear();
  }

  on<K extends keyof ClientEvents>(event: K, handler: EventHandler<ClientEvents[K]>): () => void {
    return this._events.on(event, handler);
  }

  once<K extends keyof ClientEvents>(event: K, handler: EventHandler<ClientEvents[K]>): () => void {
    return this._events.once(event, handler);
  }

  addSessionLoader(loader: () => Promise<void>): void {
    if (!this._sessionLoaders.includes(loader)) this._sessionLoaders.push(loader);
  }

  get lastAuthType(): LoginType | null {
    const v = this._storage.getItem(KEY_LAST_AUTH_TYPE);
    return (v === "guest" || v === "facebook" || v === "apple" || v === "instantGame") ? v : null;
  }

  checkUpdate(): UpdateRequirement {
    return checkAppUpdate(this.model.settings.value, this.config.appVersion, this.config.platform);
  }

  isPrivacyChanged(): boolean {
    const saved = Number.parseInt(this._storage.getItem(KEY_PRIVACY_VER) ?? "0", 10) || 0;
    const current = this.model.settings.value?.policy_version ?? 0;
    return saved > 0 && current > saved;
  }

  acceptPrivacy(): void {
    const current = this.model.settings.value?.policy_version ?? 0;
    if (current > 0) this._storage.setItem(KEY_PRIVACY_VER, String(current));
  }

  // 1) HTTP GameSettings + Gateway/Seed defteri bootstrap (hata akisi durdurmaz).
  async bootstrap(): Promise<LoadSettingsResult> {
    const res = await loadGameSettings(this.config, this._cache, this.ring, {
      fetchFn: this._fetchFn,
      rounds: 2,
      timeoutMs: this._settingsTimeoutMs,
      retryDelayMs: this._settingsRetryDelayMs,
    });
    this.model.settings.value = res.settings;
    if (res.serverTime) this.model.syncServerTime(res.serverTime);
    if (res.ok) this.log.write("net", "settings_ok", `gw${this.ring.gateways.length}`);
    else this.log.write("net", "settings_fail", this._cache.hasSettings() ? "cache" : "nocache");
    return res;
  }

  // Dev sunucu degisimi: eski sunucunun gateway/seed/cache ve oturumunu temizleyip yeni URL'e gecer.
  setServer(remoteUrl: string, customServerUrl?: string): void {
    this._manualClose = true;
    this._token = null;
    this._sessionPlayerId = null;
    this._cachedAuthReq = null;
    this._controlVersion = -1n;
    this._transport.disconnect(CloseReason.Normal);
    this.ring.clear();
    this._cache.clear();
    this.model.reset();
    this.model.settings.value = null;
    this.config.remoteUrl = remoteUrl;
    this.config.customServerUrl = customServerUrl;
    this.log.resetForServerChange();
    this.setConnection("idle");
  }

  // 2) Gateway secimi + WS baglantisi + AuthLogin + LoadSession (prod Server.LoginAsync akisi).
  async login(type: LoginType = "guest", opts: LoginOptions = {}): Promise<AuthResult | null> {
    this._manualClose = false;
    this.model.lastError.value = null;
    this.model.disconnectReason.value = null;
    this.model.reconnectProgress.value = null;
    this.setLoginStep("auth");
    this.setConnection("connecting");
    this.log.write("auth", "login_click", type);

    const req = this.prepareAuthRequest(type, opts);
    const keepId = opts.keepPlayerId && opts.keepPlayerId !== 0n && type !== "guest" ? opts.keepPlayerId : 0n;
    const prevConflict = this.model.conflict.value;
    const keptAccount = keepId === 0n ? null
      : prevConflict?.current?.PlayerId === keepId ? prevConflict.current
      : prevConflict?.target?.PlayerId === keepId ? prevConflict.target
      : null;

    if (keepId !== 0n) req.Params![AuthRequestParams.Keep] = keepId.toString();
    else delete req.Params![AuthRequestParams.Keep];

    let authRes: AuthResult | null = null;
    try {
      const opened = await this.openSocketWithFailover();
      if (!opened) {
        this.model.lastError.value = ErrorCode.NoInternet;
        this.setLoginStep("idle");
        this.setConnection("idle");
        this.log.write("auth", "login_fail", `${type}:${ErrorCode.NoInternet}`);
        this.log.flush();
        this._events.emit("error", { endpoint: Endpoint.WebsocketConnect, code: ErrorCode.NoInternet });
        return null;
      }

      authRes = await this._transport.sendRequest<AuthResult>(Endpoint.AuthLogin, req);
    } finally {
      delete req.Params![AuthRequestParams.Keep];
    }

    if (!authRes) {
      this._transport.disconnect(CloseReason.Aborted);
      this.model.lastError.value = ErrorCode.NoInternet;
      this.setLoginStep("idle");
      this.setConnection("idle");
      this.log.write("auth", "login_fail", `${type}:${ErrorCode.NoInternet}`);
      this.log.flush();
      this._events.emit("error", { endpoint: Endpoint.AuthLogin, code: ErrorCode.NoInternet });
      return null;
    }

    this.model.auth.value = authRes;
    this.model.conflict.value = authRes.Error === ErrorCode.AccountConflict
      ? { type, current: authRes.Current ?? null, target: authRes.Target ?? null }
      : null;

    const authOk = isAuthSuccess(authRes);
    this._events.emit("auth", authRes);

    if (!authOk) {
      if (type !== "guest" && authRes.Error !== ErrorCode.AccountConflict) {
        this.clearTransientSocialTokens(req);
        req.Token = this._token;
      }
      const errCode = isErrorCode(authRes.Error) ? authRes.Error : ErrorCode.UnknownError;
      this.model.lastError.value = errCode;
      this.log.write("auth", "login_fail", `${type}:${errCode}`);
      this.log.flush();
      this._events.emit("error", { endpoint: Endpoint.AuthLogin, code: errCode });
      this._transport.disconnect(CloseReason.Unauthorized);
      this.setLoginStep("idle");
      this.setConnection("idle");
      return authRes;
    }

    if (authRes.Token) this._token = authRes.Token;
    this._sessionPlayerId = authRes.PlayerId ?? null;
    req.Token = this._token;
    this.clearTransientSocialTokens(req);

    this._storage.setItem(KEY_STORED_DK, req.Params![AuthRequestParams.DeviceKey] ?? "");
    this._storage.setItem(KEY_STORED_DK_METHOD, req.Params![AuthRequestParams.DeviceKeyMethod] ?? "");
    const savedType = keptAccount ? resolveLoginType(keptAccount, type) : type;
    this._storage.setItem(KEY_LAST_AUTH_TYPE, savedType);

    this._transport.startLiveness?.();
    this.setConnection("healthy");

    // 3) Post-auth oturum yukleme (Definitions + PlayerState + Control + ekstra loader'lar).
    const sessionOk = await this.loadSession();
    if (!sessionOk) {
      this._transport.disconnect(CloseReason.Aborted);
      this.model.lastError.value = ErrorCode.InternalError;
      this.setLoginStep("idle");
      this.setConnection("idle");
      this.log.write("auth", "login_fail", `${type}:${ErrorCode.InternalError}`);
      this.log.flush();
      return null;
    }
    this.log.write("auth", "login_ok", type);
    this.log.flush();
    return authRes;
  }

  resolveConflict(keepPlayerId: bigint): Promise<AuthResult | null> {
    const type = this.model.conflict.value?.type ?? "guest";
    return this.login(type, { keepPlayerId });
  }

  async loadSession(): Promise<boolean> {
    this.setLoginStep("loading");

    const defPromise = this.loadDefinitions();
    const playerPromise = this.loadPlayer();
    const controlPromise = this.loadRemoteConfig();
    const extras = this._sessionLoaders.map((fn) => fn().catch(() => { /* loader hatasi logini dusurmez */ }));

    const [defs, player] = await Promise.all([defPromise, playerPromise, controlPromise, ...extras]);
    if (!defs || !player) return false;

    this.model.disconnectReason.value = null;
    this.model.reconnectProgress.value = null;
    this.model.lastError.value = null;
    this.model.isSessionReady.value = true;
    this.setLoginStep("ready");
    this._events.emit("sessionReady", undefined);
    return true;
  }

  async loadPlayer(): Promise<PlayerState | null> {
    const res = await this._transport.sendRequest<PlayerState>(Endpoint.PlayerGetState, null);
    if (!res) return null;
    const prev = this.model.setPlayer(res);
    this._events.emit("player", { next: res, prev });
    return res;
  }

  async loadDefinitions(): Promise<boolean> {
    const cached = this._cache.loadDefinitions();
    const req: ConfigRequest = {
      $type: "ConfigRequest",
      Key: ConfigKey.Definitions,
      Version: cached ? this._cache.getVersion("definitions") : 0n,
    };
    const res = await this._transport.sendRequest<ConfigResult>(Endpoint.ConfigGet, req);
    if (!res) return false;
    if (res.Error != null && res.Error !== ErrorCode.None && res.Error !== ErrorCode.NotModified) {
      this._events.emit("error", { endpoint: Endpoint.ConfigGet, code: res.Error });
      return false;
    }
    if (res.Definitions) {
      const ver = res.Version ?? 0n;
      const defs = res.Definitions;
      this.model.definitions.value = defs;
      setTimeout(() => { try { this._cache.saveDefinitions(ver, defs); } catch { /* ignore */ } }, 0);
    } else if (cached) {
      this.model.definitions.value = cached;
    }
    this.model.setConfig(ConfigKey.Definitions, res);
    this._events.emit("config", { key: ConfigKey.Definitions, result: res });
    return this.model.definitions.value != null;
  }

  async loadRemoteConfig(): Promise<void> {
    const epoch = this._controlPushEpoch;
    const req: ConfigRequest = {
      $type: "ConfigRequest",
      Key: ConfigKey.Control,
      Version: this._controlVersion,
    };
    const res = await this._transport.sendRequest<ConfigResult>(Endpoint.ConfigGet, req);
    if (!res || this._controlPushEpoch !== epoch) return;
    if (res.Error != null && res.Error !== ErrorCode.None && res.Error !== ErrorCode.NotModified) return;
    if (res.Version != null && res.Version !== 0n) this._controlVersion = res.Version;
    if (res.Json != null) {
      this.model.remoteConfig.value = res.Json;
      this.applyLogFilterFromRemoteConfig(res.Json);
    }
    this.model.setConfig(ConfigKey.Control, res);
    this._events.emit("config", { key: ConfigKey.Control, result: res });
  }

  async executeEvent(req: EventRequest): Promise<EventExecutionResult | null> {
    const res = await this._transport.sendRequest<EventExecutionResult>(Endpoint.EventExecute, req);
    if (!res) return null;
    const eventId = res.EventId ?? req.EventId ?? "";
    const prev = this.model.applyEventResult(res);
    if (this.model.player.value && this.model.player.value !== prev) {
      this._events.emit("player", { next: this.model.player.value, prev });
    }
    this._events.emit("event", { eventId, result: res });
    if (isErrorCode(res.Error)) {
      this._events.emit("error", { endpoint: Endpoint.EventExecute, code: res.Error });
    }
    return res;
  }

  send<TRes>(endpoint: number, request: unknown = null, timeoutMs?: number): Promise<TRes | null> {
    return this._transport.sendRequest<TRes>(endpoint, request, timeoutMs);
  }

  fire(endpoint: number, request: unknown = null): boolean {
    if (this._transport.send) return this._transport.send(endpoint, request);
    void this._transport.sendRequest(endpoint, request);
    return true;
  }

  // Mobil foreground / desktop pencere odak donusunde anlik canlilik yoklamasi.
  onAppResume(): void {
    const st = this.model.connection.value;
    if (st === "healthy") {
      this._transport.probeNow?.(2_500);
    } else if (st === "dead") {
      this.retryReconnect();
    }
  }

  // OS ag geri geldiginde (ucak modu / tunel cikisi) aninda yeniden baglanmayi dener.
  onNetworkOnline(): void {
    if (this.model.connection.value === "dead") {
      this.retryReconnect();
    }
  }

  // UI "Tekrar Dene" butonu veya lifecycle tetigi icin idempotent reconnect.
  retryReconnect(): void {
    if (this._manualClose || this._reconnecting || !this._cachedAuthReq) return;
    if (this.model.connection.value !== "dead") return;
    this.setConnection("reconnecting");
    void this.runReconnectLoop(CloseReason.Aborted);
  }

  logout(): void {
    this._manualClose = true;
    this._token = null;
    this._sessionPlayerId = null;
    this._cachedAuthReq = null;
    this.model.isSessionReady.value = false;
    this.model.table.value = null;
    this.model.disconnectReason.value = CloseReason.Logout;
    this.model.reconnectProgress.value = null;
    this.model.lastError.value = null;
    this._transport.disconnect(CloseReason.Logout);
    this.setLoginStep("idle");
    this.setConnection("idle");
  }

  private prepareAuthRequest(type: LoginType, opts: LoginOptions): AuthRequest {
    const dk = `${this.config.cloneEnabled ? "clone_" : ""}${this.config.deviceKey}`;
    if (!this._cachedAuthReq) {
      const p: Record<string, string | null> = {
        [AuthRequestParams.DeviceKey]: dk,
        [AuthRequestParams.DeviceKeyMethod]: this.config.deviceKeyMethod,
        [AuthRequestParams.StoredDeviceKey]: this._storage.getItem(KEY_STORED_DK) ?? "",
        [AuthRequestParams.StoredDeviceKeyMethod]: this._storage.getItem(KEY_STORED_DK_METHOD) ?? "",
        [AuthRequestParams.Model]: this.config.model ?? "",
        [AuthRequestParams.OS]: this.config.os ?? "",
        [AuthRequestParams.AppVersion]: this.config.appVersion,
        [AuthRequestParams.Platform]: platformName(this.config.platform),
        launchId: this.log.launchId,
      };
      if (this.config.migrationKeys) {
        this.config.migrationKeys.forEach((k, idx) => {
          if (k && idx < AuthRequestParams.MigrationKeyCount) {
            p[`${AuthRequestParams.MigrationKeyPrefix}${idx}`] = k;
          }
        });
      }
      this._cachedAuthReq = {
        $type: "AuthRequest",
        GameId: this.config.gameId,
        Token: this._token,
        Params: p,
      };
    }

    const req = this._cachedAuthReq;
    const isKeep = !!opts.keepPlayerId && opts.keepPlayerId !== 0n && type !== "guest";
    const hasCachedSocial = isKeep && (
      ((type === "facebook" || type === "instantGame") && !!req.FbToken) ||
      (type === "apple" && !!req.AppleToken)
    );

    if (!hasCachedSocial) {
      req.FbToken = opts.fbToken ?? null;
      req.FbLinkToken = opts.fbLinkToken ?? null;
      req.AppleToken = opts.appleToken ?? null;
    }

    if (opts.referralCode !== undefined) req.ReferralCode = opts.referralCode;
    req.Token = type === "guest" ? this._token : null;

    const isBrowserSocial = this.config.platform === DevicePlatform.Web
      && (type === "facebook" || type === "apple")
      && (!!req.FbToken || !!req.AppleToken);
    if (isBrowserSocial) req.Params![AuthRequestParams.NoDevice] = "1";
    else delete req.Params![AuthRequestParams.NoDevice];

    return req;
  }

  private clearTransientSocialTokens(req: AuthRequest): void {
    req.FbToken = null;
    req.FbLinkToken = null;
    req.AppleToken = null;
    if (req.Params) delete req.Params[AuthRequestParams.NoDevice];
  }

  private async openSocketWithFailover(): Promise<boolean> {
    if (this.ring.needsRefresh && !this.config.customServerUrl) {
      await loadGameSettings(this.config, this._cache, this.ring, {
        fetchFn: this._fetchFn,
        rounds: 1,
        timeoutMs: this._settingsTimeoutMs,
        retryDelayMs: 0,
      });
    }

    const maxTries = Math.max(1, this.ring.gateways.length + 1);
    for (let i = 0; i < maxTries; i++) {
      const url = this.ring.currentWsUrl(this.config);
      const ok = await this._transport.connect(url, this._connectTimeoutMs);
      if (ok) return true;
      if (!this.ring.markUnreachable(url)) break;
    }
    return false;
  }

  private handlePush(payload: unknown): void {
    if (payload && typeof payload === "object" && "$type" in payload) {
      const t = (payload as { $type?: string }).$type;
      if (t === "TableState") {
        if (!this.model.isSessionReady.value) return;
        this.model.applyTableState(payload as TableState);
      } else if (t === "PlayerState") {
        const next = payload as PlayerState;
        const prev = this.model.setPlayer(next);
        this._events.emit("player", { next, prev });
      } else if (t === "EventExecutionResult") {
        const res = payload as EventExecutionResult;
        const prev = this.model.applyEventResult(res);
        if (this.model.player.value && this.model.player.value !== prev) {
          this._events.emit("player", { next: this.model.player.value, prev });
        }
        this._events.emit("event", { eventId: res.EventId ?? "", result: res });
      } else if (t === "ConfigResult") {
        const res = payload as ConfigResult;
        this._controlPushEpoch++;
        if (res.Version != null && res.Version !== 0n) this._controlVersion = res.Version;
        if (res.Json != null) {
          this.model.remoteConfig.value = res.Json;
          this.applyLogFilterFromRemoteConfig(res.Json);
        }
        this.model.setConfig(ConfigKey.Control, res);
        this._events.emit("config", { key: ConfigKey.Control, result: res });
      }
    }
    this._events.emit("push", { payload });
  }

  private handleDisconnect(reason: CloseReason): void {
    if (this.model.connection.value !== "healthy") return;
    this.model.isSessionReady.value = false;
    this.model.disconnectReason.value = reason;

    if (this._manualClose || !this._autoReconnect || isTerminalClose(reason)) {
      this.model.reconnectProgress.value = null;
      this.setConnection("killed");
      this._events.emit("disconnected", { reason, willReconnect: false });
      return;
    }

    this.setConnection("reconnecting");
    this._events.emit("disconnected", { reason, willReconnect: true });
    void this.runReconnectLoop(reason);
  }

  private async runReconnectLoop(initialReason: CloseReason): Promise<void> {
    if (this._reconnecting) return;
    this._reconnecting = true;
    const maxAttempts = this._backoffMs.length;

    try {
      for (let attempt = 1; attempt <= maxAttempts; attempt++) {
        if (this._manualClose) return;
        this.model.reconnectProgress.value = { attempt, maxAttempts };
        this._events.emit("reconnecting", { attempt, maxAttempts });
        await new Promise((r) => setTimeout(r, this._backoffMs[attempt - 1]));
        if (this._manualClose) return;

        const opened = await this.openSocketWithFailover();
        if (!opened || !this._cachedAuthReq) continue;

        const auth = await this._transport.sendRequest<AuthResult>(Endpoint.AuthLogin, this._cachedAuthReq);
        if (!isAuthSuccess(auth)) {
          this._transport.disconnect(CloseReason.Aborted);
          if (auth && isTerminalAuthError(auth.Error)) {
            this.model.auth.value = auth;
            this.model.lastError.value = auth.Error ?? null;
            this.model.reconnectProgress.value = null;
            this.model.disconnectReason.value = CloseReason.Unauthorized;
            this._events.emit("auth", auth);
            this.setConnection("killed");
            this._events.emit("disconnected", { reason: CloseReason.Unauthorized, willReconnect: false });
            return;
          }
          continue;
        }

        // Hesap kaymasi sigortasi (orn. uzun oturumda JWT suresi dolup baska pid donerse)
        if (this._sessionPlayerId != null && auth!.PlayerId != null && auth!.PlayerId !== this._sessionPlayerId) {
          this._transport.disconnect(CloseReason.Unauthorized);
          this.model.reconnectProgress.value = null;
          this.model.disconnectReason.value = CloseReason.Unauthorized;
          this.setConnection("killed");
          this._events.emit("disconnected", { reason: CloseReason.Unauthorized, willReconnect: false });
          return;
        }

        if (auth!.Token) {
          this._token = auth!.Token;
          this._cachedAuthReq.Token = auth!.Token;
        }
        this.model.auth.value = auth;
        this._transport.startLiveness?.();
        this.setConnection("healthy");

        const sessionOk = await this.loadSession();
        if (sessionOk && this.model.connection.value === "healthy") return;
      }

      if (!this._manualClose) {
        this.model.reconnectProgress.value = null;
        this.model.disconnectReason.value = initialReason;
        this.setConnection("dead");
        this._events.emit("disconnected", { reason: initialReason, willReconnect: false });
      }
    } finally {
      this._reconnecting = false;
    }
  }

  private attachLifecycleListeners(): void {
    const cleanups: Array<() => void> = [];
    const doc = (globalThis as { document?: { visibilityState?: string; addEventListener?: Function; removeEventListener?: Function } }).document;
    if (doc && typeof doc.addEventListener === "function" && typeof doc.removeEventListener === "function") {
      const onVis = () => {
        if (doc.visibilityState === "visible") this.onAppResume();
        else this.log.flush();
      };
      doc.addEventListener("visibilitychange", onVis);
      cleanups.push(() => doc.removeEventListener!("visibilitychange", onVis));
    }
    const win = (globalThis as { window?: { addEventListener?: Function; removeEventListener?: Function } }).window;
    if (win && typeof win.addEventListener === "function" && typeof win.removeEventListener === "function") {
      const onOnline = () => this.onNetworkOnline();
      win.addEventListener("online", onOnline);
      cleanups.push(() => win.removeEventListener!("online", onOnline));
    }
    const dt = (globalThis as { digitoy?: { onResume?: (() => void) | null; onPause?: (() => void) | null } }).digitoy;
    if (dt && typeof dt === "object") {
      const prevResume = dt.onResume;
      const onNativeResume = () => {
        prevResume?.();
        this.onAppResume();
      };
      dt.onResume = onNativeResume;
      cleanups.push(() => { if (dt.onResume === onNativeResume) dt.onResume = prevResume ?? null; });

      const prevPause = dt.onPause;
      const onNativePause = () => {
        prevPause?.();
        this.log.flush();
      };
      dt.onPause = onNativePause;
      cleanups.push(() => { if (dt.onPause === onNativePause) dt.onPause = prevPause ?? null; });
    }
    if (cleanups.length > 0) {
      this._detachLifecycle = () => { for (const fn of cleanups) fn(); };
    }
  }

  private applyLogFilterFromRemoteConfig(json: string): void {
    try {
      const parsed = JSON.parse(json) as { log?: unknown };
      if (typeof parsed?.log === "string") this.log.setAllowedCategories(parsed.log);
      else if (parsed && "log" in parsed && parsed.log == null) this.log.setAllowedCategories(null);
    } catch { /* ignore */ }
  }

  private setConnection(state: ConnectionState): void {
    if (this.model.connection.value === state) return;
    this.model.connection.value = state;
    this._events.emit("connection", state);
  }

  private setLoginStep(step: LoginStep): void {
    if (this.model.loginStep.value === step) return;
    this.model.loginStep.value = step;
    this._events.emit("loginStep", step);
  }
}
