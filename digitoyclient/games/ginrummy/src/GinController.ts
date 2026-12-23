import {
  DigitoyClient,
  DigitoyController,
  LoginFlow,
  getPlatformDeviceInfo,
  initWebRuntime,
  type ConnectionState,
} from "@digitoy/common/core";
import { CloseReason, ErrorCode, type PlayerState } from "@digitoy/common/protocol";
import manifest from "../digitoy.json";

const SERVER_URL = "https://api.digitoy.co";

// Oyunun tek akis merkezi (Digibo GinController modeli).
// Listener yok, signal yok: DigitoyClient durumunu gunceller, GinController UI'i tazeler.
export class GinController extends DigitoyController {
  readonly login = new LoginFlow(() => this.refresh());
  private _renderFn: (() => void) | null = null;

  bindRenderer(fn: () => void): void {
    this._renderFn = fn;
  }

  refresh(): void {
    this._renderFn?.();
  }

  override onConnectionChanged(_state: ConnectionState): void {
    this.refresh();
  }

  override onSessionReady(): void {
    this.refresh();
  }

  override onPlayerChanged(_next: PlayerState, _prev: PlayerState | null): void {
    this.refresh();
  }

  override onDisconnected(_reason: CloseReason, _willReconnect: boolean): void {
    this.refresh();
  }

  override onError(_endpoint: number, _code: ErrorCode): void {
    this.refresh();
  }
}

export const gin = new GinController();

export function initGame(): DigitoyClient {
  initWebRuntime();
  const device = getPlatformDeviceInfo();
  return DigitoyClient.setup({
    config: {
      gameId: 7,
      remoteUrl: SERVER_URL,
      appVersion: manifest.version || "1.0.0",
      platform: device.platform,
      deviceKey: device.deviceKey,
      deviceKeyMethod: device.deviceKeyMethod,
      migrationKeys: device.migrationKeys,
    },
    controller: gin,
    consoleEchoLogs: __DEV__,
  });
}
