import { formatCompact, type DigitoyClient } from "../core/index.js";
import { useDisplayAmount } from "./displayHold.js";

export interface CurrencyPillProps {
  client: DigitoyClient;
  itemId: string;
  iconSrc?: string;
  addIconSrc?: string;
  onClick?: () => void;
}

// Ortak bakiye hapı: DisplayHold ile roll-up sayac + formatCompact destekler.
export function CurrencyPill({ client, itemId, iconSrc, addIconSrc, onClick }: CurrencyPillProps) {
  const real = client.model.getItemAmount(itemId);
  const shown = useDisplayAmount(itemId, real);

  return (
    <div class="currency-pill" onClick={onClick}>
      {iconSrc && <img class="pill-icon" src={iconSrc} />}
      <div class="pill-amount">{formatCompact(shown)}</div>
      {addIconSrc && <img class="pill-add" src={addIconSrc} />}
    </div>
  );
}

export function Badge({ count }: { count: number }) {
  if (count <= 0) return null;
  return <div class="badge">{count > 99 ? "99+" : String(count)}</div>;
}
