import { useEffect, useRef, useState } from "preact/hooks";
import {
  findMySeat,
  formatCompact,
  isActionOk,
  leaveTable,
  sendTableAction,
} from "@digitoy/common/core";
import {
  getElementLogicalPos,
  getLogicalSize,
  toLogicalPoint,
} from "@digitoy/common/ui";
import {
  ErrorCode,
  GameAction,
  TablePhase,
  TableSubPhase,
} from "@digitoy/common/protocol";
import { client, currentScreen } from "../state/appState.js";
import { CardFaceContent } from "../table/CardView.js";
import { HandFan } from "../table/HandFan.js";
import { TablePiles } from "../table/TablePiles.js";
import {
  DISCARD_PILE_KEY,
  phaseName,
  xToInsertIndex,
  type DragUiState,
} from "../table/ginRules.js";

interface DragMeta {
  kind: "hand" | "deck" | "discard";
  card: number;
  fromIdx: number;
  startX: number;
  startY: number;
  offX: number;
  offY: number;
  moved: boolean;
}

// Izole geri sayim: yalniz saniye degistiginde sadece bu tek pill render olur (masa 0 re-render!)
function TurnTimer({ timeoutAt }: { timeoutAt?: bigint | number | null }) {
  const calcSec = () => {
    const raw = timeoutAt ? Number(timeoutAt) : 0;
    if (raw <= 0) return 0;
    const ms = raw < 1e11 ? raw * 1000 : raw;
    return Math.max(0, Math.ceil((ms - client.model.serverNow()) / 1000));
  };

  const [sec, setSec] = useState(calcSec);

  useEffect(() => {
    setSec(calcSec());
    const iv = setInterval(() => {
      const next = calcSec();
      setSec((prev) => (prev === next ? prev : next));
    }, 250);
    return () => clearInterval(iv);
  }, [timeoutAt]);

  if (sec <= 0) return null;
  return <div class="tbl-pill">{sec}s</div>;
}

