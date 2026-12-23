import { BinaryCodec } from "../protocol/codec_core.js";
import { defaultRegistry } from "../protocol/codec.g.js";
import { DevicePlatform, type EconomyDefinitions } from "../protocol/models.g.js";

export interface IStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

export function createMemoryStorage(): IStorage {
  const map = new Map<string, string>();
  return {
    getItem: (k) => map.get(k) ?? null,
    setItem: (k, v) => { map.set(k, v); },
    removeItem: (k) => { map.delete(k); },
  };
}

export function defaultStorage(): IStorage {
  return typeof globalThis.localStorage !== "undefined" ? globalThis.localStorage : createMemoryStorage();
}

export interface GameSettings {
  ios_soft_version?: string | null;
  ios_force_version?: string | null;
  android_soft_version?: string | null;
  android_force_version?: string | null;
  maintenance?: boolean;
  privacy_url?: string | null;
  terms_url?: string | null;
  support_url?: string | null;
  delete_account_url?: string | null;
  policy_version?: number;
}

export interface GameSettingsResponse {
  settings?: GameSettings | null;
  version?: number;
  gateways?: string[] | null;
  seeds?: string[] | null;
  serverTime?: number;
}

export interface ServerConfig {
  gameId: number;
  remoteUrl: string;
  customServerUrl?: string;
  appVersion: string;
  platform: DevicePlatform;
  deviceKey: string;
  deviceKeyMethod: string;
  os?: string;
  model?: string;
  cloneEnabled?: boolean;
  migrationKeys?: string[];
}

export interface PlatformDeviceInfo {
  platform: DevicePlatform;
  deviceKey: string;
  deviceKeyMethod: string;
  migrationKeys?: string[];
}

interface NativeDigitoyGlobal {
  getDeviceInfo?: () => { deviceKey?: string; method?: string; legacyDeviceKey?: string; platform?: string };
  onResume?: (() => void) | null;
  onPause?: (() => void) | null;
}

function parsePlatformName(name?: string): DevicePlatform {
  switch (name) {
    case "Android": return DevicePlatform.Android;
    case "Ios": return DevicePlatform.Ios;
    case "Windows": return DevicePlatform.Windows;
    case "Macos": return DevicePlatform.Macos;
    case "Linux": return DevicePlatform.Linux;
    case "Web": return DevicePlatform.Web;
    default: return DevicePlatform.Unknown;
  }
}

function generateWebGuid(): string {
  const hex = () => Math.floor(Math.random() * 0x10000).toString(16).padStart(4, "0").toUpperCase();
  return `${hex()}${hex()}-${hex()}-${hex()}-${hex()}-${hex()}${hex()}${hex()}`;
}

// Native digitoy.getDeviceInfo() (core.upm bit-esit PersistentDeviceKey) veya tarayici kalici GUID.
export function getPlatformDeviceInfo(storage: IStorage = defaultStorage()): PlatformDeviceInfo {
  const dt = (globalThis as { digitoy?: NativeDigitoyGlobal }).digitoy;
  if (dt && typeof dt.getDeviceInfo === "function") {
    const info = dt.getDeviceInfo();
    if (info?.deviceKey) {
      return {
        platform: parsePlatformName(info.platform),
        deviceKey: info.deviceKey,
        deviceKeyMethod: info.method || "native",
        migrationKeys: info.legacyDeviceKey ? [info.legacyDeviceKey] : undefined,
      };
    }
  }

  const webKeyName = "__digitoy_web_device_key__";
  let key = storage.getItem(webKeyName);
  if (!key) {
    key = generateWebGuid();
    storage.setItem(webKeyName, key);
  }
  return {
    platform: DevicePlatform.Web,
    deviceKey: key,
    deviceKeyMethod: "web",
  };
}

export interface FetchInitLike {
  method?: string;
  headers?: Record<string, string>;
  body?: string;
}

export type FetchLike = (url: string, init?: FetchInitLike) => Promise<{ ok: boolean; status: number; text(): Promise<string> }>;

