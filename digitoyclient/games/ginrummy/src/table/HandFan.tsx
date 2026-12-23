import type { MutableRef } from "preact/hooks";
import { CardFaceContent } from "./CardView.js";
import { handSlotPose, shiftSlot, type DragUiState } from "./ginRules.js";

export interface HandFanProps {
  hand: number[];
  vpW: number;
  vpH: number;
  selectedCard: number | null;
  pickedDiscardCard: number | null;
  dragUi: DragUiState | null;
  ghostPos: { x: number; y: number };
  cardElsRef: MutableRef<Map<number, HTMLDivElement>>;
  onCardPointerDown: (ev: PointerEvent, card: number, idx: number, x: number, y: number) => void;
}

export function HandFan({
  hand,
  vpW,
  vpH,
  selectedCard,
  pickedDiscardCard,
  dragUi,
  ghostPos,
  cardElsRef,
  onCardPointerDown,
}: HandFanProps) {
  const openingGapForPick =
    dragUi != null && (dragUi.kind === "deck" || dragUi.kind === "discard") && dragUi.overHand && dragUi.insertIdx >= 0;
  const totalSlots = openingGapForPick ? hand.length + 1 : hand.length;

  return (
    <>
      {hand.map((c, idx) => {
        const isDragged = dragUi?.kind === "hand" && dragUi.fromIdx === idx;

        let visualSlot = idx;
        if (dragUi?.kind === "hand" && dragUi.overHand && dragUi.insertIdx >= 0) {
          visualSlot = shiftSlot(idx, dragUi.fromIdx, dragUi.insertIdx);
        } else if (openingGapForPick && idx >= dragUi!.insertIdx) {
          visualSlot = idx + 1;
        }

        const pose = handSlotPose(visualSlot, totalSlots, vpW, vpH);
        const isSel = selectedCard === c;
        const liftY = isSel ? -22 : 0;

        return (
          <div
            key={c}
            ref={(el) => {
              if (el) cardElsRef.current.set(c, el);
              else cardElsRef.current.delete(c);
            }}
            class={isDragged ? "col card-fan dragging" : isSel ? "col card-fan selected" : "col card-fan"}
            style={{
              transform: isDragged
                ? `translate(${ghostPos.x}px, ${ghostPos.y}px) scale(1.08)`
                : `translate(${pose.x}px, ${pose.y + liftY}px) rotate(${pose.rot}deg)`,
              zIndex: isDragged ? 90 : 10 + visualSlot,
            }}
            onPointerDown={(ev) => onCardPointerDown(ev, c, idx, pose.x, pose.y + liftY)}
          >
            <CardFaceContent card={c} tag={c === pickedDiscardCard ? "NEW" : undefined} />
          </div>
        );
      })}
    </>
  );
}
