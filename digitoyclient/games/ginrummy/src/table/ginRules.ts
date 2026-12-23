import { TablePhase } from "@digitoy/common/protocol";

export const SUITS = ["H", "D", "C", "S"] as const;
export const RANKS = ["A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K"] as const;
export const DISCARD_PILE_KEY = -1;
export const CARD_W = 114;

export interface CardLabelInfo {
  rank: string;
  suit: string;
  red: boolean;
}

export interface DragUiState {
  kind: "hand" | "deck" | "discard";
  card: number;
  fromIdx: number;
  insertIdx: number;
  overDiscard: boolean;
  overHand: boolean;
}

export function cardLabel(card: number): CardLabelInfo {
  if (card >= 52) return { rank: "JOK", suit: "*", red: true };
  const suitIdx = Math.floor(card / 13) & 3;
  const rankIdx = card % 13;
  return {
    rank: RANKS[rankIdx] ?? "?",
    suit: SUITS[suitIdx] ?? "?",
    red: suitIdx === 0 || suitIdx === 1,
  };
}

export function phaseName(phase: TablePhase | undefined): string {
  switch (phase) {
    case TablePhase.Waiting: return "Waiting...";
    case TablePhase.Starting: return "Starting...";
    case TablePhase.Dealing: return "Dealing...";
    case TablePhase.Playing: return "Playing";
    case TablePhase.Finishing: return "Finishing...";
    case TablePhase.RoundOver: return "Round Over";
    case TablePhase.GameOver: return "Game Over";
    default: return "Table";
  }
}

export function handSlotPose(slotIdx: number, totalSlots: number, vpW: number, vpH: number): { x: number; y: number; rot: number } {
  const stepX = totalSlots > 10 ? 82 : 88;
  const mid = (totalSlots - 1) * 0.5;
  const off = slotIdx - mid;
  return {
    x: Math.round(vpW * 0.5 + off * stepX - CARD_W * 0.5),
    y: Math.round(vpH - 184 + off * off * 1.4),
    rot: Math.round(off * 1.3 * 10) / 10,
  };
}

export function xToInsertIndex(lx: number, totalSlots: number, vpW: number): number {
  if (totalSlots <= 1) return 0;
  const stepX = totalSlots > 10 ? 82 : 88;
  const mid = (totalSlots - 1) * 0.5;
  const raw = Math.round((lx - vpW * 0.5) / stepX + mid);
  return Math.max(0, Math.min(totalSlots - 1, raw));
}

export function shiftSlot(idx: number, fromIdx: number, insertIdx: number): number {
  if (fromIdx < insertIdx && idx > fromIdx && idx <= insertIdx) return idx - 1;
  if (fromIdx > insertIdx && idx >= insertIdx && idx < fromIdx) return idx + 1;
  return idx;
}
