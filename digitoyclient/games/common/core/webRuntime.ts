import { inflateSync } from "fflate";
import { BinaryCodec } from "../protocol/codec_core.js";
import { getDesignSize, setViewportMetrics } from "../ui/pointer.js";

let initialized = false;

// Web tarayici ortami icin tek ortak baslatma (hem dev hem prod web publish).
// digitoyclient native host'unda globalThis.digitoy.inflateRaw zaten mevcuttur -> no-op.
export function initWebRuntime(): void {
  if (initialized) return;
  initialized = true;

  const isNative = typeof globalThis.digitoy?.inflateRaw === "function";
  if (isNative) return;

  // 1) Sunucudan gelen ZOBJ paketleri icin senkron raw deflate acici
  if (!BinaryCodec.inflateRaw) {
    BinaryCodec.inflateRaw = (data: Uint8Array) => {
      try {
        return inflateSync(data);
      } catch {
        return null;
      }
    };
  }

  // 2) <meta name="design-size" content="1280x720"> FitProjection (digitoyclient main.cpp ile %100 ayni:
  //    siyah bar yok; genis ekranda logicalW, 4:3 ekranda logicalH genisler)
  if (typeof window === "undefined" || typeof document === "undefined") return;

  const applyScale = () => {
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const ds = getDesignSize();
    const scale = ds ? Math.min(vw / ds.w, vh / ds.h) : 1;
    const logicalW = vw / scale;
    const logicalH = vh / scale;
    setViewportMetrics(logicalW, logicalH, scale);

    document.documentElement.style.cssText =
      "width:100%;height:100%;margin:0;padding:0;overflow:hidden;background:#000;";
    document.body.style.cssText =
      `position:fixed;left:0;top:0;width:${logicalW}px;height:${logicalH}px;` +
      `transform-origin:0 0;transform:scale(${scale});overflow:hidden;`;
  };

  if (document.readyState === "loading") {
    window.addEventListener("DOMContentLoaded", applyScale);
  } else {
    applyScale();
  }
  window.addEventListener("resize", applyScale);
}
