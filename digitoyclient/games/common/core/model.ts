import { signal, type Signal } from "@preact/signals";
import type {
  AccountSummary,
  AuthResult,
  CloseReason,
  ConfigKey,
  ConfigResult,
  EconomyDefinitions,
  ErrorCode,
  EventExecutionResult,
  InventoryItem,
  PlayerState,
  SeatPreview,
  TableState,
} from "../protocol/models.g.js";
import type { GameSettings } from "./bootstrap.js";

export type ConnectionState = "idle" | "connecting" | "healthy" | "reconnecting" | "dead" | "killed";
export type LoginStep = "idle" | "auth" | "loading" | "ready";
export type LoginType = "guest" | "facebook" | "apple" | "instantGame";

export interface AccountConflictInfo {
  type: LoginType;
  current: AccountSummary | null;
  target: AccountSummary | null;
}

export interface ReconnectProgress {
  attempt: number;
  maxAttempts: number;
}

// C# M.InventoryItem.EffectiveAmount ile birebir hesaplama (wire'da read-only oldugu icin gelmez).
export function computeEffectiveAmount(item: InventoryItem | null | undefined, nowSec: number): bigint {
  if (!item) return 0n;
  const amount = item.Amount ?? 0n;
  const rate = item.Rate ?? 0;
  const time = item.Time ?? 0n;
  if (rate === 0 || time === 0n) return amount;
  const elapsed = nowSec - Number(time);
  const val = Math.trunc(Number(amount) + rate * elapsed);
  return val > 0 ? BigInt(val) : 0n;
}

// Sunucu verisinin istemci tarafindaki dogrudan, tek reaktif kopyasi.
// Full gelince yerine konur, patch gelince merge edilir; optimistic aksiyon dogrudan burayi gunceller.
export class AppModel {
  readonly connection: Signal<ConnectionState> = signal<ConnectionState>("idle");
  readonly loginStep: Signal<LoginStep> = signal<LoginStep>("idle");
  readonly isSessionReady: Signal<boolean> = signal<boolean>(false);
  readonly disconnectReason: Signal<CloseReason | null> = signal<CloseReason | null>(null);
  readonly reconnectProgress: Signal<ReconnectProgress | null> = signal<ReconnectProgress | null>(null);
  readonly lastError: Signal<ErrorCode | null> = signal<ErrorCode | null>(null);

  readonly settings: Signal<GameSettings | null> = signal<GameSettings | null>(null);
  readonly definitions: Signal<EconomyDefinitions | null> = signal<EconomyDefinitions | null>(null);
  readonly remoteConfig: Signal<string | null> = signal<string | null>(null);

  readonly auth: Signal<AuthResult | null> = signal<AuthResult | null>(null);
  readonly conflict: Signal<AccountConflictInfo | null> = signal<AccountConflictInfo | null>(null);
  readonly player: Signal<PlayerState | null> = signal<PlayerState | null>(null);
  readonly table: Signal<TableState | null> = signal<TableState | null>(null);
  readonly configs: Signal<ReadonlyMap<ConfigKey, ConfigResult>> = signal<ReadonlyMap<ConfigKey, ConfigResult>>(new Map());

  // serverNow() = Date.now() + serverTimeOffsetMs
  serverTimeOffsetMs = 0;

  serverNow(): number {
    return Date.now() + this.serverTimeOffsetMs;
  }

  syncServerTime(serverTime: bigint | number | null | undefined): void {
    if (serverTime == null) return;
    const raw = typeof serverTime === "bigint" ? Number(serverTime) : serverTime;
    if (!(raw > 0)) return;
    // PlayerState.ServerTime sunucudan Unix saniye (10 hane) gelir; ms gelirse oldugu gibi al.
    const ms = raw < 1e11 ? raw * 1000 : raw;
    this.serverTimeOffsetMs = ms - Date.now();
  }

  setPlayer(next: PlayerState | null): PlayerState | null {
    const prev = this.player.value;
    if (next?.ServerTime) this.syncServerTime(next.ServerTime);
    this.player.value = next;
    return prev;
  }

  // Yeni sig kopya atar -> yalniz model.player okuyan Preact bilesenleri otomatik guncellenir.
  patchPlayer(patch: Partial<PlayerState>): PlayerState | null {
    const prev = this.player.value;
    if (!prev) return null;
    if (patch.ServerTime) this.syncServerTime(patch.ServerTime);
    this.player.value = { ...prev, ...patch };
    return prev;
  }

  // EventExecutionResult icindeki envanter, event ve leaderboard patch'lerini dogrudan player'a isler.
  applyEventResult(res: EventExecutionResult): PlayerState | null {
    const prev = this.player.value;
    if (!prev) return null;

    let changed = false;
    let inventory = prev.Inventory;
    let eventStates = prev.EventStates;
    let leaderboardStates = prev.LeaderboardStates;

    if (res.InventoryUpdates) {
      const nextInv: Record<string, InventoryItem | null> = { ...(prev.Inventory ?? {}) };
      for (const [id, upd] of Object.entries(res.InventoryUpdates)) {
        if (!upd) continue;
        const cur = nextInv[id];
        nextInv[id] = {
          $type: "InventoryItem",
          Amount: upd.Amount ?? cur?.Amount ?? 0n,
          Rate: upd.Rate ?? cur?.Rate ?? 0,
          Time: upd.Time ?? cur?.Time ?? 0n,
          ResetTime: upd.ResetTime ?? cur?.ResetTime ?? 0n,
        };
        changed = true;
      }
      inventory = nextInv;
    }

    if (res.EventStateUpdates) {
      eventStates = { ...(prev.EventStates ?? {}), ...res.EventStateUpdates };
      changed = true;
    }

    if (res.LeaderboardUpdates) {
      leaderboardStates = { ...(prev.LeaderboardStates ?? {}), ...res.LeaderboardUpdates };
      changed = true;
    }

    if (!changed) return prev;
    this.player.value = {
      ...prev,
      Inventory: inventory,
      EventStates: eventStates,
      LeaderboardStates: leaderboardStates,
    };
    return prev;
  }

