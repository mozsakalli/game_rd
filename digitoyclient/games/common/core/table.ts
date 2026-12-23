import type { DigitoyClient } from "./DigitoyClient.js";
import {
  Endpoint,
  ErrorCode,
  GameAction,
  type FlagQuery,
  type GameActionRequest,
  type GameActionResult,
  type SeatPreview,
  type TableState,
} from "../protocol/models.g.js";

export interface PlayNowOptions {
  bet?: bigint;
  minBet?: bigint;
  maxBet?: bigint;
  queries?: FlagQuery[];
  source?: string;
}

export function isActionOk(res: GameActionResult | null | undefined): boolean {
  return res != null && (res.Error == null || res.Error === ErrorCode.None);
}

// Tum Digitoy board oyunlarinda ortak masaya giris (Endpoint.TablePlayNow).
export async function playNow(
  client: DigitoyClient,
  opts: PlayNowOptions = {},
): Promise<GameActionResult | null> {
  const req: GameActionRequest = {
    $type: "GameActionRequest",
    Action: GameAction.PlayNow,
    Bet: opts.bet ?? null,
    MinBet: opts.minBet ?? null,
    MaxBet: opts.maxBet ?? null,
    Queries: opts.queries ?? null,
    Source: opts.source ?? null,
  };
  const res = await client.send<GameActionResult>(Endpoint.TablePlayNow, req);
  if (res && isActionOk(res) && res.TableState) {
    client.model.applyTableState(res.TableState);
  }
  return res;
}

export async function leaveTable(client: DigitoyClient): Promise<GameActionResult | null> {
  const req: GameActionRequest = {
    $type: "GameActionRequest",
    Action: GameAction.LeaveTable,
    TableId: client.model.table.value?.TableId ?? null,
  };
  const res = await client.send<GameActionResult>(Endpoint.TableLeave, req);
  client.model.applyTableState(null);
  return res;
}

export async function sendTableAction(
  client: DigitoyClient,
  action: GameAction,
  params?: bigint[],
): Promise<GameActionResult | null> {
  const req: GameActionRequest = {
    $type: "GameActionRequest",
    Action: action,
    TableId: client.model.table.value?.TableId ?? null,
    Params: params ?? null,
  };
  const res = await client.send<GameActionResult>(Endpoint.TableAction, req);
  if (res && isActionOk(res) && res.TableState) {
    client.model.applyTableState(res.TableState);
  }
  return res;
}

export function findMySeat(
  table: TableState | null | undefined,
  myPlayerId: bigint | null | undefined,
): { pos: number; seat: SeatPreview } | null {
  if (!table?.Players || myPlayerId == null) return null;
  for (const [pos, seat] of table.Players.entries()) {
    if (seat && seat.PlayerId === myPlayerId) return { pos, seat };
  }
  return null;
}
