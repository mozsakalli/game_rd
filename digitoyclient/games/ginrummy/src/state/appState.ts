import { signal } from "@preact/signals";
import { DigitoyClient, getPlatformDeviceInfo } from "@digitoy/common/core";
import {
  Endpoint,
  type OnlineStatsRequest,
  type OnlineStatsResponse,
} from "@digitoy/common/protocol";
import manifest from "../../digitoy.json";

export type ScreenId = "boot" | "lobby" | "table";
export type ServerEnv = "prod" | "test";

const SERVER_URLS: Record<ServerEnv, string> = {
  prod: "https://api.digitoy.co",
  test: "https://test-node.digitoy.co",
};

const DEV_SERVER_KEY = "__dev_server__";

function loadInitialServerEnv(): ServerEnv {
  if (!__DEV__) return "prod";
  try {
    return localStorage.getItem(DEV_SERVER_KEY) === "test" ? "test" : "prod";
  } catch {
    return "prod";
  }
}

export const currentScreen = signal<ScreenId>("boot");
export const serverEnv = signal<ServerEnv>(loadInitialServerEnv());
export const onlineStats = signal<OnlineStatsResponse | null>(null);

const device = getPlatformDeviceInfo();

export const client = new DigitoyClient({
  config: {
    gameId: 7,
    remoteUrl: SERVER_URLS[serverEnv.value],
    appVersion: manifest.version || "1.0.0",
    platform: device.platform,
    deviceKey: device.deviceKey,
    deviceKeyMethod: device.deviceKeyMethod,
    migrationKeys: device.migrationKeys,
  },
  consoleEchoLogs: __DEV__,
});

export async function refreshOnlineStats(): Promise<void> {
  const req: OnlineStatsRequest = { $type: "OnlineStatsRequest", BitCount: 0 };
  const res = await client.send<OnlineStatsResponse>(Endpoint.LobbyGetOnlineStats, req);
  if (res) onlineStats.value = res;
}

export async function refreshLobby(): Promise<void> {
  await Promise.all([client.loadPlayer(), refreshOnlineStats()]);
}

export function logout(): void {
  onlineStats.value = null;
  client.logout();
  currentScreen.value = "boot";
}

client.on("sessionReady", () => {
  currentScreen.value = "lobby";
  void refreshOnlineStats();
});

export async function toggleServerEnv(): Promise<void> {
  if (!__DEV__) return;
  const next: ServerEnv = serverEnv.value === "test" ? "prod" : "test";
  serverEnv.value = next;
  try { localStorage.setItem(DEV_SERVER_KEY, next); } catch { /* ignore */ }
  client.setServer(SERVER_URLS[next]);
  await client.bootstrap();
}
