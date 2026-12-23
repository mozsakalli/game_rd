#pragma once

#include <cmath>
#include <cstdint>
#include <string>

namespace dc {

struct Color {
    float r = 0.f, g = 0.f, b = 0.f, a = 0.f;
    bool visible() const { return a > 0.001f; }
    static Color rgba(float r, float g, float b, float a = 1.f) { return {r, g, b, a}; }
    static Color transparent() { return {0, 0, 0, 0}; }
    static Color white() { return {1, 1, 1, 1}; }
};

enum class FillType : uint8_t {
    None = 0,
    Solid = 1,
    LinearVertical = 2,
    LinearHorizontal = 3,
    Radial = 4,
};

struct GradientStop {
    Color color = Color::transparent();
    float pos = 0.f; // 0..1
};

struct FillStyle {
    static constexpr int kMaxStops = 8;
    FillType type = FillType::None;
    Color c0 = Color::transparent();
    Color c1 = Color::transparent();
    GradientStop stops[kMaxStops] = {};
    uint8_t stopCount = 0;

    bool visible() const {
        if (type == FillType::None) return false;
        if (stopCount > 0) {
            for (uint8_t i = 0; i < stopCount; i++)
                if (stops[i].color.visible()) return true;
            return false;
        }
        return c0.visible() || c1.visible();
    }
};

enum class LengthUnit : uint8_t {
    Undefined = 0,
    Px = 1,
    Percent = 2,
    Auto = 3,
};

struct Length {
    float value = 0.f;
    LengthUnit unit = LengthUnit::Undefined;
    static Length px(float v) { return {v, LengthUnit::Px}; }
    static Length pct(float v) { return {v, LengthUnit::Percent}; }
    static Length autoVal() { return {0.f, LengthUnit::Auto}; }
};

enum class TextAlign : uint8_t { Left = 0, Center = 1, Right = 2 };
enum class VAlign : uint8_t { Top = 0, Center = 1, Bottom = 2 };
enum class ImageFit : uint8_t { Stretch = 0, Contain = 1, Cover = 2 };
enum class OverflowMode : uint8_t { Visible = 0, Hidden = 1, Scroll = 2, Auto = 3 };

enum class AnimEase : uint8_t {
    Linear = 0,
    Ease = 1,
    EaseIn = 2,
    EaseOut = 3,
    EaseInOut = 4,
    CubicBezier = 5,
};

struct TimingFunc {
    AnimEase kind = AnimEase::EaseOut;
    uint16_t bezierId = 0; // AnimEase::CubicBezier iken CubicBezierCache indeksi
    static TimingFunc linear() { return {AnimEase::Linear, 0}; }
    static TimingFunc easeOut() { return {AnimEase::EaseOut, 0}; }
    static TimingFunc bezier(uint16_t id) { return {AnimEase::CubicBezier, id}; }
};

enum class AnimFillMode : uint8_t {
    None = 0,
    Forwards = 1,
    Backwards = 2,
    Both = 3,
};

enum KeyframeMask : uint8_t {
    KF_None = 0,
    KF_Opacity = 1 << 0,
    KF_Scale = 1 << 1,
    KF_Rotation = 1 << 2,
    KF_Translate = 1 << 3,
};

struct KeyframeStop {
    float offset = 0.f; // 0..1
    uint8_t mask = KF_None;
    float opacity = 1.f;
    float scaleX = 1.f, scaleY = 1.f;
    float rotationDeg = 0.f;
    Length translateX = {};
    Length translateY = {};
};

struct AnimationSpec {
    std::string name;
    float durationSec = 0.f;
    float delaySec = 0.f;
    TimingFunc timing = TimingFunc::easeOut();
    bool loop = false;
    bool alternate = false;
    AnimFillMode fillMode = AnimFillMode::None;
    bool active() const { return !name.empty() && durationSec > 0.f; }
};

struct ComputedStyle {
    bool displayNone = false;
    OverflowMode overflow = OverflowMode::Visible;
    OverflowMode overflowX = OverflowMode::Visible;
    OverflowMode overflowY = OverflowMode::Visible;
    bool canScrollX() const { return overflowX == OverflowMode::Scroll || overflowX == OverflowMode::Auto; }
    bool canScrollY() const { return overflowY == OverflowMode::Scroll || overflowY == OverflowMode::Auto; }
    bool clipsChildren() const { return overflow != OverflowMode::Visible || overflowX != OverflowMode::Visible || overflowY != OverflowMode::Visible; }
    int zIndex = 0;
    bool pointerEventsNone = false;

    // Gorunum
    FillStyle background;
    Color borderColor = Color::transparent();
    float borderWidth = 0.f;
    float borderWidths[4] = {0.f, 0.f, 0.f, 0.f}; // Top, Right, Bottom, Left
    float radius[4] = {0.f, 0.f, 0.f, 0.f}; // TL, TR, BR, BL
    float opacity = 1.f;

    // Golge (dis box-shadow + ic inset box-shadow)
    Color shadowColor = Color::transparent();
    float shadowOffsetX = 0.f;
    float shadowOffsetY = 0.f;
    float shadowBlur = 0.f;
    Color innerShadowColor = Color::transparent();
    float innerShadowOffsetX = 0.f;
    float innerShadowOffsetY = 0.f;
    float innerShadowBlur = 0.f;

    // Transform
    Length translateX = {};
    Length translateY = {};
    float scaleX = 1.f;
    float scaleY = 1.f;
    float rotationDeg = 0.f;
    float rotationXDeg = 0.f;
    float rotationYDeg = 0.f;

    // Metin
    std::string fontFamily = "primary";
    float fontSize = 16.f;
    Color color = Color::white();
    TextAlign textAlign = TextAlign::Left;
    VAlign textAlignV = VAlign::Top;
    bool textWrap = true;
    Color textShadowColor = Color::transparent();
    float textShadowOffsetX = 0.f;
    float textShadowOffsetY = 0.f;
    float textShadowBlur = 0.f;
    float textStrokeWidth = 0.f;
    Color textStrokeColor = Color::transparent();
    bool backgroundClipText = false;

    // Gorsel
    ImageFit imageFit = ImageFit::Stretch;

    // GPU Pixel Effect (.fx) + Blend Mode (batch-friendly per-instance FXP)
    std::string fxName;
    float fxParams[4] = {0.f, 0.f, 0.f, 0.f};
    uint8_t blendMode = 0; // 0=Normal, 1=Additive, 2=Premultiplied

    // CSS transition + @keyframes animation
    float transitionSec = 0.f;
    TimingFunc transitionTiming = TimingFunc::easeOut();
    AnimationSpec animation;
};

} // namespace dc
