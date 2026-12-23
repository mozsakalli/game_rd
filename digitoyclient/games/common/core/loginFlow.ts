import { DigitoyClient, type LoginOptions } from "./DigitoyClient.js";
import type { AccountConflictInfo, LoginType } from "./model.js";
import { ErrorCode, type BanInfo } from "../protocol/models.g.js";

export type LoginFlowStep =
  | "idle"
  | "booting"
  | "maintenance"
  | "force_update"
  | "soft_update"
  | "privacy"
  | "login"
  | "connecting"
  | "conflict"
  | "banned"
  | "ready";

// Tum Digitoy oyunlarinda ortak, HTML/CSS/UI-framework bagimsiz login akis denetleyicisi.
// Oyun tarafindaki LoginScreen yalniz `step`, `error`, `conflict`, `ban` okur ve aksiyon metodlarini cagirir.
export class LoginFlow {
  step: LoginFlowStep = "idle";
  error: ErrorCode | null = null;
  conflict: AccountConflictInfo | null = null;
  ban: BanInfo | null = null;

  private readonly _onChange?: () => void;
  private _autoLogin = true;
  private _softUpdateSkipped = false;

  constructor(onChange?: () => void) {
    this._onChange = onChange;
  }

  private setStep(next: LoginFlowStep): void {
    this.step = next;
    this._onChange?.();
  }

  // 1) Acilis: HTTP settings -> maintenance / update / privacy kontrolleri -> (varsa) otomatik giris.
  async start(autoLogin = true): Promise<void> {
    this._autoLogin = autoLogin;
    this._softUpdateSkipped = false;
    this.error = null;
    this.conflict = null;
    this.ban = null;
    this.setStep("booting");

    const client = DigitoyClient.instance;
    await client.bootstrap();
    await this.continueAfterBootstrap();
  }

  async retry(): Promise<void> {
    await this.start(this._autoLogin);
  }

  async skipSoftUpdate(): Promise<void> {
    this._softUpdateSkipped = true;
    await this.continueAfterBootstrap();
  }

  async acceptPrivacy(): Promise<void> {
    DigitoyClient.instance.acceptPrivacy();
    await this.continueAfterBootstrap();
  }

  loginGuest(): Promise<void> {
    return this.doLogin("guest");
  }

  loginFacebook(fbToken: string): Promise<void> {
    return this.doLogin("facebook", { fbToken });
  }

  loginApple(appleToken: string): Promise<void> {
    return this.doLogin("apple", { appleToken });
  }

  async resolveConflict(keepPlayerId: bigint): Promise<void> {
    this.error = null;
    this.setStep("connecting");
    const client = DigitoyClient.instance;
    const res = await client.resolveConflict(keepPlayerId);
    this.handleAuthOutcome(res);
  }

  private async continueAfterBootstrap(): Promise<void> {
    const client = DigitoyClient.instance;

    if (client.settings?.maintenance) {
      this.setStep("maintenance");
      return;
    }

    const upd = client.checkUpdate();
    if (upd === "force") {
      this.setStep("force_update");
      return;
    }
    if (upd === "soft" && !this._softUpdateSkipped) {
      this.setStep("soft_update");
      return;
    }

    if (client.isPrivacyChanged()) {
      this.setStep("privacy");
      return;
    }

    // Daha once guest giris yapilmissa otomatik devam et; aksi halde login butonlarini goster.
    if (this._autoLogin && client.lastAuthType === "guest") {
      await this.doLogin("guest");
      return;
    }

    this.setStep("login");
  }

  private async doLogin(type: LoginType, opts: LoginOptions = {}): Promise<void> {
    this.error = null;
    this.conflict = null;
    this.ban = null;
    this.setStep("connecting");

    const client = DigitoyClient.instance;
    const res = await client.login(type, opts);
    this.handleAuthOutcome(res);
  }

  private handleAuthOutcome(res: { Error?: ErrorCode | null; Ban?: BanInfo | null } | null): void {
    const client = DigitoyClient.instance;

    if (client.isSessionReady) {
      this.error = null;
      this.conflict = null;
      this.ban = null;
      this.setStep("ready");
      return;
    }

    if (res?.Error === ErrorCode.AccountConflict) {
      this.conflict = client.conflict;
      this.setStep("conflict");
      return;
    }

    if (res?.Error === ErrorCode.Banned) {
      this.ban = res.Ban ?? null;
      this.error = ErrorCode.Banned;
      this.setStep("banned");
      return;
    }

    this.error = client.lastError ?? res?.Error ?? ErrorCode.NoInternet;
    this.setStep("login");
  }
}
