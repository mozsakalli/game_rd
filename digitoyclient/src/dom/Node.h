#pragma once

#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#include <yoga/Yoga.h>
#include "style/AnimEngine.h"
#include "style/Mat4.h"
#include "style/StyleTypes.h"

namespace dc {

class MtsdfFont;
class TextureCache;

struct LayoutRect {
    float x = 0.f;
    float y = 0.f;
    float w = 0.f;
    float h = 0.f;
};

// Sifir-alloc metin cizim onbellegi: metin/font/boyut degismedikce layoutLines & UTF-8 & glyph lookup 0 kez kosar.
struct CachedGlyph {
    float x, y, w, h;
    float u0, v0, u1, v1;
    uint16_t page = 0;
};

struct CachedTextLayout {
    const MtsdfFont* font = nullptr;
    float fontSize = 0.f;
    float padL = 0.f, padT = 0.f, availW = 0.f, availH = 0.f;
    TextAlign alignH = TextAlign::Left;
    VAlign alignV = VAlign::Top;
    bool wrap = true;
    std::string text;
    std::vector<CachedGlyph> glyphs;
};

// Hafif DOM Elementi: her element dogrudan 1 YGNodeRef tasir (0 cift agac).
class Element {
public:
    std::string tag;       // kucuk harf ("div", "span", "img", "button", ...)
    std::string id;
    std::vector<std::string> classes;
    std::unordered_map<std::string, std::string> attrs;
    std::string textContent;
    std::string inlineStyle;

    Element* parent = nullptr;
    std::vector<std::unique_ptr<Element>> children;

    YGNodeRef yg = nullptr;
    ComputedStyle style;
    ElementAnimState anim;
    LayoutRect worldRect; // dunya AABB (getBoundingClientRect & scissor icin; degismedikce 0 yeniden hesap)
    mutable CachedTextLayout textCache;

    // Lazy-pull hiyerarsik Mat4 transform (digiplay Node.cs ile birebir: statik dugumde 0 carpim!)
    void markTransformDirty();
    void syncTransformFromLayout(bool parentMoved = false, bool forceWalk = false);
    const Mat4& getWorldMatrix() const;
    int worldVersion() const { return _worldVersion; }
    float layoutWidth() const { return _lw; }
    float layoutHeight() const { return _lh; }

    // Standart W3C Scroll durumu (overflow-x/y: auto|scroll; 0 Yoga relayout!)
    float scrollX = 0.f;
    float scrollY = 0.f;
    float scrollVelX = 0.f;
    float scrollVelY = 0.f;
    float contentW = 0.f;
    float contentH = 0.f;
    bool scrollDirty = false;
    bool transformDirty = false;

    float maxScrollX() const { return style.canScrollX() ? std::max(0.f, contentW - _lw) : 0.f; }
    float maxScrollY() const { return style.canScrollY() ? std::max(0.f, contentH - _lh) : 0.f; }
    bool setScroll(float x, float y);

    bool hovered = false;
    bool active = false;
    bool focused = false;
    bool disabled = false;
    std::string inputValue;
    bool hasExplicitMinW = false;
    bool hasExplicitMinH = false;
    bool styleDirty = true;

    void markStyleDirty(bool subtree = false) {
        styleDirty = true;
        if (subtree) {
            for (auto& ch : children)
                ch->markStyleDirty(true);
        }
    }

    // Cozulmus mutlak gorsel yolu (<img> icin)
    std::string resolvedSrc;
    float intrinsicW = 0.f;
    float intrinsicH = 0.f;

    explicit Element(std::string tagName);
    ~Element();

    Element(const Element&) = delete;
    Element& operator=(const Element&) = delete;

    Element* appendChild(std::unique_ptr<Element> child);
    Element* insertBefore(std::unique_ptr<Element> child, Element* refChild);
    std::unique_ptr<Element> removeChild(Element* child);
    void setClasses(const std::string& classAttr);
    std::string classNameString() const;
    bool hasClass(const std::string& name) const;
    void addClass(const std::string& name);
    void removeClass(const std::string& name);
    std::string getAttr(const std::string& name) const;
    void setAttr(const std::string& name, const std::string& val);
    void removeAttr(const std::string& name);
    void setInlineStyleProp(const std::string& kebabProp, const std::string& val);
    std::string getInlineStyleProp(const std::string& kebabProp) const;

    bool isTextNode() const { return tag == "#text"; }
    int nodeType() const { return isTextNode() ? 3 : 1; }
    void syncTextFromChildren();
    Element* firstChildNode() const { return children.empty() ? nullptr : children.front().get(); }
    Element* nextSiblingNode() const;
    Element* findById(const std::string& targetId);
    Element* querySelector(const std::string& sel);

    // Intrinsic olcum (metin / img) baglamak icin
    void setMeasureContext(MtsdfFont* font, float imgW, float imgH);
    MtsdfFont* measureFont() const { return _measureFont; }

    // W3C Flexbox §4.5: overflow:visible ve acik min-width/min-height olmayan flex ogelerine min-content tabani uygular.
    void applyAutoMinSizes();
    void applyAutoMinSizeSelf();
    float computeMinContentWidth() const;

    // Yoga cozumunden sonra dunya rect'lerini (translate dahil) hesaplar
    void computeWorldRects(float parentAbsX, float parentAbsY);

    // Pointer hit-test (en ustteki gorunur element)
    Element* hitTest(float px, float py);

private:
    MtsdfFont* _measureFont = nullptr;

    // Son uygulanan lokal transform parametreleri (degismediyse _localDirty = false kalir -> 0 carpim)
    float _lx = 0.f, _ly = 0.f, _lw = 0.f, _lh = 0.f;
    float _tx = 0.f, _ty = 0.f, _sx = 1.f, _sy = 1.f;
    float _rotZ = 0.f, _rotX = 0.f, _rotY = 0.f;

    mutable bool _localDirty = true;
    mutable bool _is3D = false;
    mutable int _worldVersion = 0;
    mutable int _parentWorldVersion = -1;
    mutable Mat4 _localMatrix = Mat4::identity();
    mutable Mat4 _worldMatrix = Mat4::identity();

    void rebuildLocalMatrix() const;
    static YGSize measureCallback(YGNodeConstRef node, float width, YGMeasureMode widthMode, float height, YGMeasureMode heightMode);
};

} // namespace dc