const B64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

function bytesToBase64(bytes: Uint8Array): string {
  let out = "";
  for (let i = 0; i < bytes.length; i += 3) {
    const a = bytes[i];
    const b = i + 1 < bytes.length ? bytes[i + 1] : 0;
    const c = i + 2 < bytes.length ? bytes[i + 2] : 0;
    out += B64[a >> 2] + B64[((a & 3) << 4) | (b >> 4)];
    out += i + 1 < bytes.length ? B64[((b & 15) << 2) | (c >> 6)] : "=";
    out += i + 2 < bytes.length ? B64[c & 63] : "=";
  }
  return out;
}

function base64ToBytes(b64: string): Uint8Array {
  const clean = b64.replace(/=+$/, "");
  const out = new Uint8Array((clean.length * 3) >> 2);
  let p = 0;
  for (let i = 0; i < clean.length; i += 4) {
    const a = B64.indexOf(clean[i]);
    const b = B64.indexOf(clean[i + 1]);
    const c = i + 2 < clean.length ? B64.indexOf(clean[i + 2]) : 0;
    const d = i + 3 < clean.length ? B64.indexOf(clean[i + 3]) : 0;
    out[p++] = (a << 2) | (b >> 4);
    if (i + 2 < clean.length) out[p++] = ((b & 15) << 4) | (c >> 2);
    if (i + 3 < clean.length) out[p++] = ((c & 3) << 6) | d;
  }
  return out;
}

export function compareVersions(current: string, target?: string | null): number {
  if (!target) return 0;
  const p1 = current.split(".");
  const p2 = target.split(".");
  const len = Math.max(p1.length, p2.length);
  for (let i = 0; i < len; i++) {
    const a = Number.parseInt(p1[i] ?? "0", 10) || 0;
    const b = Number.parseInt(p2[i] ?? "0", 10) || 0;
    if (a !== b) return a < b ? -1 : 1;
  }
  return 0;
}

export type UpdateRequirement = "none" | "soft" | "force";

export function checkAppUpdate(settings: GameSettings | null, appVersion: string, platform: DevicePlatform): UpdateRequirement {
  if (!settings) return "none";
  const forceVer = platform === DevicePlatform.Android ? settings.android_force_version
    : platform === DevicePlatform.Ios ? settings.ios_force_version : null;
  if (forceVer && compareVersions(appVersion, forceVer) < 0) return "force";

  const softVer = platform === DevicePlatform.Android ? settings.android_soft_version
    : platform === DevicePlatform.Ios ? settings.ios_soft_version : null;
  if (softVer && compareVersions(appVersion, softVer) < 0) return "soft";
  return "none";
}

// clientVersion-gated localStorage cache (build degisince version 0 -> tam cekim).
export class ConfigCache {
  private readonly _codec = new BinaryCodec(defaultRegistry);

  constructor(private readonly _storage: IStorage, private readonly _clientVersion: string) {}

  getVersion(name: string): bigint {
    if (this._storage.getItem(`cfg_cv_${name}`) !== this._clientVersion) return 0n;
    const raw = this._storage.getItem(`cfg_v_${name}`);
    if (!raw) return 0n;
    try { return BigInt(raw); } catch { return 0n; }
  }

  hasSettings(): boolean {
    return this._storage.getItem("cfg_data_settings") != null;
  }

  loadSettings(): GameSettings {
    const raw = this._storage.getItem("cfg_data_settings");
    if (!raw) return {};
    try { return JSON.parse(raw) as GameSettings; } catch { return {}; }
  }

  saveSettings(version: number | bigint, settings: GameSettings): void {
    this._storage.setItem("cfg_v_settings", String(version));
    this._storage.setItem("cfg_cv_settings", this._clientVersion);
    this._storage.setItem("cfg_data_settings", JSON.stringify(settings));
  }

