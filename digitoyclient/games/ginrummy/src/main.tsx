import { render } from "preact";
import { DigitoyClient, formatCompact } from "@digitoy/common/core";
import { gin, initGame } from "./GinController.js";
import { LoginScreen } from "./screens/LoginScreen.js";

// Web tarayici icin <meta name="design-size"> olceklemesi (native host'ta no-op).
function setupWebViewport(): void {
  const isNative = typeof (globalThis as { digitoy?: { inflateRaw?: unknown } }).digitoy?.inflateRaw === "function";
  if (isNative || typeof window === "undefined" || typeof document === "undefined") return;

  const meta = document.querySelector('meta[name="design-size"]')?.getAttribute("content");
  const match = meta?.match(/^(\d+)x(\d+)$/);
  const dw = match ? Number(match[1]) : 1280;
  const dh = match ? Number(match[2]) : 720;

  const apply = () => {
    const scale = Math.min(window.innerWidth / dw, window.innerHeight / dh);
    const lw = window.innerWidth / scale;
    const lh = window.innerHeight / scale;
    document.body.style.cssText =
      `position:fixed;left:0;top:0;width:${lw}px;height:${lh}px;` +
      `transform-origin:0 0;transform:scale(${scale});overflow:hidden;`;
  };
  apply();
  window.addEventListener("resize", apply);
}

function handleLogout(): void {
  DigitoyClient.instance.logout();
  gin.login.step = "login";
  gin.refresh();
}

function App() {
  const client = DigitoyClient.instance;
  if (!client.isSessionReady) {
    return <LoginScreen />;
  }

  const nick = client.player?.Nick || (client.player ? `M${client.player.PlayerId}` : "");
  const balance = client.inventory.balance;
  const currency = client.inventory.mainCurrency ?? "";

  return (
    <div class="boot">
      <h1>Gin Rummy</h1>
      <div class="boot-info">
        Player: {nick} | {currency}: {formatCompact(balance)}
      </div>
      <button class="btn btn-ghost" onClick={handleLogout}>
        Log Out
      </button>
    </div>
  );
}

const root = document.getElementById("app")!;
const renderApp = () => render(<App />, root);

setupWebViewport();
initGame();
gin.bindRenderer(renderApp);
renderApp();
void gin.login.start();
