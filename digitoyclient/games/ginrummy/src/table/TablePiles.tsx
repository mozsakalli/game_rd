import { cardLabel } from "./ginRules.js";

export interface TablePilesProps {
  topDiscard: number | null;
  deckCount: number;
  canPickDiscard: boolean;
  canPickDeck: boolean;
  overDiscard: boolean;
  onDiscardPointerDown: (ev: PointerEvent) => void;
  onDeckPointerDown: (ev: PointerEvent) => void;
}

export function TablePiles({
  topDiscard,
  deckCount,
  canPickDiscard,
  canPickDeck,
  overDiscard,
  onDiscardPointerDown,
  onDeckPointerDown,
}: TablePilesProps) {
  const topCardView = topDiscard != null ? cardLabel(topDiscard) : null;

  return (
    <div class="row center tbl-piles">
      <div
        class={
          overDiscard
            ? "col center card-slot card-face drop-hot"
            : canPickDiscard && topCardView
              ? "col center card-slot card-face ready"
              : "col center card-slot card-face"
        }
        onPointerDown={onDiscardPointerDown}
      >
        {topCardView ? (
          <>
            <div class={topCardView.red ? "card-rank red" : "card-rank"}>{topCardView.rank}</div>
            <div class={topCardView.red ? "card-suit red" : "card-suit"}>{topCardView.suit}</div>
          </>
        ) : (
          <div class="muted">{overDiscard ? "DROP" : "Empty"}</div>
        )}
      </div>

      <div
        class={canPickDeck ? "col center card-slot card-back ready" : "col center card-slot card-back"}
        onPointerDown={onDeckPointerDown}
      >
        <div class="card-big">{deckCount}</div>
        <div class="muted">DECK</div>
      </div>
    </div>
  );
}
