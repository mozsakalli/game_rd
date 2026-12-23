import { useEffect, useState } from "preact/hooks";
import {
  fetchLeaderboard,
  formatCompact,
  formatDuration,
  getLeaderboards,
  i18n,
  type DigitoyClient,
  type I18n,
} from "../core/index.js";
import type { LeaderboardResult } from "../protocol/models.g.js";

export interface LeaderboardDialogProps {
  client: DigitoyClient;
  onClose: () => void;
  locale?: I18n;
  initialId?: string;
  topCount?: number;
}

// Tum Digitoy board oyunlarinda ortak canli Liderlik Tablosu diyalogu.
export function LeaderboardDialog({
  client,
  onClose,
  locale = i18n,
  initialId,
  topCount = 50,
}: LeaderboardDialogProps) {
  const boards = getLeaderboards(client.model.definitions.value);
  const [activeId, setActiveId] = useState<string>(initialId || boards[0]?.Id || "");
  const [result, setResult] = useState<LeaderboardResult | null>(null);
  const [loading, setLoading] = useState<boolean>(false);

  const myId = client.model.player.value?.PlayerId ?? 0n;

  useEffect(() => {
    if (!activeId) return;
    let alive = true;
    setLoading(true);
    void fetchLeaderboard(client, activeId, topCount, 5).then((res) => {
      if (!alive) return;
      setResult(res);
      setLoading(false);
    });
    return () => { alive = false; };
  }, [client, activeId, topCount]);

  const players = (result?.Players ?? []).filter((p): p is NonNullable<typeof p> => p != null);
  const nextAt = result?.NextAt ?? 0n;
  // Kalici leaderboard'larda sunucu NextAt = long.MaxValue gonderir; 2100 yili ustunu gosterme.
  const hasCycleEnd = nextAt > 0n && nextAt < 4_102_444_800n;
  const remainingMs = hasCycleEnd ? Math.max(0, Number(nextAt) * 1000 - client.model.serverNow()) : 0;

  return (
    <div class="panel col dialog-box">
      <div class="row dialog-header">
        <h2>{locale.t("lb.title")}</h2>
        <button class="sm ghost" onClick={onClose}>{locale.t("ui.close")}</button>
      </div>

      {boards.length > 1 && (
        <div class="row dialog-tabs">
          {boards.map((b) => {
            const bid = b.Id ?? "";
            return (
              <button
                key={bid}
                class={bid === activeId ? "sm primary" : "sm secondary"}
                onClick={() => setActiveId(bid)}
              >
                {bid}
              </button>
            );
          })}
        </div>
      )}

      <div class="row dialog-meta">
        <div class="muted">
          {result?.MyRank ? locale.t("lb.my_rank", [result.MyRank, result.TotalPlayers ?? 0]) : ""}
        </div>
        <div class="muted">
          {remainingMs > 0 ? locale.t("lb.ends_in", [formatDuration(remainingMs)]) : ""}
        </div>
      </div>

      <div class="col dialog-list">
        {loading ? (
          <div class="muted">{locale.t("ui.loading")}</div>
        ) : players.length === 0 ? (
          <div class="muted">{locale.t("ui.empty")}</div>
        ) : (
          players.map((p, idx) => {
            const isMe = p.PlayerId != null && p.PlayerId === myId;
            const rank = p.Rank ?? (idx + 1);
            return (
              <div class={isMe ? "row dialog-row me" : "row dialog-row"} key={String(p.PlayerId ?? idx)}>
                <div class="row dialog-row-left">
                  <div class="dialog-rank">#{rank}</div>
                  <div>{p.Nick || `Player ${String(p.PlayerId ?? 0n)}`}</div>
                </div>
                <div class="dialog-score">{formatCompact(p.Score ?? 0n)}</div>
              </div>
            );
          })
        )}
      </div>
    </div>
  );
}
