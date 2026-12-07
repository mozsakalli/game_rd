# Main.scene — intent (APPEND-ONLY)

## 2026-10 — Binding goku: `Binding` + `BindingContext(ModelType)` → `<alan>@bind` prop
- Prompt: modul-binding yeniden tasarimi (Faz 1). `ConnectionModule` artik `BindingContext`'ten turer; ayri
  `BindingContext` component'i ve `ModelType` kaldirildi. YAML elle duzenlendi (RPC'de @bind yazimi Faz 2'de).
- Yapi: GO 2 `ConnectionModule`; GO 3 StatusLabel TextSprite `Text@bind: Status`; GO 4 Spinner TextSprite
  `Active@bind: IsBusy` (Active pseudo hedef: kendi GO'sunu acar/kapar).
- INVARIANTLAR: `Text@loc` authored metin edit onizlemesidir, play'de `@bind` ustune yazar. Property kaynaklari
  edit modunda okunmaz (oyun kodu).
- Dogrulama: editor acilis testleri `[binding] 100 PASS`; sahne gorsel kontrolu kullanicida.