  loadDefinitions(): EconomyDefinitions | null {
    const b64 = this._storage.getItem("cfg_data_definitions");
    if (!b64) return null;
    try {
      this._codec.beginDecoding(base64ToBytes(b64));
      return this._codec.decodeObject() as EconomyDefinitions | null;
    } catch {
      return null;
    }
  }

  saveDefinitions(version: bigint, defs: EconomyDefinitions): void {
    this._codec.beginEncoding();
    this._codec.encodeObject(defs);
    this._storage.setItem("cfg_v_definitions", version.toString());
    this._storage.setItem("cfg_cv_definitions", this._clientVersion);
    this._storage.setItem("cfg_data_definitions", bytesToBase64(this._codec.getBuffer()));
  }

  clear(): void {
    for (const k of [
      "cfg_v_settings", "cfg_cv_settings", "cfg_data_settings",
      "cfg_v_definitions", "cfg_cv_definitions", "cfg_data_definitions",
    ]) {
      this._storage.removeItem(k);
    }
  }
}

function cleanUnique(src?: string[] | null): string[] {
  if (!src || src.length === 0) return [];
  const out: string[] = [];
  for (const s of src) {
    const u = s?.trim().replace(/\/+$/, "");
    if (u && !out.includes(u)) out.push(u);
  }
  return out;
}

function isLocalHost(host: string): boolean {
  const h = host.toLowerCase();
  return h.startsWith("localhost") || h.startsWith("127.0.0.1") || h.startsWith("192.168.") || h.startsWith("3.123.39.176");
}

