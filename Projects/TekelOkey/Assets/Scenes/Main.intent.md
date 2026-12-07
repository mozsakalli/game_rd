# Main.scene — intent (APPEND-ONLY)

## 2026-10 — Binding goku: `Binding` component → `<alan>@bind` prop
- Prompt: modul-binding yeniden tasarimi (Faz 1). Eski `Binding` component'leri kaldirildi; hedef alanin yanina
  `text@bind: <yol>` yazildi. YAML elle duzenlendi (RPC'de @bind yazimi Faz 2'de gelecek; bu istisnadir).
- Yapi: GO 19 Label → `text@bind: Nick` (context: GO 18 ustundeki `MEModule`, tipli property `Nick`).
  GO 61 → `text@bind: UnreadMessageCount`, GO 85 → `text@bind: UnreadContactMessageCount` (modulleri henuz yok;
  bag cozulene kadar sessiz).
- INVARIANTLAR: modul `BindingContext`'ten turer, gorsel bilmez; gorunumler yalniz `@bind` yoluyla okur; sozluk
  anahtari ("name") degil, modul property adi ("Nick") kullanilir.
- Dogrulama: editor acilis testleri `[binding] 100 PASS`; sahne gorsel kontrolu kullanicida.
