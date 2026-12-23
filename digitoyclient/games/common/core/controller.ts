import type {
  AuthResult,
  CloseReason,
  ConfigKey,
  ConfigResult,
  ErrorCode,
  EventExecutionResult,
  OnlineStatsResponse,
  PlayerState,
  TableState,
} from "../protocol/models.g.js";
import type { ConnectionState, LoginStep } from "./model.js";

// Oyun tarafinin miras alip yalniz ilgilendigi metodlari override ettigi ana denetleyici.
// Listener / unsubscribe yok: DigitoyClient once kendi durumunu gunceller, sonra ilgili metodu cagirir.
export class DigitoyController {
  onConnectionChanged(_state: ConnectionState): void {}
  onLoginStepChanged(_step: LoginStep): void {}
  onDisconnected(_reason: CloseReason, _willReconnect: boolean): void {}
  onReconnecting(_attempt: number, _maxAttempts: number): void {}
  onAuth(_result: AuthResult): void {}
  onSessionReady(): void {}
  onConfigChanged(_key: ConfigKey, _result: ConfigResult): void {}
  onPlayerChanged(_next: PlayerState, _prev: PlayerState | null): void {}
  onTableChanged(_table: TableState | null): void {}
  onOnlineStatsChanged(_stats: OnlineStatsResponse | null): void {}
  onLocaleChanged(_locale: string): void {}
  onEventResult(_eventId: string, _result: EventExecutionResult): void {}
  onError(_endpoint: number, _code: ErrorCode): void {}
  onPush(_payload: unknown): void {}
}
