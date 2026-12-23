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
  music: boolean;
  sound: boolean;
  vibrate: boolean;
  gameRequests: boolean;
  friendRequest: boolean;
  tableChat: boolean;
  pushNotification: boolean;

  private readonly _storage: IStorage;

  constructor(storage: IStorage = defaultStorage()) {
    this._storage = storage;
    this.music = readBool(storage, PREF_KEYS.music, true);
    this.sound = readBool(storage, PREF_KEYS.sound, true);
    this.vibrate = readBool(storage, PREF_KEYS.vibrate, true);
    this.gameRequests = readBool(storage, PREF_KEYS.gameRequests, true);
    this.friendRequest = readBool(storage, PREF_KEYS.friendRequest, true);
    this.tableChat = readBool(storage, PREF_KEYS.tableChat, true);
    this.pushNotification = readBool(storage, PREF_KEYS.pushNotification, true);
  }

  set(name: BoolPrefName, value: boolean): void {
    if (this[name] === value) return;
    this[name] = value;
    this._storage.setItem(PREF_KEYS[name], value ? "1" : "0");
  }

  toggle(name: BoolPrefName): boolean {
    const next = !this[name];
    this.set(name, next);
    return next;
  }
}
