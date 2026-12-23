#include "style/AnimEngine.h"

#include <algorithm>
#include <cmath>
#include <vector>

#include "dom/CssEngine.h"
#include "dom/Node.h"

namespace dc {

namespace {

constexpr int kLutSteps = 64;

struct BezierLutEntry {
    float x1, y1, x2, y2;
    float y[kLutSteps + 1];
};

std::vector<BezierLutEntry>& lutStore() {
    static std::vector<BezierLutEntry> store;
    return store;
}

// Parse aninda 1 kez kosar: u -> x(u) = targetX icin Newton-Raphson + bisection, sonra y(u).
float evalBezierExact(float x1, float y1, float x2, float y2, float x) {
    if (x <= 0.f) return 0.f;
    if (x >= 1.f) return 1.f;
    auto sampleX = [&](float u) {
        float inv = 1.f - u;
        return 3.f * inv * inv * u * x1 + 3.f * inv * u * u * x2 + u * u * u;
    };
    auto sampleDX = [&](float u) {
        float inv = 1.f - u;
        return 3.f * inv * inv * x1 + 6.f * inv * u * (x2 - x1) + 3.f * u * u * (1.f - x2);
    };
    auto sampleY = [&](float u) {
        float inv = 1.f - u;
        return 3.f * inv * inv * u * y1 + 3.f * inv * u * u * y2 + u * u * u;
    };

    float u = x;
    for (int i = 0; i < 8; i++) {
        float err = sampleX(u) - x;
        if (std::fabs(err) < 1e-6f) break;
        float d = sampleDX(u);
        if (std::fabs(d) < 1e-6f) break;
        u = std::clamp(u - err / d, 0.f, 1.f);
    }
    if (std::fabs(sampleX(u) - x) > 1e-5f) {
        float lo = 0.f, hi = 1.f;
        for (int i = 0; i < 20; i++) {
            u = 0.5f * (lo + hi);
            if (sampleX(u) < x) lo = u;
            else hi = u;
        }
    }
    return sampleY(u);
}

float lerpF(float a, float b, float t) { return a + (b - a) * t; }

Color lerpCol(const Color& a, const Color& b, float t) {
    return { lerpF(a.r, b.r, t), lerpF(a.g, b.g, t), lerpF(a.b, b.b, t), lerpF(a.a, b.a, t) };
}

bool colorDiff(const Color& a, const Color& b) {
    return std::fabs(a.r - b.r) > 1e-3f || std::fabs(a.g - b.g) > 1e-3f ||
           std::fabs(a.b - b.b) > 1e-3f || std::fabs(a.a - b.a) > 1e-3f;
}

bool lenDiff(const Length& a, const Length& b) {
    return a.unit != b.unit || std::fabs(a.value - b.value) > 1e-3f;
}

Length lerpLen(const Length& a, const Length& b, float t) {
    if (a.unit == b.unit) return { lerpF(a.value, b.value, t), b.unit };
    if (a.value == 0.f) return { lerpF(0.f, b.value, t), b.unit };
    if (b.value == 0.f) return { lerpF(a.value, 0.f, t), a.unit };
    return b;
}

void sampleClip(const KeyframeClip& clip, float t, TimingFunc tf,
                float& opacity, float& sx, float& sy, float& rot,
                Length& tx, Length& ty)
{
    const auto& stops = clip.stops;
    if (stops.empty()) return;

    auto applyStop = [&](const KeyframeStop& s) {
        if (s.mask & KF_Opacity) opacity = s.opacity;
        if (s.mask & KF_Scale) { sx = s.scaleX; sy = s.scaleY; }
        if (s.mask & KF_Rotation) rot = s.rotationDeg;
        if (s.mask & KF_Translate) { tx = s.translateX; ty = s.translateY; }
    };

    if (stops.size() == 1 || t <= stops.front().offset) {
        applyStop(stops.front());
        return;
    }
    if (t >= stops.back().offset) {
        applyStop(stops.back());
        return;
    }

    size_t idx = 0;
    while (idx + 1 < stops.size() && stops[idx + 1].offset < t)
        idx++;
    const auto& a = stops[idx];
    const auto& b = stops[idx + 1];
    float span = std::max(b.offset - a.offset, 1e-5f);
    float localT = AnimEngine::evalTiming(tf, std::clamp((t - a.offset) / span, 0.f, 1.f));

    if ((a.mask & KF_Opacity) && (b.mask & KF_Opacity)) opacity = lerpF(a.opacity, b.opacity, localT);
    else if (a.mask & KF_Opacity) opacity = a.opacity;
    else if (b.mask & KF_Opacity) opacity = b.opacity;

    if ((a.mask & KF_Scale) && (b.mask & KF_Scale)) {
        sx = lerpF(a.scaleX, b.scaleX, localT);
        sy = lerpF(a.scaleY, b.scaleY, localT);
    } else if (a.mask & KF_Scale) { sx = a.scaleX; sy = a.scaleY; }
    else if (b.mask & KF_Scale) { sx = b.scaleX; sy = b.scaleY; }

    if ((a.mask & KF_Rotation) && (b.mask & KF_Rotation)) rot = lerpF(a.rotationDeg, b.rotationDeg, localT);
    else if (a.mask & KF_Rotation) rot = a.rotationDeg;
    else if (b.mask & KF_Rotation) rot = b.rotationDeg;

    if ((a.mask & KF_Translate) && (b.mask & KF_Translate) && a.translateX.unit == b.translateX.unit) {
        tx = {lerpF(a.translateX.value, b.translateX.value, localT), a.translateX.unit};
        ty = {lerpF(a.translateY.value, b.translateY.value, localT), a.translateY.unit};
    } else if (a.mask & KF_Translate) { tx = a.translateX; ty = a.translateY; }
    else if (b.mask & KF_Translate) { tx = b.translateX; ty = b.translateY; }
}

bool stepElement(Element* el, const CssEngine& css, float dtSec) {
    if (!el || el->isTextNode()) return false;
    const auto& st = el->style;
    auto& a = el->anim;

    if (st.displayNone) {
        a.wasHidden = true;
        return false;
    }

    // 1) CSS transition (opacity, scale, rotation, translate, background/border/shadow renkleri)
    Color targetBg0 = st.background.visible() ? st.background.c0 : Color::transparent();
    Color targetBg1 = st.background.visible() ? (st.background.type == FillType::Solid ? st.background.c0 : st.background.c1) : Color::transparent();
    if (!a.trInitialized) {
        a.trInitialized = true;
        a.curOpacity = a.fromOpacity = a.toOpacity = st.opacity;
        a.curScaleX = a.fromScaleX = a.toScaleX = st.scaleX;
        a.curScaleY = a.fromScaleY = a.toScaleY = st.scaleY;
        a.curRotDeg = a.fromRotDeg = a.toRotDeg = st.rotationDeg;
        a.curTx = a.fromTx = a.toTx = st.translateX;
        a.curTy = a.fromTy = a.toTy = st.translateY;
        a.curBg0 = a.fromBg0 = a.toBg0 = targetBg0;
        a.curBg1 = a.fromBg1 = a.toBg1 = targetBg1;
        a.curBorder = a.fromBorder = a.toBorder = st.borderColor;
        a.curShadow = a.fromShadow = a.toShadow = st.shadowColor;
        a.trElapsed = 0.f;
        a.trDuration = 0.f;
    } else {
        bool targetChanged =
            std::fabs(a.toOpacity - st.opacity) > 1e-4f ||
            std::fabs(a.toScaleX - st.scaleX) > 1e-4f ||
            std::fabs(a.toScaleY - st.scaleY) > 1e-4f ||
            std::fabs(a.toRotDeg - st.rotationDeg) > 1e-4f ||
            lenDiff(a.toTx, st.translateX) ||
            lenDiff(a.toTy, st.translateY) ||
            colorDiff(a.toBg0, targetBg0) ||
            colorDiff(a.toBg1, targetBg1) ||
            colorDiff(a.toBorder, st.borderColor) ||
            colorDiff(a.toShadow, st.shadowColor);
        if (targetChanged || (st.transitionSec <= 0.f && a.trDuration > 0.f)) {
            if (st.transitionSec > 0.f) {
                a.fromOpacity = a.curOpacity; a.toOpacity = st.opacity;
                a.fromScaleX = a.curScaleX;   a.toScaleX = st.scaleX;
                a.fromScaleY = a.curScaleY;   a.toScaleY = st.scaleY;
                a.fromRotDeg = a.curRotDeg;   a.toRotDeg = st.rotationDeg;
                a.fromTx = a.curTx;           a.toTx = st.translateX;
                a.fromTy = a.curTy;           a.toTy = st.translateY;
                a.fromBg0 = a.curBg0;         a.toBg0 = targetBg0;
                a.fromBg1 = a.curBg1;         a.toBg1 = targetBg1;
                a.fromBorder = a.curBorder;   a.toBorder = st.borderColor;
                a.fromShadow = a.curShadow;   a.toShadow = st.shadowColor;
                a.trDuration = st.transitionSec;
                a.trElapsed = 0.f;
            } else {
                a.curOpacity = a.toOpacity = st.opacity;
                a.curScaleX = a.toScaleX = st.scaleX;
                a.curScaleY = a.toScaleY = st.scaleY;
                a.curRotDeg = a.toRotDeg = st.rotationDeg;
                a.curTx = a.toTx = st.translateX;
                a.curTy = a.toTy = st.translateY;
                a.curBg0 = a.toBg0 = targetBg0;
                a.curBg1 = a.toBg1 = targetBg1;
                a.curBorder = a.toBorder = st.borderColor;
                a.curShadow = a.toShadow = st.shadowColor;
                a.trDuration = 0.f;
            }
        }
        if (a.trDuration > 0.f) {
            a.trElapsed += std::min(dtSec, 0.05f);
            float p = std::clamp(a.trElapsed / a.trDuration, 0.f, 1.f);
            float e = AnimEngine::evalTiming(st.transitionTiming, p);
            a.curOpacity = lerpF(a.fromOpacity, a.toOpacity, e);
            a.curScaleX = lerpF(a.fromScaleX, a.toScaleX, e);
            a.curScaleY = lerpF(a.fromScaleY, a.toScaleY, e);
            a.curRotDeg = lerpF(a.fromRotDeg, a.toRotDeg, e);
            a.curTx = lerpLen(a.fromTx, a.toTx, e);
            a.curTy = lerpLen(a.fromTy, a.toTy, e);
            a.curBg0 = lerpCol(a.fromBg0, a.toBg0, e);
            a.curBg1 = lerpCol(a.fromBg1, a.toBg1, e);
            a.curBorder = lerpCol(a.fromBorder, a.toBorder, e);
            a.curShadow = lerpCol(a.fromShadow, a.toShadow, e);
            if (p >= 1.f) a.trDuration = 0.f;
        }
    }

    float effOp = a.curOpacity;
    float effSx = a.curScaleX;
    float effSy = a.curScaleY;
    float effRot = a.curRotDeg;
    Length effTx = a.curTx;
    Length effTy = a.curTy;

    // 2) CSS @keyframes animation (W3C animation-fill-mode destekli)
    if (st.animation.active()) {
        if (a.activeAnimName != st.animation.name || a.wasHidden) {
            a.activeAnimName = st.animation.name;
            a.animElapsed = 0.f;
            a.animPrimed = false;
            a.animFinished = false;
        }
        if (const auto* clip = css.findKeyframes(st.animation.name)) {
            if (!a.animFinished && dtSec > 0.f) {
                if (!a.animPrimed) {
                    a.animPrimed = true; // ilk kare dt spike'i animasyonun basini yutmasin
                } else {
                    a.animElapsed += std::min(dtSec, 1.f / 30.f);
                }
            }
            float activeT = a.animElapsed - st.animation.delaySec;
            uint8_t fm = static_cast<uint8_t>(st.animation.fillMode);
            if (activeT < 0.f) {
                if (fm & static_cast<uint8_t>(AnimFillMode::Backwards))
                    sampleClip(*clip, 0.f, st.animation.timing, effOp, effSx, effSy, effRot, effTx, effTy);
            } else {
                float cycle = activeT / std::max(st.animation.durationSec, 1e-4f);
                if (st.animation.loop) {
                    float t = cycle - std::floor(cycle);
                    if (st.animation.alternate && (static_cast<int>(std::floor(cycle)) & 1) == 1)
                        t = 1.f - t;
                    sampleClip(*clip, t, st.animation.timing, effOp, effSx, effSy, effRot, effTx, effTy);
                } else if (cycle >= 1.f) {
                    a.animFinished = true;
                    if (fm & static_cast<uint8_t>(AnimFillMode::Forwards))
                        sampleClip(*clip, 1.f, st.animation.timing, effOp, effSx, effSy, effRot, effTx, effTy);
                } else {
                    sampleClip(*clip, cycle, st.animation.timing, effOp, effSx, effSy, effRot, effTx, effTy);
                }
            }
        }
    } else {
        a.activeAnimName.clear();
    }

    a.wasHidden = false;
    a.effOpacity = effOp;
    a.effScaleX = effSx;
    a.effScaleY = effSy;
    a.effRotDeg = effRot;
    a.effTranslateX = effTx;
    a.effTranslateY = effTy;
    a.effBg0 = a.curBg0;
    a.effBg1 = a.curBg1;
    a.effBorder = a.curBorder;
    a.effShadow = a.curShadow;
    a.hasColorTransition = (a.trDuration > 0.f);
    // Yalniz aktif transition veya keyframe animasyonu olan elemanlarda effective override acik kalsin;
    // aksi halde animasyonsuz elemanlarda (or. JS ile 60 FPS transform surukleme) eski effTranslate style'i ezmez!
    a.hasEffective = (a.trDuration > 0.f) || st.animation.active();

    bool active = (a.trDuration > 0.f) || (st.animation.active() && !a.animFinished);
    for (auto& ch : el->children)
        if (stepElement(ch.get(), css, dtSec)) active = true;
    return active;
}

} // namespace

uint16_t CubicBezierCache::intern(float x1, float y1, float x2, float y2) {
    x1 = std::clamp(x1, 0.f, 1.f);
    x2 = std::clamp(x2, 0.f, 1.f);
    auto& store = lutStore();
    for (size_t i = 0; i < store.size(); i++) {
        const auto& e = store[i];
        if (std::fabs(e.x1 - x1) < 1e-4f && std::fabs(e.y1 - y1) < 1e-4f &&
            std::fabs(e.x2 - x2) < 1e-4f && std::fabs(e.y2 - y2) < 1e-4f)
            return static_cast<uint16_t>(i);
    }
    BezierLutEntry e{x1, y1, x2, y2, {}};
    for (int i = 0; i <= kLutSteps; i++)
        e.y[i] = evalBezierExact(x1, y1, x2, y2, static_cast<float>(i) / static_cast<float>(kLutSteps));
    store.push_back(e);
    return static_cast<uint16_t>(store.size() - 1);
}

float CubicBezierCache::eval(uint16_t id, float t) {
    if (t <= 0.f) return 0.f;
    if (t >= 1.f) return 1.f;
    const auto& store = lutStore();
    if (id >= store.size()) return t;
    const float* lut = store[id].y;
    float f = t * static_cast<float>(kLutSteps);
    int i = static_cast<int>(f);
    if (i >= kLutSteps) return lut[kLutSteps];
    return lut[i] + (lut[i + 1] - lut[i]) * (f - static_cast<float>(i));
}

float AnimEngine::evalTiming(TimingFunc tf, float t) {
    t = std::clamp(t, 0.f, 1.f);
    switch (tf.kind) {
        case AnimEase::Linear: return t;
        case AnimEase::Ease: {
            static const uint16_t id = CubicBezierCache::intern(0.25f, 0.1f, 0.25f, 1.0f);
            return CubicBezierCache::eval(id, t);
        }
        case AnimEase::EaseIn: {
            static const uint16_t id = CubicBezierCache::intern(0.42f, 0.0f, 1.0f, 1.0f);
            return CubicBezierCache::eval(id, t);
        }
        case AnimEase::EaseOut: {
            static const uint16_t id = CubicBezierCache::intern(0.0f, 0.0f, 0.58f, 1.0f);
            return CubicBezierCache::eval(id, t);
        }
        case AnimEase::EaseInOut: {
            static const uint16_t id = CubicBezierCache::intern(0.42f, 0.0f, 0.58f, 1.0f);
            return CubicBezierCache::eval(id, t);
        }
        case AnimEase::CubicBezier:
            return CubicBezierCache::eval(tf.bezierId, t);
        default:
            return t;
    }
}

bool AnimEngine::stepTree(Element* root, const CssEngine& css, float dtSec) {
    return stepElement(root, css, dtSec);
}

} // namespace dc