function toWsUrl(hostOrUrl: string): string {
  if (hostOrUrl.startsWith("ws://") || hostOrUrl.startsWith("wss://")) {
    return hostOrUrl.endsWith("/api/websocket/connect") ? hostOrUrl : `${hostOrUrl.replace(/\/+$/, "")}/api/websocket/connect`;
  }
  if (hostOrUrl.startsWith("http://") || hostOrUrl.startsWith("https://")) {
    const isHttps = hostOrUrl.startsWith("https://");
    const stripped = hostOrUrl.replace(/^https?:\/\//, "").replace(/\/+$/, "");
    const scheme = isHttps && !isLocalHost(stripped) ? "wss" : "ws";
    return `${scheme}://${stripped}/api/websocket/connect`;
  }
  const isBrowserHttps = typeof globalThis.location !== "undefined" && globalThis.location?.protocol === "https:";
  const scheme = isBrowserHttps && !isLocalHost(hostOrUrl) ? "wss" : "ws";
  return `${scheme}://${hostOrUrl}/api/websocket/connect`;
}

// Canli gateway ve bootstrap seed defteri (prod ServerDirectory davranisi).
export class GatewayRing {
  private _gateways: string[] = [];
  private _index = 0;
  private _exhausted = false;

  constructor(private readonly _storage: IStorage) {
    this._gateways = this.loadList("__gateways__");
  }

  get gateways(): readonly string[] {
    return this._gateways;
  }

  get needsRefresh(): boolean {
    return this._exhausted || this._gateways.length === 0;
  }

  apply(gateways?: string[] | null, seeds?: string[] | null): void {
    const g = cleanUnique(gateways);
    if (g.length > 0) {
      this._gateways = g;
      this._index = 0;
      this._exhausted = false;
      this.saveList("__gateways__", g);
    }
    const s = cleanUnique(seeds);
    if (s.length > 0) this.saveList("__seeds__", s);
  }

  bootstrapUrls(cfg: ServerConfig): string[] {
    if (cfg.customServerUrl) return [cfg.customServerUrl.trim().replace(/\/+$/, "")];
    const list: string[] = [];
    for (const s of this.loadList("__seeds__")) {
      if (!list.includes(s)) list.push(s);
    }
    const remote = cfg.remoteUrl.trim().replace(/\/+$/, "");
    if (remote && !list.includes(remote)) list.push(remote);
    return list;
  }

  currentWsUrl(cfg: ServerConfig): string {
    if (cfg.customServerUrl) return toWsUrl(cfg.customServerUrl);
    if (this._gateways.length === 0 || this._index >= this._gateways.length) return toWsUrl(cfg.remoteUrl);
    return toWsUrl(this._gateways[this._index]);
  }

  // true = denenecek siradaki gateway var; false = liste tukendi.
  markUnreachable(url: string): boolean {
    if (this._gateways.length === 0 || this._index >= this._gateways.length) return false;
    if (toWsUrl(this._gateways[this._index]) !== url) return false;
    this._index++;
    if (this._index < this._gateways.length) return true;
    this._exhausted = true;
    return false;
  }

  clear(): void {
    this._gateways = [];
    this._index = 0;
    this._exhausted = false;
    this._storage.removeItem("__gateways__");
    this._storage.removeItem("__seeds__");
  }

  private loadList(key: string): string[] {
    const raw = this._storage.getItem(key);
    if (!raw) return [];
    try {
      const parsed = JSON.parse(raw);
      return Array.isArray(parsed) ? cleanUnique(parsed) : [];
    } catch {
      return [];
    }
  }

  private saveList(key: string, items: string[]): void {
    this._storage.setItem(key, JSON.stringify(items));
  }
}

export interface LoadSettingsResult {
  ok: boolean;
  fromCache: boolean;
  settings: GameSettings;
  serverTime?: number;
}

function fetchWithTimeout(fetchFn: FetchLike, url: string, timeoutMs: number): Promise<{ ok: boolean; status: number; text(): Promise<string> } | null> {
  return new Promise((resolve) => {
    let settled = false;
    const timer = setTimeout(() => {
      if (!settled) { settled = true; resolve(null); }
    }, timeoutMs);
    fetchFn(url).then(
      (res) => { if (!settled) { settled = true; clearTimeout(timer); resolve(res); } },
      () => { if (!settled) { settled = true; clearTimeout(timer); resolve(null); } },
    );
  });
}

// Prod Config.LoadGameSettingsAsync davranisi: seeds -> remoteUrl, 2 tur, 304 / settings:null -> cache.
export async function loadGameSettings(
  cfg: ServerConfig,
  cache: ConfigCache,
  ring: GatewayRing,
  opts: { fetchFn?: FetchLike; rounds?: number; timeoutMs?: number; retryDelayMs?: number } = {},
): Promise<LoadSettingsResult> {
  const fetchFn: FetchLike = opts.fetchFn ?? ((u) => globalThis.fetch(u));
  const rounds = opts.rounds ?? 2;
  const timeoutMs = opts.timeoutMs ?? 3_000;
  const retryDelayMs = opts.retryDelayMs ?? 1_000;
  const localVersion = cache.hasSettings() ? cache.getVersion("settings") : 0n;
  const urls = ring.bootstrapUrls(cfg);

  for (let round = 1; round <= rounds; round++) {
    for (const baseUrl of urls) {
      const uid = Math.random().toString(36).slice(2) + Date.now().toString(36);
      const url = `${baseUrl}/api/config/${cfg.gameId}/settings?version=${localVersion}&uid=${uid}&t=${Date.now()}`;
      const res = await fetchWithTimeout(fetchFn, url, timeoutMs);
      if (!res) continue;

      if (res.status === 304) {
        return { ok: true, fromCache: true, settings: cache.loadSettings() };
      }
      if (!res.ok) continue;

      try {
        const text = await res.text();
        if (!text) continue;
        const body = JSON.parse(text) as GameSettingsResponse;
        ring.apply(body.gateways, body.seeds);
        if (body.settings != null) {
          cache.saveSettings(body.version ?? localVersion, body.settings);
          return { ok: true, fromCache: false, settings: body.settings, serverTime: body.serverTime };
        }
        return { ok: true, fromCache: true, settings: cache.loadSettings(), serverTime: body.serverTime };
      } catch {
        continue;
      }
    }
    if (round < rounds && retryDelayMs > 0) {
      await new Promise((r) => setTimeout(r, retryDelayMs));
    }
  }

  return { ok: false, fromCache: true, settings: cache.loadSettings() };
}
