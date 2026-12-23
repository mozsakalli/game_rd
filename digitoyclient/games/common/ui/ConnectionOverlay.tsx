import type { VNode } from "preact";
import type { DigitoyClient, ReconnectProgress } from "../core/index.js";
import { CloseReason } from "../protocol/models.g.js";

export type OverlayPhase = "reconnecting" | "dead" | "killed";

export interface ConnectionOverlayContext {
  phase: OverlayPhase;
  reason: CloseReason | null;
  progress: ReconnectProgress | null;
  retry: () => void;
  returnToLogin: () => void;
}

export interface ConnectionOverlayLabels {
  reconnectingTitle?: string;
  reconnectingSubtitle?: string;
  disconnectedTitle?: string;
  disconnectedSubtitle?: string;
  reconnectButton?: string;
  anotherLoginMessage?: string;
  idleTimeoutMessage?: string;
  kickedMessage?: string;
  sessionEndedTitle?: string;
  backToLoginButton?: string;
}

export interface ConnectionOverlayProps {
  client: DigitoyClient;
  onReturnToLogin: () => void;
  labels?: ConnectionOverlayLabels;
  // Oyun isterse kendi ozel gorsel/animasyonlu overlay'ini verip tam override yapabilir.
  render?: (ctx: ConnectionOverlayContext) => VNode | null;
}

function defaultKilledMessage(reason: CloseReason | null, labels: ConnectionOverlayLabels): string {
  switch (reason) {
    case CloseReason.AnotherLogin:
      return labels.anotherLoginMessage ?? "Signed in from another device.";
    case CloseReason.IdleTimeout:
      return labels.idleTimeoutMessage ?? "Session timed out due to inactivity.";
    case CloseReason.Kicked:
      return labels.kickedMessage ?? "Disconnected by server.";
    default:
      return labels.disconnectedSubtitle ?? "Your session has ended.";
  }
}

// Aktif oturum koptugunda alt ekran etkilesimini kapatan ortak baglanti katmani.
// Login ekranindayken (idle / connecting) hic acilmaz.
export function ConnectionOverlay({ client, onReturnToLogin, labels = {}, render }: ConnectionOverlayProps) {
  const conn = client.model.connection.value;
  const reason = client.model.disconnectReason.value;
  const progress = client.model.reconnectProgress.value;

  if (conn !== "reconnecting" && conn !== "dead" && conn !== "killed") return null;
  if (conn === "killed" && reason === CloseReason.Logout) return null;

  const ctx: ConnectionOverlayContext = {
    phase: conn,
    reason,
    progress,
    retry: () => client.retryReconnect(),
    returnToLogin: onReturnToLogin,
  };

  if (render) return render(ctx);

  return (
    <div class="modal">
      <div class="panel col center">
        {conn === "reconnecting" && (
          <>
            <h2>{labels.reconnectingTitle ?? "Reconnecting..."}</h2>
            <div class="muted">
              {progress
                ? `${labels.reconnectingSubtitle ?? "Attempt"} ${progress.attempt}/${progress.maxAttempts}`
                : (labels.reconnectingSubtitle ?? "Please wait")}
            </div>
          </>
        )}

        {conn === "dead" && (
          <>
            <h2>{labels.disconnectedTitle ?? "Connection Lost"}</h2>
            <div class="muted">{labels.disconnectedSubtitle ?? "Please check your internet connection."}</div>
            <div class="row">
              <button class="primary" onClick={ctx.retry}>
                {labels.reconnectButton ?? "Reconnect"}
              </button>
              <button class="ghost" onClick={ctx.returnToLogin}>
                {labels.backToLoginButton ?? "Back to Login"}
              </button>
            </div>
          </>
        )}

        {conn === "killed" && (
          <>
            <h2>{labels.sessionEndedTitle ?? "Session Ended"}</h2>
            <div class="muted">{defaultKilledMessage(reason, labels)}</div>
            <button class="primary" onClick={ctx.returnToLogin}>
              {labels.backToLoginButton ?? "Back to Login"}
            </button>
          </>
        )}
      </div>
    </div>
  );
}
