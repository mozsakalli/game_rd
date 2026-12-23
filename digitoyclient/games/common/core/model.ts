import type {
  AccountSummary,
  EventExecutionResult,
  InventoryItem,
  PlayerState,
  SeatPreview,
  TableState,
} from "../protocol/models.g.js";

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

// InventoryItem uzerinde C#'taki gibi gercek `item.EffectiveAmount` getter'i tanimlar.
export function attachInventoryGetter(item: InventoryItem, nowMs: () => number): InventoryItem {
  Object.defineProperty(item, "EffectiveAmount", {
    get(): bigint {
      return computeEffectiveAmount(this as InventoryItem, Math.floor(nowMs() / 1000));
    },
    enumerable: true,
    configurable: true,
  });
  return item;
}

export function attachPlayerInventoryGetters(player: PlayerState | null, nowMs: () => number): void {
  if (!player?.Inventory) return;
  for (const item of Object.values(player.Inventory)) {
    if (item) attachInventoryGetter(item, nowMs);
  }
}

// EventExecutionResult icindeki envanter, event ve leaderboard patch'lerini player'a isler.
export function applyEventResultToPlayer(
  prev: PlayerState,
  res: EventExecutionResult,
  nowMs: () => number,
): PlayerState | null {
  let changed = false;
  let inventory = prev.Inventory;
  let eventStates = prev.EventStates;
  let leaderboardStates = prev.LeaderboardStates;

  if (res.InventoryUpdates) {
    const nextInv: Record<string, InventoryItem | null> = { ...(prev.Inventory ?? {}) };
    for (const [id, upd] of Object.entries(res.InventoryUpdates)) {
      if (!upd) continue;
      const cur = nextInv[id];
      const item: InventoryItem = {
        $type: "InventoryItem",
        Amount: upd.Amount ?? cur?.Amount ?? 0n,
        Rate: upd.Rate ?? cur?.Rate ?? 0,
        Time: upd.Time ?? cur?.Time ?? 0n,
        ResetTime: upd.ResetTime ?? cur?.ResetTime ?? 0n,
      };
      nextInv[id] = attachInventoryGetter(item, nowMs);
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

  if (!changed) return null;
  return {
    ...prev,
    Inventory: inventory,
    EventStates: eventStates,
    LeaderboardStates: leaderboardStates,
  };
}

// Sunucudan gelen full veya delta TableState paketini canli masa verisine merge eder.
export function mergeTableState(
  prev: TableState | null,
  delta: TableState | null | undefined,
): TableState | null {
  if (!delta || delta.TableId === 0) return null;

  const isNewTable = !prev || (delta.TableId != null && prev.TableId != null && delta.TableId !== prev.TableId);
  const base: TableState = isNewTable ? { $type: "TableState" } : { ...prev };

  const players = base.Players
    ? new Map<number, SeatPreview | null>(base.Players)
    : new Map<number, SeatPreview | null>();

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

  return {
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
}
