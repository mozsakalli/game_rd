import { ErrorCode } from "@digitoy/common/protocol";
import { client, serverEnv, toggleServerEnv } from "../state/appState.js";

function errorName(code: number | null | undefined): string {
  if (code == null || code === ErrorCode.None) return "";
  for (const [k, v] of Object.entries(ErrorCode)) {
    if (v === code) return `${k} (${code})`;
  }
  return String(code);
}

export function BootScreen() {
  const conn = client.model.connection.value;
  const nick = client.model.player.value?.Nick;
  const err = errorName(client.model.lastError.value);
  const busy = conn === "connecting";

  const onGuestClick = async () => {
    if (busy) return;
    await client.bootstrap();
    await client.login("guest");
  };

  return (
    <div class="screen center col">
      {__DEV__ && (
        <button class="sm ghost dev-server-toggle" onClick={() => { void toggleServerEnv(); }}>
          Server: {serverEnv.value === "test" ? "Test" : "Prod"}
        </button>
      )}
      <h1>GinRummy Extra</h1>
      <div class="muted">
        {nick ? `${nick} (${conn})` : err ? `Error: ${err}` : busy ? "Connecting..." : "Ready"}
      </div>
      <button class="primary" disabled={busy} onClick={() => { void onGuestClick(); }}>
        {busy ? "Connecting..." : "Play as Guest"}
      </button>
    </div>
  );
}
