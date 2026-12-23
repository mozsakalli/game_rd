import type {
  EconomyDefinitions,
  InventoryItem,
  Item,
  PlayerState,
} from "../protocol/models.g.js";
import { computeEffectiveAmount } from "./model.js";

// core.upm TagKeys ile birebir ayni standart tag adlari.
export const TagKeys = {
  Main: "main",
  Currency: "currency",
  IAPProducts: "iap",
  Loyalty: "loyalty",
  Avatar: "avatar",
} as const;

export interface OwnedInventoryEntry {
  id: string;
  def: Item;
  item: InventoryItem;
  amount: bigint;
}

export interface InventorySource {
  readonly player: PlayerState | null;
  readonly definitions: EconomyDefinitions | null;
  serverNow(): number;
}

function hasAllTags(itemTags: (string | null)[] | null | undefined, required: readonly string[]): boolean {
  if (!itemTags || itemTags.length === 0 || required.length === 0) return false;
  for (const tag of required) {
    if (!itemTags.includes(tag)) return false;
  }
  return true;
}

// Oyuncunun envanteri ve ekonomi item tanimlari uzerinde sorgu katmani (core.upm PlayerService + ItemKeys paritesi).
export class Inventory {
  private readonly _src: InventorySource;
  private _mainCurrencyCache: string | null = null;
  private _mainCurrencyVersion: bigint | null = null;

  constructor(source: InventorySource) {
    this._src = source;
  }

  // Definitions.Items icinde hem "main" hem "currency" tag'ine sahip item id'si (definitions.Version bazli cache).
  get mainCurrency(): string | null {
    const defs = this._src.definitions;
    if (!defs?.Items) return null;

    const ver = defs.Version ?? 0n;
    if (this._mainCurrencyVersion === ver && this._mainCurrencyCache != null) {
      return this._mainCurrencyCache;
    }

    let found: string | null = null;
    for (const [id, item] of Object.entries(defs.Items)) {
      if (item && hasAllTags(item.Tags, [TagKeys.Main, TagKeys.Currency])) {
        found = id;
        break;
      }
    }
    this._mainCurrencyCache = found;
    this._mainCurrencyVersion = ver;
    return found;
  }

  // Ana para biriminin (main + currency) anlik bakiyesi.
  get balance(): bigint {
    const key = this.mainCurrency;
    return key ? this.get(key) : 0n;
  }

  // core.upm PlayerService.GetInventoryItem: ResetTime dolmussa item sifirlanir.
  getItem(itemId: string): InventoryItem | null {
    const item = this._src.player?.Inventory?.[itemId] ?? null;
    if (!item) return null;
    const nowSec = Math.floor(this._src.serverNow() / 1000);
    if (item.ResetTime != null && item.ResetTime > 0n && Number(item.ResetTime) <= nowSec) {
      item.Amount = 0n;
      item.ResetTime = 0n;
    }
    return item;
  }

  // Anlik efektif miktar (Rate + Time + ResetTime dahil).
  get(itemId: string): bigint {
    const item = this.getItem(itemId);
    if (!item) return 0n;
    return item.EffectiveAmount ?? computeEffectiveAmount(item, Math.floor(this._src.serverNow() / 1000));
  }

  has(itemId: string): boolean {
    return this.get(itemId) > 0n;
  }

  getDef(itemId: string): Item | null {
    return this._src.definitions?.Items?.[itemId] ?? null;
  }

  // Verilen tum tag'lere sahip item tanimlari (Id alani bos ise map key'i doldurulur).
  getDefsByTag(...tags: string[]): Item[] {
    const items = this._src.definitions?.Items;
    if (!items || tags.length === 0) return [];
    const out: Item[] = [];
    for (const [id, def] of Object.entries(items)) {
      if (def && hasAllTags(def.Tags, tags)) {
        out.push(def.Id ? def : { ...def, Id: id });
      }
    }
    return out;
  }

  // Verilen tum tag'lere sahip ve oyuncuda aktif olarak bulunan (EffectiveAmount > 0) item'lar.
  getOwnedByTag(...tags: string[]): OwnedInventoryEntry[] {
    const items = this._src.definitions?.Items;
    if (!items || !this._src.player?.Inventory || tags.length === 0) return [];
    const out: OwnedInventoryEntry[] = [];
    for (const [id, def] of Object.entries(items)) {
      if (!def || !hasAllTags(def.Tags, tags)) continue;
      const item = this.getItem(id);
      if (!item) continue;
      const amount = item.EffectiveAmount ?? computeEffectiveAmount(item, Math.floor(this._src.serverNow() / 1000));
      if (amount > 0n) {
        out.push({ id, def: def.Id ? def : { ...def, Id: id }, item, amount });
      }
    }
    return out;
  }

  invalidate(): void {
    this._mainCurrencyCache = null;
    this._mainCurrencyVersion = null;
  }
}
