#!/usr/bin/env node
// Remote moduller (offer / minigame / event) icin ortak build + --pack --module araci.
// - preact / @preact/signals import'larini globalThis.__digitoyLibs'e yonlendirir (modüle kopyalanmaz!)
// - Modul klasoru disindan (../) dosya/asset import edilirse hata verir (ana oyun sizintisi = 0)
// - Native icin sıkıstırılmıs <id>.pak, Web icin dist/index.js uretir.

import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import * as esbuild from "esbuild";

const SHARED_LIBS = new Set(["preact", "preact/hooks", "preact/jsx-runtime", "@preact/signals"]);

function parseArgs(argv) {
  let modDir = "";
  let id = "";
  let outPak = "";
  let dev = false;
  for (let i = 2; i < argv.length; i++) {
    const a = argv[i];
    if (a === "--id" && argv[i + 1]) id = argv[++i];
    else if (a === "--out" && argv[i + 1]) outPak = path.resolve(argv[++i]);
    else if (a === "--dev") dev = true;
    else if (!modDir) modDir = path.resolve(a);
  }
  if (!modDir) {
    console.error("Usage: node tools/build-module.mjs <moduleDir> [--id <prefix>] [--out <out.pak>] [--dev]");
    process.exit(1);
  }
  if (!id) id = path.basename(modDir);
  if (!outPak) outPak = path.join(modDir, "dist", `${id}.pak`);
  return { modDir, id, outPak, dev };
}

const { modDir, id, outPak, dev } = parseArgs(process.argv);
const entryTsx = fs.existsSync(path.join(modDir, "src", "index.tsx"))
  ? path.join(modDir, "src", "index.tsx")
  : path.join(modDir, "src", "index.ts");

if (!fs.existsSync(entryTsx)) {
  console.error(`[build-module] Entry not found: ${entryTsx}`);
  process.exit(1);
}

const distDir = path.join(modDir, "dist");
fs.rmSync(distDir, { recursive: true, force: true });
fs.mkdirSync(distDir, { recursive: true });

// 1) Shared Preact/Signals external + boundary guard plugin
const modulePlugin = {
  name: "digitoy-module-boundary",
  setup(build) {
    build.onResolve({ filter: /.*/ }, (args) => {
      if (SHARED_LIBS.has(args.path)) {
        return { path: args.path, namespace: "digitoy-shared" };
      }
      if (args.kind === "entry-point") return null;
      // Relatif import'larin modul klasoru disina (../) cikmasini engelle
      if (args.path.startsWith(".")) {
        const resolved = path.resolve(args.resolveDir, args.path);
        const rel = path.relative(modDir, resolved);
        if (rel.startsWith("..") || path.isAbsolute(rel)) {
          return {
            errors: [
              {
                text: `Module boundary violation: '${args.path}' escapes module directory '${modDir}'. Pass host references via function arguments instead of importing host files.`,
              },
            ],
          };
        }
      }
      return null;
    });

    build.onLoad({ filter: /.*/, namespace: "digitoy-shared" }, (args) => {
      const lib = JSON.stringify(args.path);
      // Named export proxy: globalThis.__digitoyLibs[lib] uzerinden canli okur
      if (args.path === "preact") {
        return {
          contents: `const L = globalThis.__digitoyLibs[${lib}]; export const { h, Fragment, render, Component, createContext, cloneElement, createRef, toChildArray, options } = L; export default L;`,
          loader: "js",
        };
      }
      if (args.path === "preact/hooks") {
        return {
          contents: `const L = globalThis.__digitoyLibs[${lib}]; export const { useState, useReducer, useEffect, useLayoutEffect, useRef, useImperativeHandle, useMemo, useCallback, useContext, useDebugValue, useErrorBoundary, useId } = L; export default L;`,
          loader: "js",
        };
      }
      if (args.path === "preact/jsx-runtime") {
        return {
          contents: `const L = globalThis.__digitoyLibs[${lib}]; export const { jsx, jsxs, jsxDEV, Fragment } = L; export default L;`,
          loader: "js",
        };
      }
      if (args.path === "@preact/signals") {
        return {
          contents: `const L = globalThis.__digitoyLibs[${lib}]; export const { signal, computed, effect, batch, untracked, useSignal, useComputed, useSignalEffect, Signal } = L; export default L;`,
          loader: "js",
        };
      }
      return { contents: `export default globalThis.__digitoyLibs[${lib}];`, loader: "js" };
    });
  },
};

await esbuild.build({
  entryPoints: [entryTsx],
  bundle: true,
  format: "esm",
  target: "es2022",
  jsx: "automatic",
  jsxImportSource: "preact",
  minify: !dev,
  define: { __DEV__: dev ? "true" : "false" },
  loader: {
    ".png": "file",
    ".jpg": "file",
    ".jpeg": "file",
    ".svg": "file",
    ".wav": "file",
    ".ogg": "file",
    ".mp3": "file",
  },
  assetNames: "assets/[name]-[hash]",
  publicPath: `/${id}/`,
  outfile: path.join(distDir, "index.js"),
  plugins: [modulePlugin],
});

// 2) Native .pak (--pack --module)
const toolDir = path.dirname(new URL(import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1"));
const clientExe = path.resolve(toolDir, "..", "..", "build", "digitoyclient.exe");
if (!fs.existsSync(clientExe)) {
  console.error(`[build-module] digitoyclient.exe not found at: ${clientExe}`);
  process.exit(1);
}

execFileSync(clientExe, ["--pack", "--module", path.join(distDir, "index.js"), outPak], { stdio: "inherit" });
console.log(`[build-module] Done -> ${outPak}`);
