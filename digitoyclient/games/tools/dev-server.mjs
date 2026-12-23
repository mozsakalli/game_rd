#!/usr/bin/env node
// Tum Digitoy oyunlari icin ortak tarayici live-update gelistirme sunucusu.
// Oyun koduna veya index.html'e dokunmaz:
//   - esbuild watch (TS/TSX/asset degisince ~30ms rebuild -> otomatik reload)
//   - CSS degisince sayfa yenilenmeden aninda <link> hot-swap (oturum kopmaz)
//   - /__dev/shim.js: digitoy.inflateRaw (fflate), CORS HTTP proxy, 1280x720 design-size olcekleme

import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import * as esbuild from "esbuild";

const MIME = {
  ".html": "text/html; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".mjs": "application/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".png": "image/png",
  ".jpg": "image/jpeg",
  ".jpeg": "image/jpeg",
  ".webp": "image/webp",
  ".svg": "image/svg+xml",
  ".ttf": "font/ttf",
  ".otf": "font/otf",
  ".woff": "font/woff",
  ".woff2": "font/woff2",
  ".wav": "audio/wav",
  ".ogg": "audio/ogg",
  ".mp3": "audio/mpeg",
  ".fx": "text/plain; charset=utf-8",
};

function parseArgs(argv) {
  let port = 5173;
  let host = "0.0.0.0";
  let gameDir = process.cwd();
  for (let i = 2; i < argv.length; i++) {
    if (argv[i] === "--port" && argv[i + 1]) port = Number(argv[++i]) || 5173;
    else if (argv[i] === "--host" && argv[i + 1]) host = argv[++i];
    else if (argv[i] === "--dir" && argv[i + 1]) gameDir = path.resolve(argv[++i]);
  }
  return { port, host, gameDir };
}

const { port, host, gameDir } = parseArgs(process.argv);
const gamesRoot = path.resolve(gameDir, "..");
const gameName = path.basename(gameDir);

if (!fs.existsSync(path.join(gameDir, "index.html"))) {
  console.error(`[dev-server] index.html bulunamadi: ${gameDir}`);
  process.exit(1);
}

// Tarayici dev shim'i: YALNIZCA local CORS proxy + SSE live update (CSS/runtime oyun kodunun kendisinde).
const shimJs = `
const _origFetch = window.fetch.bind(window);
window.fetch = (input, init) => {
  const url = typeof input === "string" ? input : input instanceof URL ? input.href : input?.url;
  if (url && /^https?:\\/\\//i.test(url) && !url.startsWith(location.origin)) {
    return _origFetch("/__proxy?url=" + encodeURIComponent(url), init);
  }
  return _origFetch(input, init);
};

const es = new EventSource("/__reload");
es.addEventListener("css", () => {
  const t = Date.now();
  for (const link of document.querySelectorAll('link[rel="stylesheet"]')) {
    const base = link.href.split("?")[0];
    link.href = base + "?_t=" + t;
  }
  console.log("[live] CSS guncellendi");
});
es.addEventListener("reload", () => {
  console.log("[live] Bundle guncellendi, yenileniyor...");
  location.reload();
});
`;

// SSE bagli istemciler
const clients = new Set();
function broadcast(eventName) {
  for (const res of clients) {
    try {
      res.write(`event: ${eventName}\ndata: ${Date.now()}\n\n`);
    } catch {
      clients.delete(res);
    }
  }
}

// esbuild watch (TS/TSX/asset)
let firstBuild = true;
const ctx = await esbuild.context({
  absWorkingDir: gameDir,
  entryPoints: ["src/main.tsx"],
  bundle: true,
  format: "esm",
  target: "es2022",
  jsx: "automatic",
  jsxImportSource: "preact",
  sourcemap: true,
  define: { __DEV__: "true" },
  loader: {
    ".png": "file",
    ".jpg": "file",
    ".jpeg": "file",
    ".svg": "file",
    ".wav": "file",
    ".ogg": "file",
    ".mp3": "file",
    ".glb": "file",
  },
  assetNames: "assets/[name]-[hash]",
  publicPath: "./dist/",
  outfile: "dist/app.js",
  plugins: [
    {
      name: "live-reload",
      setup(build) {
        build.onEnd((result) => {
          if (result.errors.length > 0) {
            console.error(`[dev-server] Build hatasi (${result.errors.length})`);
            return;
          }
          if (firstBuild) {
            firstBuild = false;
            return;
          }
          console.log(`[dev-server] Rebuild OK -> tarayici yenileniyor`);
          broadcast("reload");
        });
      },
    },
  ],
});
await ctx.watch();

// CSS dosyalarini izle -> oturum kopmadan hot-swap
let cssTimer = null;
const watchDirs = [
  path.join(gameDir, "src"),
  path.join(gamesRoot, "common", "ui"),
  path.join(gamesRoot, "common", "fonts"),
  path.join(gamesRoot, "common", "filters"),
].filter((d) => fs.existsSync(d));

