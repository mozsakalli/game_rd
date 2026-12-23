# Digitoy Games — CSS & Tema Sözleşmesi

Tüm oyunlarda (`games/<oyun>`) ortak, sade ve temalanabilir arayüz disiplini.

## 1. Üç Katmanlı Yükleme Sırası

`index.html` içinde her zaman şu sıra izlenir:

```html
<link rel="stylesheet" href="../common/filters/filters.css" />
<link rel="stylesheet" href="../common/fonts/fonts.css" />
<link rel="stylesheet" href="../common/ui/base.css" />
<link rel="stylesheet" href="./src/style.css" />
```

1. **`common/ui/base.css`**: Tüm oyunlarda ortak olan gerçek temel. Reset, default font (`regular`), HTML tag stilleri (`button`, `input`, `h1`, `h2`) ve küçük sabit bir yapı/varyant sözlüğü içerir. Tüm renk, yüzey, köşe yarıçapı ve fontlar `var(--*)` üzerinden okunur.
2. **`<oyun>/src/style.css` (ve varsa `theme.css`)**: Oyuna özel görsel kimlik.
   - Sadece renk/yüzey/radius değiştirmek için `:root { --bg: ...; --accent: ...; }` ezilir.
   - Bir elemanın şeklini/efektini değiştirmek için doğrudan seçici ezilir (ör. `button.primary { filter: shine(...); }`).
3. **Canlı (runtime) tema değişimi**: Kök `#app` üzerine tema sınıfı takılır (`.theme-emerald`, `.theme-royal` vb.) ve tema kuralları `.theme-royal .panel { ... }` şeklinde yazılır.

## 2. Sınıf İsimlendirme Kuralları

- **Her elemana yeni class uydurma.** Ortak tag + evrensel sıfat yeterliyse onu kullan:
  - `<button class="primary">Play</button>` (`.play-btn`, `.ok-btn` uydurma)
  - `<h1>GinRummy Extra</h1>` (`.boot-title` uydurma)
  - `<div class="muted">...</div>` (`.boot-sub` uydurma)
- **Sabit ortak sözlük (`base.css`)**:
  - Buton varyantları: `.primary`, `.secondary`, `.ghost`, `.danger`, `.sm`, `.lg`
  - Yerleşim & kaplar: `.screen`, `.row`, `.col`, `.center`, `.panel`, `.modal`, `.muted`
- **Özel sınıf** yalnızca gerçekten ekrana/oyuna özgü tekil bir bileşen veya konumlandırma varsa açılır (ör. `.card-hand`, `.dev-server-toggle`).

## 3. Inline `style` Kesin Sınırı

- **Statik tasarım için inline `style` YASAK** (renk, padding, margin, font, radius, flex düzeni her zaman CSS'te).
- **Inline `style` yalnız runtime'da hesaplanan dinamik değerler için**: kart uçuş/sürükleme `transform`, progress bar yüzdesi (`width: ${pct}%`), dinamik `zIndex`.
