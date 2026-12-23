import { signal, type Signal } from "@preact/signals";
import { defaultStorage, type IStorage } from "./bootstrap.js";

// core.upm PlayerPrefsService ile birebir ayni storage key adlari (cihaz bazli kalici tercihler).
export const PREF_KEYS = {
  music: "music",
  sound: "sound",
  vibrate: "vibrate",
  gameRequests: "game_requests",
  friendRequest: "friend_request",
  tableChat: "table_chat",
  pushNotification: "push_notification",
} as const;

export type BoolPrefName = keyof typeof PREF_KEYS;

function readBool(storage: IStorage, key: string, defaultValue: boolean): boolean {
  const raw = storage.getItem(key);
  if (raw == null) return defaultValue;
  return raw === "1" || raw === "true";
}

export class PrefsStore {
  readonly music: Signal<boolean>;
  readonly sound: Signal<boolean>;
  readonly vibrate: Signal<boolean>;
  readonly gameRequests: Signal<boolean>;
  readonly friendRequest: Signal<boolean>;
  readonly tableChat: Signal<boolean>;
  readonly pushNotification: Signal<boolean>;

  private readonly _storage: IStorage;

  constructor(storage: IStorage = defaultStorage()) {
    this._storage = storage;
    this.music = signal(readBool(storage, PREF_KEYS.music, true));
    this.sound = signal(readBool(storage, PREF_KEYS.sound, true));
    this.vibrate = signal(readBool(storage, PREF_KEYS.vibrate, true));
    this.gameRequests = signal(readBool(storage, PREF_KEYS.gameRequests, true));
    this.friendRequest = signal(readBool(storage, PREF_KEYS.friendRequest, true));
    this.tableChat = signal(readBool(storage, PREF_KEYS.tableChat, true));
    this.pushNotification = signal(readBool(storage, PREF_KEYS.pushNotification, true));
  }

  set(name: BoolPrefName, value: boolean): void {
    const sig = this[name];
    if (sig.value === value) return;
    sig.value = value;
    this._storage.setItem(PREF_KEYS[name], value ? "1" : "0");
  }

  toggle(name: BoolPrefName): boolean {
    const next = !this[name].value;
    this.set(name, next);
    return next;
  }
}

export const prefs = new PrefsStore();
