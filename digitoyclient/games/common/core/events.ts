// Sifir bagimlilikli tipli olay (hook) yayici.
export type EventHandler<T> = (payload: T) => void;

export class TypedEmitter<TMap extends object> {
  private readonly _listeners = new Map<keyof TMap, Set<EventHandler<unknown>>>();

  on<K extends keyof TMap>(event: K, handler: EventHandler<TMap[K]>): () => void {
    let set = this._listeners.get(event);
    if (!set) {
      set = new Set();
      this._listeners.set(event, set);
    }
    set.add(handler as EventHandler<unknown>);
    return () => { set!.delete(handler as EventHandler<unknown>); };
  }

  once<K extends keyof TMap>(event: K, handler: EventHandler<TMap[K]>): () => void {
    const off = this.on(event, (payload) => {
      off();
      handler(payload);
    });
    return off;
  }

  emit<K extends keyof TMap>(event: K, payload: TMap[K]): void {
    const set = this._listeners.get(event);
    if (!set || set.size === 0) return;
    for (const fn of Array.from(set)) {
      fn(payload);
    }
  }

  clear(): void {
    this._listeners.clear();
  }
}
