import { render } from "preact";
import { useState } from "preact/hooks";

interface OfferHostClient {
  model: {
    getItemAmount(id: string): bigint;
  };
  log: {
    write(cat: string, reason: string, detail?: string): void;
  };
}

function SampleOfferPopup({
  client,
  onClose,
}: {
  client: OfferHostClient;
  onClose: () => void;
}) {
  // Ana oyunun @preact/signals sinyaline dogrudan abone -> elmas/coin degisince aninda guncellenir!
  const gems = client.model.getItemAmount("gem");
  const coins = client.model.getItemAmount("coin");
  const [clicks, setClicks] = useState(0);

  return (
    <div class="modal" onClick={onClose}>
      <div class="panel col dialog-sm" onClick={(e) => e.stopPropagation()}>
        <div class="row dialog-header">
          <h2>Special Offer (Remote .pak)</h2>
          <button class="sm ghost" onClick={onClose}>Close</button>
        </div>
        <div class="muted">
          Live Wallet — Coins: {String(coins)} | Gems: {String(gems)}
        </div>
        <button
          class="primary"
          onClick={() => {
            setClicks((c) => c + 1);
            client.log.write("offer", "sample_click", String(clicks + 1));
          }}
        >
          Test Action ({clicks})
        </button>
      </div>
    </div>
  );
}

export function open(client: OfferHostClient, container: HTMLElement, onClose: () => void): void {
  render(<SampleOfferPopup client={client} onClose={onClose} />, container);
}

export function close(container: HTMLElement): void {
  render(null, container);
}
