import { i18n, prefs, type DigitoyClient, type I18n, type PrefsStore } from "../core/index.js";

export interface SettingsDialogProps {
  client: DigitoyClient;
  onClose: () => void;
  onLogout?: () => void;
  store?: PrefsStore;
  locale?: I18n;
  languages?: readonly { code: string; label: string }[];
}

const DEFAULT_LANGS = [
  { code: "en", label: "EN" },
  { code: "tr", label: "TR" },
] as const;

// Tum Digitoy board oyunlarinda ortak Ayarlar diyalogu (PrefsStore + I18n + Logout).
export function SettingsDialog({
  client,
  onClose,
  onLogout,
  store = prefs,
  locale = i18n,
  languages = DEFAULT_LANGS,
}: SettingsDialogProps) {
  const curLang = locale.locale.value;
  const pid = client.model.player.value?.PlayerId;

  return (
    <div class="panel col dialog-box dialog-sm">
      <div class="row dialog-header">
        <h2>{locale.t("settings.title")}</h2>
        <button class="sm ghost" onClick={onClose}>{locale.t("ui.close")}</button>
      </div>

      <div class="row dialog-row">
        <div>{locale.t("settings.music")}</div>
        <button
          class={store.music.value ? "sm primary" : "sm secondary"}
          onClick={() => store.toggle("music")}
        >
          {locale.t(store.music.value ? "ui.on" : "ui.off")}
        </button>
      </div>

      <div class="row dialog-row">
        <div>{locale.t("settings.sound")}</div>
        <button
          class={store.sound.value ? "sm primary" : "sm secondary"}
          onClick={() => store.toggle("sound")}
        >
          {locale.t(store.sound.value ? "ui.on" : "ui.off")}
        </button>
      </div>

      <div class="row dialog-row">
        <div>{locale.t("settings.vibrate")}</div>
        <button
          class={store.vibrate.value ? "sm primary" : "sm secondary"}
          onClick={() => store.toggle("vibrate")}
        >
          {locale.t(store.vibrate.value ? "ui.on" : "ui.off")}
        </button>
      </div>

      <div class="row dialog-row">
        <div>{locale.t("settings.language")}</div>
        <div class="row">
          {languages.map((l) => (
            <button
              key={l.code}
              class={curLang === l.code ? "sm primary" : "sm secondary"}
              onClick={() => locale.setLocale(l.code)}
            >
              {l.label}
            </button>
          ))}
        </div>
      </div>

      <div class="row dialog-footer">
        <div class="muted">{pid ? `ID: ${String(pid)}` : ""}</div>
        {onLogout && (
          <button
            class="sm danger"
            onClick={() => {
              onClose();
              onLogout();
            }}
          >
            {locale.t("settings.logout")}
          </button>
        )}
      </div>
    </div>
  );
}
