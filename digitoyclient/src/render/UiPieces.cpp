#include "render/UiPieces.h"

#include <algorithm>
#include <cmath>

namespace dc {

namespace {

void bakeDiscRgba(uint8_t* rgba, int atlasW, int atlasH, int px, int py, int size, float radius, float spread) {
    for (int y = -UiPieces::kApron; y < size + UiPieces::kApron; y++) {
        int ay = py + y;
        if (ay < 0 || ay >= atlasH) continue;
        for (int x = -UiPieces::kApron; x < size + UiPieces::kApron; x++) {
            int ax = px + x;
            if (ax < 0 || ax >= atlasW) continue;
            float fx = static_cast<float>(x) + 0.5f;
            float fy = static_cast<float>(y) + 0.5f;
            float d = std::sqrt(fx * fx + fy * fy);
            float v = std::clamp(0.5f + (radius - d) / spread, 0.0f, 1.0f);
            uint8_t b = static_cast<uint8_t>(v * 255.0f + 0.5f);
            size_t o = (static_cast<size_t>(ay) * atlasW + ax) * 4;
            rgba[o + 0] = b;
            rgba[o + 1] = b;
            rgba[o + 2] = b;
            rgba[o + 3] = b;
        }
    }
}

} // namespace

void UiPieces::bakeRegionRgba(uint8_t* atlasRgba, int atlasW, int atlasH, int ox, int oy) {
    bakeDiscRgba(atlasRgba, atlasW, atlasH, ox + kCornerX, oy + kCornerY, kCornerSize, kCornerRadius, kCornerSpread);
    bakeDiscRgba(atlasRgba, atlasW, atlasH, ox + kShadowX, oy + kShadowY, kShadowSize, kShadowRadius, kShadowSpread);

    for (int y = 0; y < kSolidSize; y++) {
        int ay = oy + kSolidY + y;
        if (ay < 0 || ay >= atlasH) continue;
        for (int x = 0; x < kSolidSize; x++) {
            int ax = ox + kSolidX + x;
            if (ax < 0 || ax >= atlasW) continue;
            size_t o = (static_cast<size_t>(ay) * atlasW + ax) * 4;
            atlasRgba[o + 0] = 255;
            atlasRgba[o + 1] = 255;
            atlasRgba[o + 2] = 255;
            atlasRgba[o + 3] = 255;
        }
    }

    // Konusma balonu kuyrugu (Tail) SDF parcasi (digiplay UiPieces.BakeTail ile birebir)
    const float T = kTailWidth, H = kTailHeight, M = kTailMargin;
    const float rc = (T * T + H * H) / (2.0f * T);
    const float cx = T - rc, cy = H, kx = rc - T;
    for (int y = -kApron; y < kTailSize + kApron; y++) {
        int ay = oy + kTailY + y;
        if (ay < 0 || ay >= atlasH) continue;
        for (int x = -kApron; x < kTailSize + kApron; x++) {
            int ax = ox + kTailX + x;
            if (ax < 0 || ax >= atlasW) continue;
            float lx = static_cast<float>(x) + 0.5f - M;
            float ly = static_cast<float>(y) + 0.5f - M;
            float dTop = lx >= 0.0f ? std::fabs(ly) : std::sqrt(lx * lx + ly * ly);
            float dLeft = ly >= H ? std::fabs(lx - T) : std::sqrt((lx - T) * (lx - T) + (ly - H) * (ly - H));
            float vx = lx - cx, vy = ly - cy;
            float len = std::sqrt(vx * vx + vy * vy);
            bool onArc = vy <= 0.0f && vx > 0.0f && -vy * kx <= H * vx;
            float d = std::min(dTop, dLeft);
            if (onArc) d = std::min(d, std::fabs(len - rc));
            bool inside = ly >= 0.0f && (lx >= T || (ly <= H && lx >= cx && len >= rc));
            float v = std::clamp(0.5f + (inside ? d : -d) / kTailSpread, 0.0f, 1.0f);
            uint8_t b = static_cast<uint8_t>(v * 255.0f + 0.5f);
            size_t o = (static_cast<size_t>(ay) * atlasW + ax) * 4;
            atlasRgba[o + 0] = b;
            atlasRgba[o + 1] = b;
            atlasRgba[o + 2] = b;
            atlasRgba[o + 3] = b;
        }
    }
}

float UiPieces::packRadiusPair(float rLeft, float rRight) {
    float hi = std::min(std::round(std::max(rLeft, 0.0f) * 4.0f), 4095.0f);
    float lo = std::min(std::round(std::max(rRight, 0.0f) * 4.0f), 4095.0f);
    return hi * 4096.0f + lo;
}

const char* UiPieces::fragmentBody() {
    // digiplay/core/UiPieces.cs Fragment ile birebir: ~17 satir, sdRoundedBox yok, inset destekli.
    return R"DSL(
VEC4 ui_core(VEC2 uv, VEC2 localUv, VEC4 color, VEC4 c1, VEC4 user, VEC4 fxp, TEX_PARAM) {
    if (user.w < -0.5) return SAMPLE(u_tex, uv) * color;
    VEC4 baseCol = color;
    if (user.w > 0.5 && user.w < 1.5) {
        FLOAT rdist = length((localUv - VEC2(0.5, 0.5)) * 2.0);
        baseCol = mix(color, c1, SATURATE(rdist));
    }
    if (user.x < -0.5) return baseCol;
    VEC4 t = SAMPLE(u_tex, uv);
    FLOAT d = user.y < 0.0 ? t.a : max(min(t.r, t.g), min(max(t.r, t.g), t.b));
    FLOAT c = user.y != 0.0 ? abs(user.y) : 0.5;
    FLOAT a;
    if (user.x > 0.0) {
        FLOAT s = user.x;
        if (user.z > 0.0) {
            FLOAT w = max(FWIDTH(d), 1e-5);
            a = SATURATE((d - c) / w + 0.5) * (1.0 - smoothstep(user.z - s, user.z + s, d));
        } else {
            a = smoothstep(c - s, c + s, d);
        }
    } else {
        FLOAT w = max(FWIDTH(d), 1e-5);
        a = SATURATE((d - c) / w + 0.5);
        if (user.z > 0.0) a *= 1.0 - SATURATE((d - user.z) / w + 0.5);
    }
    return VEC4(baseCol.rgb, a * baseCol.a);
}
)DSL";
}

