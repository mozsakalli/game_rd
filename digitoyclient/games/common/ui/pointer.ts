// FitProjection (Web transform:scale + Native digitoyclient) icin sifir-DOM-sorgulu mantiksal koordinat yardimcilari.
// Gin kartlari, Okey taslari ve Tavla pullari suruklenirken tum oyunlarda ayni donusum kullanilir.

let cachedDesignSize: { w: number; h: number } | null | undefined;
let cachedViewport: { w: number; h: number; scale: number } | null = null;

// <meta name="design-size"> degerini yalniz 1 kez okuyup cache'ler (hardcoded 1280/720 yok).
export function getDesignSize(): { w: number; h: number } | null {
  if (cachedDesignSize !== undefined) return cachedDesignSize;
  cachedDesignSize = null;
  if (typeof document !== "undefined" && typeof document.querySelector === "function") {
    const meta = document.querySelector('meta[name="design-size"]');
    const raw = meta?.getAttribute("content") || "";
    if (raw) {
      const parts = raw.split("x");
      const w = parseFloat(parts[0] || "0");
      const h = parseFloat(parts[1] || "0");
      if (w > 0 && h > 0) cachedDesignSize = { w, h };
    }
  }
  return cachedDesignSize;
}

// webRuntime.ts (acilis + resize) tarafindan guncellenir; native digitoyclient'ta scale=1 ve window.innerWidth/Height mantiksaldir.
export function setViewportMetrics(w: number, h: number, scale: number): void {
  if (w > 0 && h > 0 && scale > 0) {
    cachedViewport = { w, h, scale };
  }
}

export function getLogicalSize(rootEl?: HTMLElement | null): { w: number; h: number } {
  if (cachedViewport) return { w: cachedViewport.w, h: cachedViewport.h };
  if (typeof window !== "undefined" && window.innerWidth > 0 && window.innerHeight > 0) {
    return { w: window.innerWidth, h: window.innerHeight };
  }
  if (rootEl && rootEl.clientWidth > 0 && rootEl.clientHeight > 0) {
    return { w: rootEl.clientWidth, h: rootEl.clientHeight };
  }
  if (typeof document !== "undefined" && document.body && document.body.clientWidth > 0 && document.body.clientHeight > 0) {
    return { w: document.body.clientWidth, h: document.body.clientHeight };
  }
  return getDesignSize() ?? { w: 1, h: 1 };
}

// 60 FPS pointermove icinde 0 getBoundingClientRect / 0 DOM sorgusu!
export function toLogicalPoint(ev: PointerEvent, _rootEl?: HTMLElement | null): { x: number; y: number } {
  if (cachedViewport && cachedViewport.scale > 0) {
    const inv = 1 / cachedViewport.scale;
    return { x: ev.clientX * inv, y: ev.clientY * inv };
  }
  return { x: ev.clientX, y: ev.clientY };
}

export function getElementLogicalPos(el: Element | null, rootEl: HTMLElement | null): { x: number; y: number } {
  if (el && rootEl && typeof el.getBoundingClientRect === "function" && typeof rootEl.getBoundingClientRect === "function") {
    const er = el.getBoundingClientRect();
    const rr = rootEl.getBoundingClientRect();
    const inv = cachedViewport && cachedViewport.scale > 0 ? 1 / cachedViewport.scale : 1;
    return {
      x: (er.left - rr.left) * inv,
      y: (er.top - rr.top) * inv,
    };
  }
  return { x: 0, y: 0 };
}
