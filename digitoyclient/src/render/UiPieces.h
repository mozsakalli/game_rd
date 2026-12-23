#pragma once

#include <cstdint>

namespace dc {

// digiplay/core/UiPieces.cs birebir C++20 portu:
// Prosedurel SDF UI parcalari: ceyrek disk kose (Corner), genis-spread golge kosesi (Shadow),
// duz beyaz kare (Solid). Font atlasina dogrudan piser -> kutu + kenarlik + golge + MTSDF metin
// ayni doku ve ayni ~15 satirlik kucuk shader'la TEK draw call'da birlesir.
struct UiPieces {
    // Bolgeye goreli parca yerlesimi (px). Aralarda 8px pad + 4px bilinear apron.
    static constexpr int kCornerX = 0;
    static constexpr int kCornerY = 0;
    static constexpr int kCornerSize = 128;
    static constexpr float kCornerRadius = 88.0f;
    static constexpr float kCornerSpread = 64.0f;

    static constexpr int kShadowX = 136;
    static constexpr int kShadowY = 0;
    static constexpr int kShadowSize = 128;
    static constexpr float kShadowRadius = 64.0f;
    static constexpr float kShadowSpread = 128.0f;

    static constexpr int kSolidX = 272;
    static constexpr int kSolidY = 0;
    static constexpr int kSolidSize = 32;

    static constexpr int kTailX = 312;
    static constexpr int kTailY = 0;
    static constexpr int kTailSize = 128;
    static constexpr float kTailMargin = 32.0f;
    static constexpr float kTailWidth = 32.0f;
    static constexpr float kTailHeight = 64.0f;
    static constexpr float kTailSpread = 128.0f;

    static constexpr int kRegionW = 440;
    static constexpr int kRegionH = 128;
    static constexpr int kApron = 4;

    // RGBA8 atlas tamponuna (ox, oy) konumuna tum parcalari pisirir (4 kanala ayni SDF -> median == a).
    static void bakeRegionRgba(uint8_t* atlasRgba, int atlasW, int atlasH, int ox, int oy);

    // Iki kose yaricapini 0.25px hassasiyetle tek float32'ye (24-bit mantissa) kayipsiz paketler (0..1023.75 px).
    static float packRadiusPair(float rLeft, float rRight);

    // digiplay UiPieces.Fragment birebir DSL govdesi (~17 satir; sdRoundedBox yok!).
    static const char* fragmentBody();
    // Lazy varyantlar (temel UiShader'a dokunmaz, normal kutulara 0 maliyet):
    static const char* imageClipFragmentBody();
    static const char* shadowCutFragmentBody();
};

} // namespace dc
