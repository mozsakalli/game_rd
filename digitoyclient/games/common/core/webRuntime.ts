import { inflateSync } from "fflate";
import { BinaryCodec } from "../protocol/codec_core.js";

let initialized = false;

// Web tarayici ortami icin ZOBJ raw deflate acici baglar.
// digitoyclient native host'unda globalThis.digitoy.inflateRaw zaten mevcuttur -> no-op.
export function initWebRuntime(): void {
  if (initialized) return;
  initialized = true;

  const isNative = typeof globalThis.digitoy?.inflateRaw === "function";
  if (isNative) return;

  if (!BinaryCodec.inflateRaw) {
    BinaryCodec.inflateRaw = (data: Uint8Array) => {
      try {
        return inflateSync(data);
      } catch {
        return null;
      }
    };
  }
}
