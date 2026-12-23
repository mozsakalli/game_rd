import { render } from "preact";
import { initWebRuntime, registerSharedLibs } from "@digitoy/common/core";
import { AuthOverlays, ConnectionOverlay, DialogStack, FpsCounter } from "@digitoy/common/ui";
import { client, currentScreen, logout } from "./state/appState.js";
import { BootScreen } from "./screens/BootScreen.js";
import { LobbyScreen } from "./screens/LobbyScreen.js";
import { TableScreen } from "./screens/TableScreen.js";

initWebRuntime();
registerSharedLibs();

function App() {
  const screen = currentScreen.value;
  return (
    <>
      {screen === "table" && client.model.table.value ? (
        <TableScreen />
      ) : screen === "lobby" ? (
        <LobbyScreen />
      ) : (
        <BootScreen />
      )}
      <DialogStack />
      <AuthOverlays client={client} />
      <ConnectionOverlay client={client} onReturnToLogin={logout} />
      {__DEV__ && <FpsCounter />}
    </>
  );
}

const root = document.getElementById("app");
if (root) {
  render(<App />, root);
}