for (const dir of watchDirs) {
  fs.watch(dir, { recursive: true }, (_ev, filename) => {
    if (!filename || !filename.endsWith(".css")) return;
    clearTimeout(cssTimer);
    cssTimer = setTimeout(() => {
      console.log(`[dev-server] CSS degisti (${filename}) -> hot-swap`);
      broadcast("css");
    }, 50);
  });
}

// HTTP + Proxy + SSE sunucusu
const server = http.createServer(async (req, res) => {
  const reqUrl = new URL(req.url || "/", `http://${req.headers.host || "localhost"}`);
  const pathname = decodeURIComponent(reqUrl.pathname);

  if (pathname === "/") {
    res.writeHead(302, { Location: `/${gameName}/` });
    res.end();
    return;
  }

  if (pathname === "/__dev/shim.js") {
    res.writeHead(200, { "Content-Type": "application/javascript; charset=utf-8", "Cache-Control": "no-store" });
    res.end(shimJs);
    return;
  }

  if (pathname === "/__reload") {
    res.writeHead(200, {
      "Content-Type": "text/event-stream",
      "Cache-Control": "no-cache",
      Connection: "keep-alive",
    });
    res.write(": connected\n\n");
    clients.add(res);
    req.on("close", () => clients.delete(res));
    return;
  }

  if (pathname === "/__proxy") {
    const target = reqUrl.searchParams.get("url");
    if (!target || !/^https?:\/\//i.test(target)) {
      res.writeHead(400);
      res.end("Bad proxy target");
      return;
    }
    try {
      const chunks = [];
      for await (const ch of req) chunks.push(ch);
      const body = chunks.length > 0 ? Buffer.concat(chunks) : undefined;
      const headers = {};
      for (const [k, v] of Object.entries(req.headers)) {
        const lk = k.toLowerCase();
        if (lk === "host" || lk === "origin" || lk === "referer" || lk === "connection" || lk === "content-length") continue;
        if (typeof v === "string") headers[k] = v;
      }
      const upstream = await fetch(target, {
        method: req.method,
        headers,
        body: req.method === "GET" || req.method === "HEAD" ? undefined : body,
      });
      const outHeaders = { "Cache-Control": "no-store" };
      const ct = upstream.headers.get("content-type");
      if (ct) outHeaders["Content-Type"] = ct;
      const etag = upstream.headers.get("etag");
      if (etag) outHeaders["ETag"] = etag;
      const buf = Buffer.from(await upstream.arrayBuffer());
      res.writeHead(upstream.status, outHeaders);
      res.end(buf);
    } catch (err) {
      res.writeHead(502);
      res.end(`Proxy error: ${err?.message || err}`);
    }
    return;
  }

  // Statik dosya servisi (gamesRoot altindan — ../common/ dahil)
  let rel = pathname.replace(/^\/+/, "");
  if (rel.endsWith("/") || rel === gameName) {
    rel = path.join(rel, "index.html");
  }
  const abs = path.resolve(gamesRoot, rel);
  if (!abs.startsWith(gamesRoot) || !fs.existsSync(abs) || fs.statSync(abs).isDirectory()) {
    res.writeHead(404);
    res.end("Not found");
    return;
  }

  const ext = path.extname(abs).toLowerCase();
  const mime = MIME[ext] || "application/octet-stream";

  // index.html'e yalniz dev live-reload + CORS proxy shim'ini enjekte et
  if (ext === ".html") {
    let html = fs.readFileSync(abs, "utf-8");
    const inject = '  <script type="module" src="/__dev/shim.js"></script>\n';
    html = html.includes("</head>") ? html.replace("</head>", inject + "</head>") : inject + html;
    res.writeHead(200, { "Content-Type": mime, "Cache-Control": "no-store" });
    res.end(html);
    return;
  }

  res.writeHead(200, { "Content-Type": mime, "Cache-Control": "no-store" });
  fs.createReadStream(abs).pipe(res);
});

server.listen(port, host, () => {
  console.log(`[dev-server] ${gameName} hazir:`);
  console.log(`  Local:   http://localhost:${port}/${gameName}/`);
  if (host === "0.0.0.0" || host === "::") {
    for (const addrs of Object.values(os.networkInterfaces())) {
      for (const a of addrs || []) {
        if (a.family === "IPv4" && !a.internal) {
          console.log(`  Network: http://${a.address}:${port}/${gameName}/`);
        }
      }
    }
  }
  console.log(`[dev-server] CSS hot-swap + TSX live-reload aktif. Durdurmak icin Ctrl+C.`);
});

process.on("SIGINT", async () => {
  await ctx.dispose();
  server.close();
  process.exit(0);
});
