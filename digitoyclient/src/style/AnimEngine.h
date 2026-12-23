#pragma once

#include <string>
#include "style/StyleTypes.h"

namespace dc {

class CssEngine;
class Element;

// Her elementin uzerinde yasayan 0-alloc animasyon & transition durumu.
struct ElementAnimState {
    // @keyframes durumu
    std::string activeAnimName;
    float animElapsed = 0.f;
    bool animPrimed = false;
    bool animFinished = false;
    bool wasHidden = false;

    // transition (compositor alanlari: opacity, scale, rotation, translate, renkler)
    bool trInitialized = false;
    float curOpacity = 1.f, fromOpacity = 1.f, toOpacity = 1.f;
    float curScaleX = 1.f, fromScaleX = 1.f, toScaleX = 1.f;
    float curScaleY = 1.f, fromScaleY = 1.f, toScaleY = 1.f;
    float curRotDeg = 0.f, fromRotDeg = 0.f, toRotDeg = 0.f;
    Length curTx = {}, fromTx = {}, toTx = {};
    Length curTy = {}, fromTy = {}, toTy = {};
    Color curBg0 = {}, fromBg0 = {}, toBg0 = {};
    Color curBg1 = {}, fromBg1 = {}, toBg1 = {};
    Color curBorder = {}, fromBorder = {}, toBorder = {};
    Color curShadow = {}, fromShadow = {}, toShadow = {};
    float trElapsed = 0.f;
    float trDuration = 0.f;

    // Frame sonunda renderer'in dogrudan okuyacagi efektif compositor degerleri
    float effOpacity = 1.f;
    float effScaleX = 1.f;
    float effScaleY = 1.f;
    float effRotDeg = 0.f;
    Length effTranslateX = {};
    Length effTranslateY = {};
    Color effBg0 = {};
    Color effBg1 = {};
    Color effBorder = {};
    Color effShadow = {};
    bool hasEffective = false;
    bool hasColorTransition = false;
};

// Parse aninda 1 kez pisirilen 65-ornekli cubic-bezier LUT cache'i (frame basi ~1.5ns, 0 dongu, 0 alloc).
class CubicBezierCache {
public:
    static uint16_t intern(float x1, float y1, float x2, float y2);
    static float eval(uint16_t id, float t);
};

// CSS @keyframes + transition yurutmeci (yalniz compositor alanlari -> 0 relayout, 0 alloc).
class AnimEngine {
public:
    static float evalTiming(TimingFunc tf, float t);
    // Herhangi bir aktif @keyframes veya devam eden transition varsa true doner.
    static bool stepTree(Element* root, const CssEngine& css, float dtSec);
};

} // namespace dc