  setConfig(key: ConfigKey, result: ConfigResult): void {
    const next = new Map(this.configs.value);
    next.set(key, result);
    this.configs.value = next;
  }

  getConfig(key: ConfigKey): ConfigResult | undefined {
    return this.configs.value.get(key);
  }

  getItemAmount(itemId: string): bigint {
    const item = this.player.value?.Inventory?.[itemId];
    return computeEffectiveAmount(item, Math.floor(this.serverNow() / 1000));
  }

  // Sunucudan gelen full veya delta TableState paketini canli masa modeline merge eder.
  applyTableState(delta: TableState | null | undefined): TableState | null {
    if (!delta || delta.TableId === 0) {
      this.table.value = null;
      return null;
    }
    if (delta.ServerTime) this.syncServerTime(delta.ServerTime);

    const prev = this.table.value;
    const isNewTable = !prev || (delta.TableId != null && prev.TableId != null && delta.TableId !== prev.TableId);
    const base: TableState = isNewTable ? { $type: "TableState" } : { ...prev };

    // Koltuk bazinda (Players Map) alan-alan merge
    let players = base.Players ? new Map<number, SeatPreview | null>(base.Players) : new Map<number, SeatPreview | null>();
    if (delta.Players) {
      for (const [pos, seat] of delta.Players.entries()) {
        if (!seat) {
          players.delete(pos);
          continue;
        }
        const cur = players.get(pos);
        players.set(pos, cur ? {
          ...cur,
          PlayerId: seat.PlayerId !== undefined && seat.PlayerId !== null ? seat.PlayerId : cur.PlayerId,
          FacebookId: seat.FacebookId !== undefined && seat.FacebookId !== null ? seat.FacebookId : cur.FacebookId,
          Nick: seat.Nick !== undefined && seat.Nick !== null ? seat.Nick : cur.Nick,
          Stats: seat.Stats !== undefined && seat.Stats !== null ? seat.Stats : cur.Stats,
          Balance: seat.Balance !== undefined && seat.Balance !== null ? seat.Balance : cur.Balance,
          Hand: seat.Hand !== undefined && seat.Hand !== null ? seat.Hand : cur.Hand,
          LastMove: seat.LastMove !== undefined && seat.LastMove !== null ? seat.LastMove : cur.LastMove,
          Score: seat.Score !== undefined && seat.Score !== null ? seat.Score : cur.Score,
          Position: seat.Position !== undefined ? seat.Position : cur.Position,
        } : { ...seat, Position: seat.Position ?? pos });
      }
    }

    const next: TableState = {
      ...base,
      TableId: delta.TableId ?? base.TableId,
      GameId: delta.GameId ?? base.GameId,
      TurnNo: delta.TurnNo ?? base.TurnNo,
      TurnOwner: delta.TurnOwner ?? base.TurnOwner,
      Phase: delta.Phase !== undefined && delta.Phase !== 0 ? delta.Phase : base.Phase,
      SubPhase: delta.SubPhase !== undefined && delta.SubPhase !== 0 ? delta.SubPhase : base.SubPhase,
      Players: players,
      Spectators: delta.Spectators ?? base.Spectators,
      Deck: delta.Deck ?? base.Deck,
      DeckCount: delta.DeckCount ?? base.DeckCount,
      DeckLastNo: delta.DeckLastNo ?? base.DeckLastNo,
      Discards: delta.Discards ?? base.Discards,
      Flags: delta.Flags ?? base.Flags,
      Bet: delta.Bet ?? base.Bet,
      Jackpot: delta.Jackpot ?? base.Jackpot,
      Action: delta.Action ?? base.Action,
      ServerTime: delta.ServerTime ?? base.ServerTime,
      TimeoutAt: delta.TimeoutAt !== undefined ? delta.TimeoutAt : base.TimeoutAt,
      GameEndsAt: delta.GameEndsAt !== undefined ? delta.GameEndsAt : base.GameEndsAt,
      PluginState: delta.PluginState ?? base.PluginState,
      Results: delta.Results ?? base.Results,
    };
    this.table.value = next;
    return next;
  }

  reset(): void {
    this.isSessionReady.value = false;
    this.loginStep.value = "idle";
    this.disconnectReason.value = null;
    this.reconnectProgress.value = null;
    this.lastError.value = null;
    this.auth.value = null;
    this.conflict.value = null;
    this.player.value = null;
    this.table.value = null;
    this.definitions.value = null;
    this.remoteConfig.value = null;
    this.configs.value = new Map();
    this.serverTimeOffsetMs = 0;
  }
}
