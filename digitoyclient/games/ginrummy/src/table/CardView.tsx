import { cardLabel } from "./ginRules.js";

export function CardFaceContent({ card, tag }: { card: number; tag?: string }) {
  const v = cardLabel(card);
  return (
    <>
      <div class="col card-corner">
        <div class={v.red ? "card-rank red" : "card-rank"}>{v.rank}</div>
        <div class={v.red ? "card-suit-sm red" : "card-suit-sm"}>{v.suit}</div>
      </div>
      <div class={v.red ? "card-suit-big red" : "card-suit-big"}>{v.suit}</div>
      {tag && <div class="card-tag">{tag}</div>}
    </>
  );
}