const char* UiPieces::imageClipFragmentBody() {
    // Rounded <img> / <model-viewer> kirpma varyanti: HFLOAT (FP32) ile packRadiusPair FP16'da tasmaz!
    return R"DSL(
VEC4 ui_core(VEC2 uv, VEC2 localUv, VEC4 color, VEC4 c1, VEC4 user, HVEC4 fxp, TEX_PARAM) {
    VEC4 col = SAMPLE(u_tex, uv) * color;
    VEC2 p = (localUv - VEC2(0.5, 0.5)) * (fxp.xy * 2.0);
    HFLOAT rPair = p.y < 0.0 ? fxp.z : fxp.w;
    HFLOAT rHi = floor(rPair / 4096.0);
    HFLOAT rLo = rPair - rHi * 4096.0;
    FLOAT r = (p.x < 0.0 ? rHi : rLo) * 0.25;
    VEC2 q = abs(p) - fxp.xy + VEC2(r, r);
    FLOAT dist = min(max(q.x, q.y), 0.0) + length(max(q, VEC2(0.0, 0.0))) - r;
    FLOAT cov = SATURATE(0.5 - dist / max(FWIDTH(dist), 1e-5));
    return VEC4(col.rgb, col.a * cov);
}
)DSL";
}

const char* UiPieces::shadowCutFragmentBody() {
    // Yari saydam kutularin altindaki golgeyi kesen varyant (HFLOAT ile FP16 tasmasi yok).
    return R"DSL(
VEC4 ui_core(VEC2 uv, VEC2 localUv, VEC4 color, VEC4 c1, VEC4 user, HVEC4 fxp, TEX_PARAM) {
    VEC4 t = SAMPLE(u_tex, uv);
    FLOAT d = t.a;
    FLOAT c = user.y != 0.0 ? abs(user.y) : 0.5;
    FLOAT a;
    if (user.x > 0.0) {
        a = smoothstep(c - user.x, c + user.x, d);
    } else {
        FLOAT w = max(FWIDTH(d), 1e-5);
        a = SATURATE((d - c) / w + 0.5);
    }
    VEC2 p = c1.xy + localUv * c1.zw;
    HFLOAT rPair = p.y < 0.0 ? fxp.z : fxp.w;
    HFLOAT rHi = floor(rPair / 4096.0);
    HFLOAT rLo = rPair - rHi * 4096.0;
    FLOAT r = (p.x < 0.0 ? rHi : rLo) * 0.25;
    VEC2 q = abs(p) - fxp.xy + VEC2(r, r);
    FLOAT dist = min(max(q.x, q.y), 0.0) + length(max(q, VEC2(0.0, 0.0))) - r;
    FLOAT cov = SATURATE(0.5 - dist / max(FWIDTH(dist), 1e-5));
    return VEC4(color.rgb, a * (1.0 - cov) * color.a);
}
)DSL";
}

} // namespace dc
