import { signal } from "@preact/signals";
import { useEffect, useState } from "preact/hooks";

// "Model = Gercek, Display = Sunum Kilidi" deseni.
// Odul/sandik/ucus animasyonu baslarken holdDisplay("gold") cagrilir -> model aninda artar ama
// ekrandaki bakiye bari ucus bitip releaseDisplay("gold") cagrilana dek bekler, sonra roll-up akar.
export class DisplayHoldManager {
  private readonly _counts = new Map<string, number>();
  readonly version = signal(0);

  hold(key: string): void {
    this._counts.set(key, (this._counts.get(key) ?? 0) + 1);
    this.version.value++;
  }

  release(key: string): void {
    const cur = this._counts.get(key) ?? 0;
    if (cur <= 1) this._counts.delete(key);
    else this._counts.set(key, cur - 1);
    this.version.value++;
  }

  isHeld(key: string): boolean {
    void this.version.value;
    return (this._counts.get(key) ?? 0) > 0;
  }

  clear(): void {
    this._counts.clear();
    this.version.value++;
  }
}

export const displayHold = new DisplayHoldManager();

export function holdDisplay(key: string): void {
  displayHold.hold(key);
}

export function releaseDisplay(key: string): void {
  displayHold.release(key);
}

// Bakiye / sayac sunum kancasi: kilitliyken eski degeri tutar, serbest kalinca durationMs icinde akar.
export function useDisplayAmount(key: string, realAmount: bigint, durationMs = 450): bigint {
  const held = displayHold.isHeld(key);
  const [shown, setShown] = useState<bigint>(realAmount);

  useEffect(() => {
    if (held || shown === realAmount) return;
    if (durationMs <= 0 || typeof requestAnimationFrame !== "function") {
      setShown(realAmount);
      return;
    }

    const from = Number(shown);
    const to = Number(realAmount);
    const start = Date.now();
    let rafId = 0;

    const step = () => {
      const t = Math.min(1, (Date.now() - start) / durationMs);
      const eased = 1 - (1 - t) * (1 - t);
      if (t >= 1) {
        setShown(realAmount);
        return;
      }
      setShown(BigInt(Math.round(from + (to - from) * eased)));
      rafId = requestAnimationFrame(step);
    };

    rafId = requestAnimationFrame(step);
    return () => cancelAnimationFrame(rafId);
  }, [held, realAmount, durationMs]);

  return shown;
}
