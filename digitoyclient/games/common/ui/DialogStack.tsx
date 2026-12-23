import { signal } from "@preact/signals";
import type { VNode } from "preact";

export interface DialogEntry {
  id: string;
  render: (close: () => void) => VNode;
  closeOnBackdrop?: boolean;
}

// Tum oyunlarda ortak, ust uste cakismayan modal yigini.
export class DialogManager {
  readonly stack = signal<readonly DialogEntry[]>([]);

  open(entry: DialogEntry): void {
    const cur = this.stack.value.filter((d) => d.id !== entry.id);
    this.stack.value = [...cur, { closeOnBackdrop: true, ...entry }];
  }

  close(id?: string): void {
    const cur = this.stack.value;
    if (cur.length === 0) return;
    if (!id) {
      this.stack.value = cur.slice(0, -1);
      return;
    }
    this.stack.value = cur.filter((d) => d.id !== id);
  }

  closeAll(): void {
    if (this.stack.value.length > 0) this.stack.value = [];
  }

  isOpen(id: string): boolean {
    return this.stack.value.some((d) => d.id === id);
  }
}

export const dialogs = new DialogManager();

export function openDialog(id: string, render: (close: () => void) => VNode, closeOnBackdrop = true): void {
  dialogs.open({ id, render, closeOnBackdrop });
}

export function closeDialog(id?: string): void {
  dialogs.close(id);
}

export function closeAllDialogs(): void {
  dialogs.closeAll();
}

export function DialogStack({ manager = dialogs }: { manager?: DialogManager }) {
  const list = manager.stack.value;
  if (list.length === 0) return null;

  return (
    <>
      {list.map((entry) => {
        const close = () => manager.close(entry.id);
        return (
          <div
            class="modal"
            key={entry.id}
            onClick={(e) => {
              if (entry.closeOnBackdrop && e.target === e.currentTarget) close();
            }}
          >
            {entry.render(close)}
          </div>
        );
      })}
    </>
  );
}
