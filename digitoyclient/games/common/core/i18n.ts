import { signal, type Signal } from "@preact/signals";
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

const DEFAULT_EN: LocaleDict = {
  "net.reconnecting": "Reconnecting...",
  "net.attempt": "Attempt {0}/{1}",
  "net.lost_title": "Connection Lost",
  "net.lost_body": "Please check your internet connection.",
  "net.reconnect": "Reconnect",
  "net.session_ended": "Session Ended",
  "net.back_to_login": "Back to Login",
  "auth.conflict_title": "Choose Account",
  "auth.conflict_body": "Another account is linked to this login. Choose which account to keep.",
  "auth.conflict_current": "Current Device",
  "auth.conflict_target": "Linked Account",
  "auth.conflict_keep": "Keep This",
  "auth.banned_title": "Account Suspended",
  "auth.banned_permanent": "This account has been permanently suspended.",
  "auth.banned_until": "Suspended for {0}.",
  "app.maintenance_title": "Under Maintenance",
  "app.maintenance_body": "Servers are currently under maintenance. Please try again shortly.",
  "app.update_title": "Update Available",
  "app.update_force_body": "A new version is required to continue.",
  "app.update_soft_body": "A newer version is available.",
  "app.update_now": "Update",
  "app.later": "Later",
  "err.no_internet": "No internet connection.",
  "err.unauthorized": "Session expired. Please sign in again.",
  "err.banned": "Account is suspended.",
  "err.insufficient": "Not enough balance.",
  "err.invalid_nick": "Invalid nickname.",
  "err.too_many_requests": "Too many requests. Please wait.",
  "err.unknown": "Something went wrong ({0}).",
  "ui.close": "Close",
  "ui.loading": "Loading...",
  "ui.empty": "No data",
  "ui.on": "ON",
  "ui.off": "OFF",
  "lb.title": "Leaderboard",
  "lb.my_rank": "Your Rank: #{0} / {1}",
  "lb.ends_in": "Ends in {0}",
  "settings.title": "Settings",
  "settings.music": "Music",
  "settings.sound": "Sound Effects",
  "settings.vibrate": "Vibration",
  "settings.language": "Language",
  "settings.logout": "Log Out",
};

const DEFAULT_TR: LocaleDict = {
  "net.reconnecting": "Yeniden bağlanılıyor...",
  "net.attempt": "Deneme {0}/{1}",
  "net.lost_title": "Bağlantı Koptu",
  "net.lost_body": "Lütfen internet bağlantınızı kontrol edin.",
  "net.reconnect": "Tekrar Bağlan",
  "net.session_ended": "Oturum Sonlandı",
  "net.back_to_login": "Giriş Ekranına Dön",
  "auth.conflict_title": "Hesap Seç",
  "auth.conflict_body": "Bu giriş başka bir hesaba bağlı. Hangi hesabı tutmak istersiniz?",
  "auth.conflict_current": "Mevcut Cihaz",
  "auth.conflict_target": "Bağlı Hesap",
  "auth.conflict_keep": "Bunu Seç",
  "auth.banned_title": "Hesap Askıya Alındı",
  "auth.banned_permanent": "Bu hesap kalıcı olarak askıya alınmıştır.",
  "auth.banned_until": "Kalan süre: {0}.",
  "app.maintenance_title": "Bakım Modu",
  "app.maintenance_body": "Sunucular bakımdadır. Lütfen kısa süre sonra tekrar deneyin.",
  "app.update_title": "Güncelleme Mevcut",
  "app.update_force_body": "Devam etmek için yeni sürümü yüklemeniz gerekiyor.",
  "app.update_soft_body": "Yeni bir sürüm mevcut.",
  "app.update_now": "Güncelle",
  "app.later": "Daha Sonra",
  "err.no_internet": "İnternet bağlantısı yok.",
  "err.unauthorized": "Oturum süresi doldu. Lütfen tekrar giriş yapın.",
  "err.banned": "Hesap askıya alınmış.",
  "err.insufficient": "Yetersiz bakiye.",
  "err.invalid_nick": "Geçersiz kullanıcı adı.",
  "err.too_many_requests": "Çok fazla istek. Lütfen bekleyin.",
  "err.unknown": "Bir hata oluştu ({0}).",
  "ui.close": "Kapat",
  "ui.loading": "Yükleniyor...",
  "ui.empty": "Veri yok",
  "ui.on": "AÇIK",
  "ui.off": "KAPALI",
  "lb.title": "Liderlik Tablosu",
  "lb.my_rank": "Sıranız: #{0} / {1}",
  "lb.ends_in": "Kalan süre: {0}",
  "settings.title": "Ayarlar",
  "settings.music": "Müzik",
  "settings.sound": "Ses Efektleri",
  "settings.vibrate": "Titreşim",
  "settings.language": "Dil",
  "settings.logout": "Çıkış Yap",
};

const ERROR_KEYS: Partial<Record<ErrorCode, string>> = {
  [ErrorCode.NoInternet]: "err.no_internet",
  [ErrorCode.Unauthorized]: "err.unauthorized",
  [ErrorCode.Banned]: "err.banned",
  [ErrorCode.InsufficientItems]: "err.insufficient",
  [ErrorCode.InvalidNick]: "err.invalid_nick",
  [ErrorCode.TooManyRequests]: "err.too_many_requests",
};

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

export class I18n {
  readonly locale: Signal<string>;
  private readonly _dicts = new Map<string, LocaleDict>();
  private readonly _fallback: string;
  private readonly _storage: IStorage;

  constructor(initialLocale?: string, fallback = "en", storage: IStorage = defaultStorage()) {
    this._fallback = fallback.toLowerCase();
    this._storage = storage;
    this._dicts.set("en", { ...DEFAULT_EN });
    this._dicts.set("tr", { ...DEFAULT_TR });

    const saved = storage.getItem(LANGUAGE_STORAGE_KEY)?.trim().toLowerCase();
    const resolved = (initialLocale?.trim().toLowerCase()) || saved || detectDeviceLocale(this._fallback);
    this.locale = signal(resolved);
  }

  register(lang: string, entries: LocaleDict): void {
    const code = lang.toLowerCase();
    const cur = this._dicts.get(code) ?? {};
    this._dicts.set(code, { ...cur, ...entries });
  }

  setLocale(lang: string, persist = true): void {
    const code = lang.trim().toLowerCase();
    if (!code) return;
    this.locale.value = code;
    if (persist) this._storage.setItem(LANGUAGE_STORAGE_KEY, code);
  }

  t(key: string, params?: Record<string, string | number> | Array<string | number>): string {
    const lang = this.locale.value;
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
    if (code == null || code === ErrorCode.None) return "";
    const k = ERROR_KEYS[code];
    return k ? this.t(k) : this.t("err.unknown", [code]);
  }
}

export const i18n = new I18n();