export function TableScreen() {
  const table = client.model.table.value;
  const myId = client.model.player.value?.PlayerId ?? 0n;
  const mySeatInfo = findMySeat(table, myId);
  const myPos = mySeatInfo?.pos ?? -1;
  const mySeat = mySeatInfo?.seat ?? null;

  const serverHand = mySeat?.Hand ?? null;
  const [hand, setHand] = useState<number[]>(() => (serverHand ? [...serverHand] : []));
  const [selectedCard, setSelectedCard] = useState<number | null>(null);
  const [pickedDiscardCard, setPickedDiscardCard] = useState<number | null>(null);
  const [statusMsg, setStatusMsg] = useState<string>("");
  const [busy, setBusy] = useState(false);
  const [vp, setVp] = useState<{ w: number; h: number }>(() => getLogicalSize(null));

  const [dragUi, setDragUi] = useState<DragUiState | null>(null);

  const rootRef = useRef<HTMLDivElement>(null);
  const ghostRef = useRef<HTMLDivElement>(null);
  const cardElsRef = useRef<Map<number, HTMLDivElement>>(new Map());
  const ghostPosRef = useRef<{ x: number; y: number }>({ x: 0, y: 0 });
  const dragRef = useRef<DragMeta | null>(null);
  const dragUiRef = useRef(dragUi);
  dragUiRef.current = dragUi;

  const lastServerHandRef = useRef<number[] | null>(null);
  const sentFinishTurnRef = useRef<number>(-1);

  useEffect(() => {
    if (serverHand && serverHand !== lastServerHandRef.current) {
      lastServerHandRef.current = serverHand;
      setHand([...serverHand]);
      setSelectedCard(null);
      setPickedDiscardCard(null);
    }
  }, [serverHand]);

  useEffect(() => {
    if (!table) currentScreen.value = "lobby";
  }, [table]);

  useEffect(() => {
    const syncVp = () => {
      const sz = getLogicalSize(rootRef.current);
      setVp((prev) => (Math.abs(prev.w - sz.w) > 0.5 || Math.abs(prev.h - sz.h) > 0.5 ? sz : prev));
    };
    syncVp();
    if (typeof window !== "undefined" && typeof window.addEventListener === "function") {
      window.addEventListener("resize", syncVp);
    }
    return () => {
      if (typeof window !== "undefined" && typeof window.removeEventListener === "function") {
        window.removeEventListener("resize", syncVp);
      }
    };
  }, []);

  useEffect(() => {
    if (!table || !mySeat) return;
    if (table.Phase !== TablePhase.Finishing) return;
    if (mySeat.LastMove === GameAction.RequestFinish || mySeat.LastMove === GameAction.SendFinish) return;
    const turnKey = table.TurnNo ?? 0;
    if (sentFinishTurnRef.current === turnKey) return;
    sentFinishTurnRef.current = turnKey;
    void sendTableAction(client, GameAction.SendFinish, hand.map((c) => BigInt(c)));
  }, [table?.Phase, table?.TurnNo, mySeat?.LastMove, hand]);

  if (!table) return null;

  let oppSeat = null;
  if (table.Players) {
    for (const [pos, s] of table.Players.entries()) {
      if (s && pos !== myPos) { oppSeat = s; break; }
    }
  }

  const pile = table.Discards?.get(DISCARD_PILE_KEY) ?? [];
  const topDiscard = pile.length > 0 ? pile[pile.length - 1] : null;
  const deckCount = table.DeckCount ?? 0;
  const deckTop = table.DeckLastNo ?? null;

  const isPlaying = table.Phase === TablePhase.Playing;
  const isMyTurn = isPlaying && table.TurnOwner === myPos;
  const isPassSub = table.SubPhase === TableSubPhase.Pass;
  const canPick = isMyTurn && hand.length === 10 && !busy;
  const canDiscard = isMyTurn && hand.length >= 11 && !busy;

  const runAction = async (label: string, fn: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setStatusMsg("");
    try {
      await fn();
    } catch (e) {
      setStatusMsg(`${label}: ${String(e)}`);
    } finally {
      setBusy(false);
    }
  };

  const insertCardIntoHand = (card: number, atIndex?: number) => {
    setHand((prev) => {
      const next = [...prev];
      const idx = atIndex == null ? next.length : Math.max(0, Math.min(next.length, atIndex));
      next.splice(idx, 0, card);
      return next;
    });
  };

  const onPass = () => runAction("Pass", async () => {
    const res = await sendTableAction(client, GameAction.Pass);
    if (!isActionOk(res)) setStatusMsg(`Pass error: ${res?.Error ?? "timeout"}`);
  });

  const onPickDeck = (insertAt?: number) => runAction("PickDeck", async () => {
    if (deckTop == null) return;
    const res = await sendTableAction(client, GameAction.PickFromDeck, [BigInt(deckTop)]);
    if (isActionOk(res)) {
      insertCardIntoHand(deckTop, insertAt);
      setPickedDiscardCard(null);
    } else {
      setStatusMsg(`PickDeck error: ${res?.Error ?? "timeout"}`);
    }
  });

  const onPickDiscard = (insertAt?: number) => runAction("PickDiscard", async () => {
    if (topDiscard == null) return;
    const res = await sendTableAction(client, GameAction.PickFromDiscard, [BigInt(topDiscard)]);
    if (isActionOk(res)) {
      insertCardIntoHand(topDiscard, insertAt);
      setPickedDiscardCard(topDiscard);
    } else {
      setStatusMsg(`PickDiscard error: ${res?.Error ?? "timeout"}`);
    }
  });

  const onDiscard = (card: number) => runAction("Discard", async () => {
    if (card === pickedDiscardCard) {
      setStatusMsg("Cannot discard the card just picked from discard");
      return;
    }
    const res = await sendTableAction(client, GameAction.Discard, [BigInt(card)]);
    if (isActionOk(res)) {
      setHand((h) => {
        const idx = h.indexOf(card);
        if (idx < 0) return h;
        const copy = [...h];
        copy.splice(idx, 1);
        return copy;
      });
      setSelectedCard(null);
      setPickedDiscardCard(null);
    } else {
      setStatusMsg(`Discard error: ${res?.Error ?? "timeout"}`);
    }
  });

  const onKnock = () => runAction("Knock", async () => {
    if (hand.length !== 11) return;
    const res = await sendTableAction(client, GameAction.RequestFinish, hand.map((c) => BigInt(c)));
    if (!isActionOk(res)) {
      setStatusMsg(res?.Error === ErrorCode.InvalidMove ? "Deadwood too high to Knock/Gin" : `Knock error: ${res?.Error}`);
    }
  });

  const onLeave = async () => {
    await leaveTable(client);
    currentScreen.value = "lobby";
  };

  // --- 60 FPS Drag & Drop (el ici dogrudan gercek kart elemanini, deste/acik kartta ghost'u surukler) ---
  const moveDraggedEl = (d: DragMeta, lx: number, ly: number) => {
    const gx = Math.round(lx - d.offX);
    const gy = Math.round(ly - d.offY);
    ghostPosRef.current = { x: gx, y: gy };
    const el = d.kind === "hand" ? cardElsRef.current.get(d.card) ?? null : ghostRef.current;
    if (!el) return;
    el.style.transform = `translate(${gx}px, ${gy}px) scale(1.08)`;
  };

  const beginDrag = (
    ev: PointerEvent,
    kind: "hand" | "deck" | "discard",
    card: number,
    fromIdx: number,
    cardX: number,
    cardY: number,
  ) => {
    const pt = toLogicalPoint(ev, rootRef.current);
    dragRef.current = {
      kind,
      card,
      fromIdx,
      startX: pt.x,
      startY: pt.y,
      offX: pt.x - cardX,
      offY: pt.y - cardY,
      moved: false,
    };
  };

  const handleRootPointerMove = (ev: PointerEvent) => {
    const d = dragRef.current;
    if (!d) return;
    const pt = toLogicalPoint(ev, rootRef.current);
    if (!d.moved) {
      if (Math.hypot(pt.x - d.startX, pt.y - d.startY) < 8) return;
      d.moved = true;
    }

    const sz = getLogicalSize(rootRef.current);
    const totalForInsert = d.kind === "hand" ? hand.length : hand.length + 1;
    const discardDropY = sz.h - 285;
    const handDropY = sz.h - 305;
    const overDiscard = d.kind === "hand" && canDiscard && pt.y < discardDropY;
    const overHand = d.kind === "hand" ? !overDiscard : pt.y >= handDropY;
    const insertIdx = overHand ? xToInsertIndex(pt.x, totalForInsert, sz.w) : -1;

    const prev = dragUiRef.current;
    moveDraggedEl(d, pt.x, pt.y);
    if (
      !prev ||
      prev.kind !== d.kind ||
      prev.card !== d.card ||
      prev.insertIdx !== insertIdx ||
      prev.overDiscard !== overDiscard ||
      prev.overHand !== overHand
    ) {
      setDragUi({ kind: d.kind, card: d.card, fromIdx: d.fromIdx, insertIdx, overDiscard, overHand });
    }
  };

  const handleRootPointerUp = () => {
    const d = dragRef.current;
    if (!d) return;
    const ui = dragUiRef.current;
    dragRef.current = null;
    setDragUi(null);

    if (!d.moved) {
      if (d.kind === "deck" && canPick && !isPassSub) {
        void onPickDeck();
      } else if (d.kind === "discard" && canPick && topDiscard != null) {
        void onPickDiscard();
      } else if (d.kind === "hand") {
        if (canDiscard && selectedCard === d.card) void onDiscard(d.card);
        else setSelectedCard(selectedCard === d.card ? null : d.card);
      }
      return;
    }

    if (d.kind === "hand") {
      if (ui?.overDiscard && canDiscard) {
        void onDiscard(d.card);
      } else if (ui && ui.insertIdx >= 0 && ui.insertIdx !== d.fromIdx) {
        setHand((prev) => {
          const copy = [...prev];
          const [moved] = copy.splice(d.fromIdx, 1);
          if (moved !== undefined) copy.splice(ui.insertIdx, 0, moved);
          return copy;
        });
      }
    } else if (d.kind === "deck" && canPick && !isPassSub && ui?.overHand) {
      void onPickDeck(ui.insertIdx >= 0 ? ui.insertIdx : undefined);
    } else if (d.kind === "discard" && canPick && topDiscard != null && ui?.overHand) {
      void onPickDiscard(ui.insertIdx >= 0 ? ui.insertIdx : undefined);
    }
  };

  return (
    <div
      ref={rootRef}
      class="screen gin-table"
      onPointerMove={handleRootPointerMove}
      onPointerUp={handleRootPointerUp}
      onPointerCancel={handleRootPointerUp}
    >
      {/* UST BAR */}
      <div class="row tbl-top">
        <div class="row tbl-info">
          <div class="tbl-pill">Table #{table.TableId ?? 0}</div>
          <div class="tbl-pill">Bet: {formatCompact(table.Bet ?? 0n)}</div>
          <div class="tbl-pill">{phaseName(table.Phase)}</div>
          <TurnTimer timeoutAt={table.TimeoutAt} />
        </div>
        <button class="sm danger" onClick={() => void onLeave()}>Leave</button>
      </div>

      {/* RAKIP ALANI */}
      <div class="row center tbl-opp">
        <div class={table.TurnOwner !== myPos && isPlaying ? "row tbl-seat active-turn" : "row tbl-seat"}>
          <div class="tbl-nick">
            {oppSeat ? (oppSeat.Nick || `Player ${String(oppSeat.PlayerId ?? "")}`.trim()) : "Waiting..."}
          </div>
          <div class="muted">Score: {oppSeat?.Score ?? 0}</div>
        </div>
      </div>

      {/* ORTA MASA: ACIK KART + DESTE */}
      <TablePiles
        topDiscard={topDiscard}
        deckCount={deckCount}
        canPickDiscard={canPick && topDiscard != null}
        canPickDeck={canPick && !isPassSub && deckTop != null}
        overDiscard={Boolean(dragUi?.overDiscard)}
        onDiscardPointerDown={(ev) => {
          if (!canPick || topDiscard == null) return;
          const pos = getElementLogicalPos(ev.currentTarget as Element, rootRef.current);
          beginDrag(ev, "discard", topDiscard, -1, pos.x, pos.y);
        }}
        onDeckPointerDown={(ev) => {
          if (!canPick || isPassSub || deckTop == null) return;
          const pos = getElementLogicalPos(ev.currentTarget as Element, rootRef.current);
          beginDrag(ev, "deck", deckTop, -1, pos.x, pos.y);
        }}
      />

      {/* AKSIYON + DURUM */}
      <div class="col center tbl-mid-bar">
        <div class="row center tbl-actions">
          {isMyTurn && isPassSub && (
            <button class="sm secondary" disabled={busy} onClick={() => void onPass()}>Pass</button>
          )}
          {canDiscard && selectedCard != null && (
            <button class="sm primary" disabled={busy} onClick={() => void onDiscard(selectedCard)}>Discard</button>
          )}
          {canDiscard && (
            <button class="sm primary" disabled={busy} onClick={() => void onKnock()}>Knock / Gin</button>
          )}
        </div>
        <div class="tbl-status">
          {statusMsg || (isMyTurn
            ? (canDiscard
              ? "Drag a card up to Discard, reorder in hand, or Knock"
              : (isPassSub ? "Drag open card into hand or Pass" : "Drag from Deck or Discard into hand"))
            : (isPlaying ? "Opponent's turn..." : phaseName(table.Phase)))}
        </div>
      </div>

      {/* KENDI KOLTUK ETIKETI */}
      <div class="row center tbl-me-bar">
        <div class={isMyTurn ? "row tbl-seat active-turn" : "row tbl-seat"}>
          <div class="tbl-nick">{mySeat?.Nick || client.model.player.value?.Nick || "You"}</div>
          <div class="muted">Score: {mySeat?.Score ?? 0}</div>
          <div class="muted">Cards: {hand.length}</div>
        </div>
      </div>

      {/* KENDI ELIMIZ — YAY (FAN) DUZENI */}
      <HandFan
        hand={hand}
        vpW={vp.w}
        vpH={vp.h}
        selectedCard={selectedCard}
        pickedDiscardCard={pickedDiscardCard}
        dragUi={dragUi}
        ghostPos={ghostPosRef.current}
        cardElsRef={cardElsRef}
        onCardPointerDown={(ev, c, idx, x, y) => beginDrag(ev, "hand", c, idx, x, y)}
      />

      {/* DESTE / ACIK KARTTAN SURUKLEME HAYALETI */}
      {dragUi && dragUi.kind !== "hand" && (
        <div
          ref={ghostRef}
          class={dragUi.kind === "deck" ? "col center card-ghost card-back" : "col card-ghost"}
          style={{
            transform: `translate(${ghostPosRef.current.x}px, ${ghostPosRef.current.y}px) scale(1.08)`,
          }}
        >
          {dragUi.kind === "deck" ? (
            <div class="card-big">{deckCount}</div>
          ) : (
            <CardFaceContent card={dragUi.card} />
          )}
        </div>
      )}
    </div>
  );
}
