import { gin } from "../GinController.js";

// Sifir is mantigi: yalniz common/core LoginFlow durumunu cizer ve butonlari ona baglar.
export function LoginScreen() {
  const flow = gin.login;

  return (
    <div class="boot">
      <h1>Gin Rummy</h1>

      {flow.step === "booting" && (
        <div class="boot-info">Loading...</div>
      )}

      {flow.step === "connecting" && (
        <div class="boot-info">Connecting...</div>
      )}

      {flow.step === "maintenance" && (
        <>
          <div class="boot-info">Servers are currently under maintenance.</div>
          <button class="btn" onClick={() => void flow.retry()}>Retry</button>
        </>
      )}

      {flow.step === "force_update" && (
        <div class="boot-info">A new version is required to continue.</div>
      )}

      {flow.step === "soft_update" && (
        <>
          <div class="boot-info">A newer version is available.</div>
          <button class="btn btn-ghost" onClick={() => void flow.skipSoftUpdate()}>Later</button>
        </>
      )}

      {flow.step === "privacy" && (
        <>
          <div class="boot-info">Privacy policy has been updated.</div>
          <button class="btn" onClick={() => void flow.acceptPrivacy()}>Accept</button>
        </>
      )}

      {flow.step === "banned" && (
        <div class="boot-err">
          {flow.ban?.ExpiresAt ? "Account temporarily suspended." : "Account permanently suspended."}
        </div>
      )}

      {flow.step === "conflict" && flow.conflict && (
        <>
          <div class="boot-info">Choose which account to keep:</div>
          {flow.conflict.current?.PlayerId != null && (
            <button class="btn" onClick={() => void flow.resolveConflict(flow.conflict!.current!.PlayerId!)}>
              Current: {flow.conflict.current.Nick || `M${flow.conflict.current.PlayerId}`}
            </button>
          )}
          {flow.conflict.target?.PlayerId != null && (
            <button class="btn btn-ghost" onClick={() => void flow.resolveConflict(flow.conflict!.target!.PlayerId!)}>
              Linked: {flow.conflict.target.Nick || `M${flow.conflict.target.PlayerId}`}
            </button>
          )}
        </>
      )}

      {(flow.step === "login" || flow.step === "idle") && (
        <button class="btn" onClick={() => void flow.loginGuest()}>Play as Guest</button>
      )}

      {flow.error != null && flow.step !== "banned" && (
        <div class="boot-err">Error: {flow.error}</div>
      )}
    </div>
  );
}
