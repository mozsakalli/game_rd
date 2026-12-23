import * as preact from "preact";
import * as preactHooks from "preact/hooks";
import * as preactJsx from "preact/jsx-runtime";
import * as signals from "@preact/signals";

declare global {
  // eslint-disable-next-line no-var
  var __digitoyLibs: Record<string, unknown> | undefined;
}

// Ana oyun acilisinda tek Preact + @preact/signals kopyasini remote modullere acar.
// Moduller bunlari bundle'lamaz -> tek signal graph'i, 0 hooks cakismasi, kucuk .pak boyutu.
export function registerSharedLibs(): void {
  globalThis.__digitoyLibs = {
    preact,
    "preact/hooks": preactHooks,
    "preact/jsx-runtime": preactJsx,
    "@preact/signals": signals,
  };
}

export interface RemoteModuleSpec {
  id: string;
  pakUrl: string;
  webUrl: string;
  version?: string;
}

interface NativePakHost {
  mountPak?: (urlOrPath: string, prefix: string, version?: string) => Promise<boolean>;
  unmountPak?: (prefix: string) => void;
}

// Native digitoyclient'ta .pak indirir/cache'ler/mount eder; Web'de dogrudan ESM import eder.
export async function loadModule<T = Record<string, unknown>>(spec: RemoteModuleSpec): Promise<T> {
  const host = (globalThis as unknown as { digitoy?: NativePakHost }).digitoy;
  if (host?.mountPak) {
    await host.mountPak(spec.pakUrl, spec.id, spec.version);
    const modPath = `/${spec.id}/index.js`;
    return (await import(/* @vite-ignore */ modPath)) as T;
  }
  return (await import(/* @vite-ignore */ spec.webUrl)) as T;
}

export function unloadModule(id: string): void {
  const host = (globalThis as unknown as { digitoy?: NativePakHost }).digitoy;
  host?.unmountPak?.(id);
}
