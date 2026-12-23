import type { VNode } from "preact";
import { useState } from "preact/hooks";
import {
  formatCompact,
  formatDuration,
  i18n,
  type AccountConflictInfo,
  type DigitoyClient,
  type I18n,
} from "../core/index.js";
import { ErrorCode, type BanInfo } from "../protocol/models.g.js";

export type AuthOverlayKind = "maintenance" | "forceUpdate" | "softUpdate" | "banned" | "conflict";

export interface AuthOverlayContext {
  kind: AuthOverlayKind;
  conflict?: AccountConflictInfo | null;
  ban?: BanInfo | null;
  resolveConflict: (keepPlayerId: bigint) => void;
  dismissSoftUpdate: () => void;
  openStore?: () => void;
}

export interface AuthOverlaysProps {
  client: DigitoyClient;
  locale?: I18n;
  onOpenStore?: () => void;
  // Oyun isterse kendi ozel gorsel/animasyonlu diyalogunu verip tam override yapabilir.
  render?: (ctx: AuthOverlayContext) => VNode | null;
}

// Maintenance, Force/Soft Update, Banned ve AccountConflict durumlarini tek merkezden yonetir.
export function AuthOverlays({ client, locale = i18n, onOpenStore, render }: AuthOverlaysProps) {
  const [softDismissed, setSoftDismissed] = useState(false);

  const settings = client.model.settings.value;
  const auth = client.model.auth.value;
  const conflict = client.model.conflict.value;
  const updateReq = client.checkUpdate();

  let kind: AuthOverlayKind | null = null;
  if (settings?.maintenance) kind = "maintenance";
  else if (updateReq === "force") kind = "forceUpdate";
  else if (auth?.Error === ErrorCode.Banned) kind = "banned";
  else if (conflict && (conflict.current || conflict.target)) kind = "conflict";
  else if (updateReq === "soft" && !softDismissed) kind = "softUpdate";

  if (!kind) return null;

  const ctx: AuthOverlayContext = {
    kind,
    conflict,
    ban: auth?.Ban ?? null,
    resolveConflict: (keepPlayerId) => { void client.resolveConflict(keepPlayerId); },
    dismissSoftUpdate: () => setSoftDismissed(true),
    openStore: onOpenStore,
  };

  if (render) return render(ctx);

  const banRemainingMs = auth?.Ban?.ExpiresAt
    ? Math.max(0, Number(auth.Ban.ExpiresAt) - client.model.serverNow())
    : 0;

  return (
    <div class="modal">
      <div class="panel col center">
        {kind === "maintenance" && (
          <>
            <h2>{locale.t("app.maintenance_title")}</h2>
            <div class="muted">{locale.t("app.maintenance_body")}</div>
          </>
        )}

        {kind === "forceUpdate" && (
          <>
            <h2>{locale.t("app.update_title")}</h2>
            <div class="muted">{locale.t("app.update_force_body")}</div>
            {onOpenStore && (
              <button class="primary" onClick={onOpenStore}>
                {locale.t("app.update_now")}
              </button>
            )}
          </>
        )}

        {kind === "softUpdate" && (
          <>
            <h2>{locale.t("app.update_title")}</h2>
            <div class="muted">{locale.t("app.update_soft_body")}</div>
            <div class="row">
              {onOpenStore && (
                <button class="primary" onClick={onOpenStore}>
                  {locale.t("app.update_now")}
                </button>
              )}
              <button class="ghost" onClick={ctx.dismissSoftUpdate}>
                {locale.t("app.later")}
              </button>
            </div>
          </>
        )}

        {kind === "banned" && (
          <>
            <h2>{locale.t("auth.banned_title")}</h2>
            <div class="muted">
              {banRemainingMs > 0
                ? locale.t("auth.banned_until", [formatDuration(banRemainingMs)])
                : locale.t("auth.banned_permanent")}
            </div>
          </>
        )}

        {kind === "conflict" && conflict && (
          <>
            <h2>{locale.t("auth.conflict_title")}</h2>
            <div class="muted">{locale.t("auth.conflict_body")}</div>
            <div class="row">
              {conflict.current && (
                <div class="panel col center">
                  <div class="muted">{locale.t("auth.conflict_current")}</div>
                  <h2>{conflict.current.Nick || `#${String(conflict.current.PlayerId ?? 0n)}`}</h2>
                  <div class="muted">{formatCompact(conflict.current.CurrencyAmount ?? 0n)}</div>
                  <button
                    class="secondary"
                    onClick={() => ctx.resolveConflict(conflict.current!.PlayerId ?? 0n)}
                  >
                    {locale.t("auth.conflict_keep")}
                  </button>
                </div>
              )}
              {conflict.target && (
                <div class="panel col center">
                  <div class="muted">{locale.t("auth.conflict_target")}</div>
                  <h2>{conflict.target.Nick || `#${String(conflict.target.PlayerId ?? 0n)}`}</h2>
                  <div class="muted">{formatCompact(conflict.target.CurrencyAmount ?? 0n)}</div>
                  <button
                    class="primary"
                    onClick={() => ctx.resolveConflict(conflict.target!.PlayerId ?? 0n)}
                  >
                    {locale.t("auth.conflict_keep")}
                  </button>
                </div>
              )}
            </div>
          </>
        )}
      </div>
    </div>
  );
}
