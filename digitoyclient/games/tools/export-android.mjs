// Android Studio'dan dogrudan acilabilir Android projesi olusturur / gunceller.
// Kullanim: node ../tools/export-android.mjs [--dev] [--out <klasor>]
import fs from "node:fs";
import path from "node:path";
import { execFileSync, execSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const toolsDir = path.dirname(fileURLToPath(import.meta.url));
const clientRoot = path.resolve(toolsDir, "..", "..");
const templateDir = path.join(clientRoot, "platforms", "android");
const cmakeFile = path.join(clientRoot, "CMakeLists.txt").replace(/\\/g, "/");
const packagerExe = path.join(clientRoot, "build", process.platform === "win32" ? "digitoyclient.exe" : "digitoyclient");

const args = process.argv.slice(2);
const isDev = args.includes("--dev");
const outIdx = args.indexOf("--out");
const gameDir = process.cwd();
const outDir = outIdx >= 0 && args[outIdx + 1]
  ? path.resolve(gameDir, args[outIdx + 1])
  : path.join(gameDir, "build", "android");

const manifestPath = path.join(gameDir, "digitoy.json");
if (!fs.existsSync(manifestPath)) {
  console.error(`[export-android] digitoy.json not found in ${gameDir}`);
  process.exit(1);
}
const manifest = JSON.parse(fs.readFileSync(manifestPath, "utf8"));
const appName = manifest.name || path.basename(gameDir);
const appId = manifest.id || `com.digitoy.${path.basename(gameDir)}`;
const appVersion = manifest.version || "1.0.0";
const appVersionCode = Number.isFinite(manifest.versionCode) ? Number(manifest.versionCode) : 1;

function copyFileIfExists(src, dst) {
  if (!fs.existsSync(src)) return;
  fs.mkdirSync(path.dirname(dst), { recursive: true });
  fs.copyFileSync(src, dst);
}

function copyDirRecursive(src, dst) {
  if (!fs.existsSync(src)) return;
  fs.mkdirSync(dst, { recursive: true });
  for (const ent of fs.readdirSync(src, { withFileTypes: true })) {
    const s = path.join(src, ent.name);
    const d = path.join(dst, ent.name);
    if (ent.isDirectory()) copyDirRecursive(s, d);
    else fs.copyFileSync(s, d);
  }
}

// 1) Eski tree-shaken asset kalintilarini temizle ve oyunun JS bundle'ini derle
fs.rmSync(path.join(gameDir, "dist", "assets"), { recursive: true, force: true });
console.log(`[export-android] Building ${appName} (${isDev ? "dev" : "release"})...`);
execSync(isDev ? "npm run build:dev" : "npm run build", { cwd: gameDir, stdio: "inherit" });

// 2) Android Studio proje iskeletini kopyala / guncelle (.gradle, .idea, app/build, app/.cxx korunur)
fs.mkdirSync(outDir, { recursive: true });
for (const f of ["build.gradle.kts", "settings.gradle.kts", "gradle.properties", "local.properties"]) {
  copyFileIfExists(path.join(templateDir, f), path.join(outDir, f));
}
copyDirRecursive(path.join(templateDir, "gradle"), path.join(outDir, "gradle"));
copyDirRecursive(path.join(templateDir, "app", "src"), path.join(outDir, "app", "src"));

// app/build.gradle.kts -> applicationId, versionName, versionCode ve mutlak CMakeLists.txt yolu
const gradleTpl = fs.readFileSync(path.join(templateDir, "app", "build.gradle.kts"), "utf8");
const gradleOut = gradleTpl
  .replace(
    /applicationId\s*=\s*[^\r\n]+/,
    `applicationId = (project.findProperty("dcAppId") as String?) ?: "${appId}"`,
  )
  .replace(/versionCode\s*=\s*\d+/, `versionCode = ${appVersionCode}`)
  .replace(/versionName\s*=\s*"[^"]*"/, `versionName = "${appVersion}"`)
  .replace(
    /path\s*=\s*file\("[^"]+"\)/,
    `path = file("${cmakeFile}")`,
  );
fs.mkdirSync(path.join(outDir, "app"), { recursive: true });
fs.writeFileSync(path.join(outDir, "app", "build.gradle.kts"), gradleOut, "utf8");

// AndroidManifest.xml -> android:label
const xmlPath = path.join(outDir, "app", "src", "main", "AndroidManifest.xml");
if (fs.existsSync(xmlPath)) {
  const xml = fs.readFileSync(xmlPath, "utf8")
    .replace(/android:label="[^"]*"/, `android:label="${appName}"`);
  fs.writeFileSync(xmlPath, xml, "utf8");
}

// 3) Guncel game.pak uret
const pakPath = path.join(outDir, "app", "src", "main", "assets", "game.pak");
fs.mkdirSync(path.dirname(pakPath), { recursive: true });
if (!fs.existsSync(packagerExe)) {
  console.error(`[export-android] Packager not found: ${packagerExe} (run digitoyclient/build.cmd first)`);
  process.exit(1);
}
execFileSync(packagerExe, ["--pack", gameDir, pakPath], { stdio: "inherit" });

console.log(`[export-android] Ready for Android Studio -> ${outDir}`);
