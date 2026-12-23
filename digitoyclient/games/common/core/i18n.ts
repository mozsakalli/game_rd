import { ErrorCode } from "../protocol/models.g.js";
import { defaultStorage, type IStorage } from "./bootstrap.js";

export type LocaleDict = Record<string, string>;

// core.upm PlayerPrefsService.Language ile birebir ayni storage key
export const LANGUAGE_STORAGE_KEY = "language";

// Standart Web navigator.language (native digitoyclient'ta da dolu) -> "tr-TR" -> "tr"
export function detectDeviceLocale(fallback = "en"): string {
  const nav = (globalThis as { navigator?: { language?: string; languages?: readonly string[] } }).navigator;
  const raw = nav?.language || nav?.languages?.[0];
  if (!raw || typeof raw !== "string") return fallback;
  const code = raw.trim().toLowerCase().split(/[-_]/)[0];
  return code || fallback;
}

const ERROR_KEYS: Partial<Record<ErrorCode, string>> = {
  [ErrorCode.NoInternet]: "err.no_internet",
  [ErrorCode.Unauthorized]: "err.unauthorized",
  [ErrorCode.Banned]: "err.banned",
  [ErrorCode.InsufficientItems]: "err.insufficient",
  [ErrorCode.InvalidNick]: "err.invalid_nick",
  [ErrorCode.TooManyRequests]: "err.too_many_requests",
};

export function errorKey(code: ErrorCode | null | undefined): string {
  if (code == null || code === ErrorCode.None) return "";
  return ERROR_KEYS[code] ?? "err.unknown";
}

export function formatCompact(value: bigint | number): string {
  const neg = typeof value === "bigint" ? value < 0n : value < 0;
  const n = typeof value === "bigint" ? Number(neg ? -value : value) : Math.abs(value);
  const sign = neg ? "-" : "";
  if (n >= 1_000_000_000) return `${sign}${trimDec(n / 1_000_000_000)}B`;
  if (n >= 1_000_000) return `${sign}${trimDec(n / 1_000_000)}M`;
  if (n >= 10_000) return `${sign}${trimDec(n / 1_000)}K`;
  return `${sign}${Math.floor(n)}`;
}

function trimDec(v: number): string {
  const s = v >= 100 ? v.toFixed(0) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
  return s.replace(/\.0+$/, "").replace(/(\.\d*[1-9])0+$/, "$1");
}

export function formatDuration(ms: number): string {
  const totalSec = Math.max(0, Math.floor(ms / 1000));
  const days = Math.floor(totalSec / 86400);
  const hours = Math.floor((totalSec % 86400) / 3600);
  const mins = Math.floor((totalSec % 3600) / 60);
  const secs = totalSec % 60;
  if (days > 0) return `${days}d ${hours}h`;
  if (hours > 0) return `${hours}h ${mins}m`;
  return `${String(mins).padStart(2, "0")}:${String(secs).padStart(2, "0")}`;
}

export interface I18nOptions {
  initialLocale?: string;
  fallback?: string;
  storage?: IStorage;
  onChange?: (locale: string) => void;
}

// Dil secimi, cihaz dili tespiti, kalicilik ve metin formatlama mekanizmasi.
// Metin tablolarini oyun kendi tarafinda register(lang, dict) ile yukler.
export class I18n {
  locale: string;
  private readonly _dicts = new Map<string, LocaleDict>();
  private readonly _fallback: string;
  private readonly _storage: IStorage;
  private readonly _onChange?: (locale: string) => void;

  constructor(opts: I18nOptions = {}) {
    this._fallback = (opts.fallback ?? "en").toLowerCase();
    this._storage = opts.storage ?? defaultStorage();
    this._onChange = opts.onChange;

    const saved = this._storage.getItem(LANGUAGE_STORAGE_KEY)?.trim().toLowerCase();
    this.locale = (opts.initialLocale?.trim().toLowerCase()) || saved || detectDeviceLocale(this._fallback);
  }

  register(lang: string, entries: LocaleDict): void {
    const code = lang.toLowerCase();
    const cur = this._dicts.get(code) ?? {};
    this._dicts.set(code, { ...cur, ...entries });
  }

  setLocale(lang: string, persist = true): void {
    const code = lang.trim().toLowerCase();
    if (!code) return;
    const changed = this.locale !== code;
    this.locale = code;
    if (persist) this._storage.setItem(LANGUAGE_STORAGE_KEY, code);
    if (changed) this._onChange?.(code);
  }

  t(key: string, params?: Record<string, string | number> | Array<string | number>): string {
    const lang = this.locale;
    let tpl = this._dicts.get(lang)?.[key] ?? this._dicts.get(this._fallback)?.[key] ?? key;
    if (!params) return tpl;
    if (Array.isArray(params)) {
      for (let i = 0; i < params.length; i++) {
        tpl = tpl.replaceAll(`{${i}}`, String(params[i]));
      }
      return tpl;
    }
    for (const [k, v] of Object.entries(params)) {
      tpl = tpl.replaceAll(`{${k}}`, String(v));
    }
    return tpl;
  }

  errorText(code: ErrorCode | null | undefined): string {
    const k = errorKey(code);
    if (!k) return "";
    return k === "err.unknown" ? this.t(k, [code as number]) : this.t(k);
  }
}
