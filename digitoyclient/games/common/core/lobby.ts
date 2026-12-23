import type { DigitoyClient } from "./DigitoyClient.js";
import {
  Endpoint,
  type EconomyDefinitions,
  type Event as EconomyEvent,
  type Leaderboard,
  type LeaderboardRequest,
  type LeaderboardResult,
  type OnlineStatsRequest,
  type OnlineStatsResponse,
  type OnlineStatsSubscribeRequest,
  type TableListRequest,
  type TableListResponse,
} from "../protocol/models.g.js";

export interface LobbyRoomInfo {
  id: string;
  lobbyId: number;
  title: string;
  description: string;
  event: EconomyEvent;
  entryCurrency: string;
  entryAmount: bigint;
  minBet: bigint;
}

function parseBigIntParam(val: string | null | undefined): bigint {
  if (!val) return 0n;
  const clean = val.trim();
  if (!clean) return 0n;
  try { return BigInt(Math.trunc(Number(clean))); } catch { return 0n; }
}

// Definitions.Events icinden "lobby" etiketli gercek odalari cikarir (Entry'ye gore sirali).
export function getLobbyRooms(defs: EconomyDefinitions | null | undefined): LobbyRoomInfo[] {
  if (!defs?.Events) return [];
  const rooms: LobbyRoomInfo[] = [];
  for (const [id, ev] of Object.entries(defs.Events)) {
    if (!ev) continue;
    const hasLobbyTag = ev.Tags?.some((t) => t?.toLowerCase() === "lobby") ?? false;
    const isLobby = hasLobbyTag || id.startsWith("lobby_") || id.startsWith("lobby:");
    if (!isLobby) continue;

    let entryCurrency = "coin";
    let entryAmount = parseBigIntParam(ev.Params?.entry);
    const minBet = parseBigIntParam(ev.Params?.minBet);
    if (entryAmount === 0n) {
      const firstCost = ev.Cost?.[0];
      if (firstCost) {
        const pair = Object.entries(firstCost)[0];
        if (pair) {
          entryCurrency = pair[0];
          entryAmount = pair[1];
        }
      }
    }
    const lobbyId = Number.parseInt(ev.Params?.id ?? ev.Params?.order ?? "0", 10) || 0;
    const title = ev.MetaData?.Title || ev.Params?.name || id;
    const description = ev.MetaData?.Description || "";
    rooms.push({ id, lobbyId, title, description, event: ev, entryCurrency, entryAmount, minBet });
  }
  rooms.sort((a, b) => (a.entryAmount !== b.entryAmount ? Number(a.entryAmount - b.entryAmount) : a.lobbyId - b.lobbyId));
  return rooms;
}

// Definitions.Leaderboards listesini doner (tum board oyunlarinda ortak).
export function getLeaderboards(defs: EconomyDefinitions | null | undefined): Leaderboard[] {
  if (!defs?.Leaderboards) return [];
  const list: Leaderboard[] = [];
  for (const [id, lb] of Object.entries(defs.Leaderboards)) {
    if (lb) list.push(lb.Id ? lb : { ...lb, Id: id });
  }
  return list;
}

export function fetchOnlineStats(client: DigitoyClient, bitCount = 0): Promise<OnlineStatsResponse | null> {
  const req: OnlineStatsRequest = { $type: "OnlineStatsRequest", BitCount: bitCount };
  return client.send<OnlineStatsResponse>(Endpoint.LobbyGetOnlineStats, req);
}

export function subscribeOnlineStats(client: DigitoyClient, intervalSeconds = 10, bitCount = 0): boolean {
  const req: OnlineStatsSubscribeRequest = {
    $type: "OnlineStatsSubscribeRequest",
    IntervalSeconds: intervalSeconds,
    BitCount: bitCount,
  };
  return client.fire(Endpoint.LobbySubscribeOnlineStats, req);
}

export function unsubscribeOnlineStats(client: DigitoyClient): boolean {
  return client.fire(Endpoint.LobbyUnsubscribeOnlineStats, null);
}

export function fetchLeaderboard(
  client: DigitoyClient,
  id: string,
  topCount = 50,
  aroundCount = 5,
): Promise<LeaderboardResult | null> {
  const req: LeaderboardRequest = {
    $type: "LeaderboardRequest",
    Id: id,
    TopCount: topCount,
    AroundCount: aroundCount,
  };
  return client.send<LeaderboardResult>(Endpoint.LeaderboardGet, req);
}

export function fetchTables(client: DigitoyClient, req: Partial<TableListRequest> = {}): Promise<TableListResponse | null> {
  const full: TableListRequest = { $type: "TableListRequest", Limit: 50, ...req };
  return client.send<TableListResponse>(Endpoint.LobbyGetTables, full);
}
