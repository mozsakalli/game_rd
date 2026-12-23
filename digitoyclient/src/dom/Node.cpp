#include "dom/Node.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <sstream>

#include "render/MtsdfFont.h"

namespace dc {

namespace {

YGConfigRef sharedWebConfig() {
    static YGConfigRef cfg = []() {
        YGConfigRef c = YGConfigNew();
        YGConfigSetUseWebDefaults(c, true);
        YGConfigSetPointScaleFactor(c, 0.0f);
        return c;
    }();
    return cfg;
}

float pxEdge(YGValue v) {
    return (v.unit == YGUnitPoint && !std::isnan(v.value)) ? v.value : 0.f;
}

} // namespace

Element::Element(std::string tagName) : tag(std::move(tagName)) {
    for (char& c : tag) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    if (tag == "#text") {
        // #text dugumleri Yoga dugumu ayirmaz (0 layout overhead); ebeveynin textContent'ini besler.
        yg = nullptr;
        return;
    }
    yg = YGNodeNewWithConfig(sharedWebConfig());
    YGNodeSetContext(yg, this);
    if (tag == "div" || tag == "body" || tag == "html" || tag == "section" || tag == "main") {
        YGNodeStyleSetFlexDirection(yg, YGFlexDirectionColumn);
    } else {
        YGNodeStyleSetFlexDirection(yg, YGFlexDirectionRow);
    }
    if (tag == "button") {
        style.textAlign = TextAlign::Center;
        style.textAlignV = VAlign::Center;
    }
}

Element::~Element() {
    children.clear();
    if (yg) {
        YGNodeFree(yg);
        yg = nullptr;
    }
}

void Element::syncTextFromChildren() {
    if (isTextNode()) return;
    bool hasTextChild = false;
    for (const auto& ch : children)
        if (ch->isTextNode()) { hasTextChild = true; break; }
    if (!hasTextChild) return;
    std::string combined;
    for (const auto& ch : children)
        if (ch->isTextNode()) combined += ch->textContent;
    textContent = std::move(combined);
    setMeasureContext(_measureFont, intrinsicW, intrinsicH);
}

Element* Element::nextSiblingNode() const {
    if (!parent) return nullptr;
    const auto& sibs = parent->children;
    for (size_t i = 0; i + 1 < sibs.size(); i++) {
        if (sibs[i].get() == this)
            return sibs[i + 1].get();
    }
    return nullptr;
}

Element* Element::appendChild(std::unique_ptr<Element> child) {
    if (!child) return nullptr;
    child->parent = this;
    Element* raw = child.get();
    if (!raw->isTextNode() && yg) {
        if (YGNodeHasMeasureFunc(yg))
            YGNodeSetMeasureFunc(yg, nullptr);
        YGNodeInsertChild(yg, raw->yg, YGNodeGetChildCount(yg));
    }
    children.push_back(std::move(child));
    if (raw->isTextNode()) syncTextFromChildren();
    return raw;
}

Element* Element::insertBefore(std::unique_ptr<Element> child, Element* refChild) {
    if (!child) return nullptr;
    if (!refChild) return appendChild(std::move(child));
    for (size_t i = 0; i < children.size(); i++) {
        if (children[i].get() == refChild) {
            child->parent = this;
            Element* raw = child.get();
            if (!raw->isTextNode() && yg) {
                if (YGNodeHasMeasureFunc(yg))
                    YGNodeSetMeasureFunc(yg, nullptr);
                // refChild oncesindeki gercek Yoga cocuk sayisini bul
                size_t ygIdx = 0;
                for (size_t k = 0; k < i; k++)
                    if (!children[k]->isTextNode()) ygIdx++;
                YGNodeInsertChild(yg, raw->yg, ygIdx);
            }
            children.insert(children.begin() + static_cast<ptrdiff_t>(i), std::move(child));
            if (raw->isTextNode()) syncTextFromChildren();
            return raw;
        }
    }
    return appendChild(std::move(child));
}

std::unique_ptr<Element> Element::removeChild(Element* child) {
    if (!child) return nullptr;
    for (size_t i = 0; i < children.size(); i++) {
        if (children[i].get() == child) {
            bool wasText = child->isTextNode();
            if (!wasText && yg && child->yg)
                YGNodeRemoveChild(yg, child->yg);
            child->parent = nullptr;
            auto owned = std::move(children[i]);
            children.erase(children.begin() + static_cast<ptrdiff_t>(i));
            if (wasText) {
                // Kalan #text cocuklarini yeniden topla (hic kalmadiysa textContent temizle)
                std::string combined;
                for (const auto& ch : children)
                    if (ch->isTextNode()) combined += ch->textContent;
                textContent = std::move(combined);
                setMeasureContext(_measureFont, intrinsicW, intrinsicH);
            }
            return owned;
        }
    }
    return nullptr;
}

void Element::setClasses(const std::string& classAttr) {
    classes.clear();
    std::istringstream iss(classAttr);
    std::string tok;
    while (iss >> tok) classes.push_back(tok);
}

std::string Element::classNameString() const {
    std::string out;
    for (size_t i = 0; i < classes.size(); i++) {
        if (i > 0) out.push_back(' ');
        out += classes[i];
    }
    return out;
}

bool Element::hasClass(const std::string& name) const {
    for (const auto& c : classes)
        if (c == name) return true;
    return false;
}

void Element::addClass(const std::string& name) {
    if (!name.empty() && !hasClass(name)) {
        classes.push_back(name);
        attrs["class"] = classNameString();
    }
}

void Element::removeClass(const std::string& name) {
    classes.erase(std::remove(classes.begin(), classes.end(), name), classes.end());
    attrs["class"] = classNameString();
}

std::string Element::getAttr(const std::string& name) const {
    std::string k = name;
    for (char& c : k) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    auto it = attrs.find(k);
    return it != attrs.end() ? it->second : std::string();
}

void Element::setAttr(const std::string& name, const std::string& val) {
    std::string k = name;
    for (char& c : k) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    attrs[k] = val;
    if (k == "id") id = val;
    else if (k == "class") setClasses(val);
    else if (k == "style") inlineStyle = val;
    else if (k == "disabled") disabled = (val != "false");
}

void Element::removeAttr(const std::string& name) {
    std::string k = name;
    for (char& c : k) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    attrs.erase(k);
    if (k == "id") id.clear();
    else if (k == "class") classes.clear();
    else if (k == "style") inlineStyle.clear();
    else if (k == "disabled") disabled = false;
}

void Element::setInlineStyleProp(const std::string& kebabProp, const std::string& val) {
    std::vector<std::pair<std::string, std::string>> items;
    size_t i = 0, n = inlineStyle.size();
    bool replaced = false;
    while (i < n) {
        size_t semi = inlineStyle.find(';', i);
        if (semi == std::string::npos) semi = n;
        std::string part = inlineStyle.substr(i, semi - i);
        i = semi + 1;
        size_t col = part.find(':');
        if (col == std::string::npos) continue;
        auto trimS = [](std::string s) {
            size_t a = 0, b = s.size();
            while (a < b && std::isspace(static_cast<unsigned char>(s[a]))) a++;
            while (b > a && std::isspace(static_cast<unsigned char>(s[b - 1]))) b--;
            return s.substr(a, b - a);
        };
        std::string k = trimS(part.substr(0, col));
        for (char& c : k) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        std::string v = trimS(part.substr(col + 1));
        if (k == kebabProp) {
            if (!val.empty()) items.emplace_back(k, val);
            replaced = true;
        } else if (!k.empty()) {
            items.emplace_back(k, v);
        }
    }
    if (!replaced && !val.empty())
        items.emplace_back(kebabProp, val);

    inlineStyle.clear();
    for (const auto& kv : items) {
        inlineStyle += kv.first;
        inlineStyle += ": ";
        inlineStyle += kv.second;
        inlineStyle += "; ";
    }
    attrs["style"] = inlineStyle;
}

std::string Element::getInlineStyleProp(const std::string& kebabProp) const {
    size_t i = 0, n = inlineStyle.size();
    while (i < n) {
        size_t semi = inlineStyle.find(';', i);
        if (semi == std::string::npos) semi = n;
        std::string part = inlineStyle.substr(i, semi - i);
        i = semi + 1;
        size_t col = part.find(':');
        if (col == std::string::npos) continue;
        auto trimS = [](std::string s) {
            size_t a = 0, b = s.size();
            while (a < b && std::isspace(static_cast<unsigned char>(s[a]))) a++;
            while (b > a && std::isspace(static_cast<unsigned char>(s[b - 1]))) b--;
            return s.substr(a, b - a);
        };
        std::string k = trimS(part.substr(0, col));
        for (char& c : k) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        if (k == kebabProp) return trimS(part.substr(col + 1));
    }
    return {};
}

Element* Element::findById(const std::string& targetId) {
    if (id == targetId) return this;
    for (auto& ch : children) {
        if (auto* f = ch->findById(targetId)) return f;
    }
    return nullptr;
}

Element* Element::querySelector(const std::string& sel) {
    if (sel.empty()) return nullptr;
    if (sel[0] == '#') return findById(sel.substr(1));
    bool isCls = (sel[0] == '.');
    std::string target = isCls ? sel.substr(1) : sel;
    if (!isCls) {
        for (char& c : target) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    for (auto& ch : children) {
        if ((isCls && ch->hasClass(target)) || (!isCls && ch->tag == target))
            return ch.get();
        if (auto* f = ch->querySelector(sel))
            return f;
    }
    return nullptr;
}

void Element::setMeasureContext(MtsdfFont* font, float imgW, float imgH) {
    if (isTextNode() || !yg) return;
    _measureFont = font;
    intrinsicW = imgW;
    intrinsicH = imgH;
    bool hasElementChild = false;
    for (const auto& ch : children)
        if (!ch->isTextNode()) { hasElementChild = true; break; }
    bool hasLeafContent = !hasElementChild && (!textContent.empty() || (imgW > 0.f && imgH > 0.f));
    if (hasLeafContent) {
        YGNodeSetMeasureFunc(yg, &Element::measureCallback);
        YGNodeMarkDirty(yg);
    } else if (YGNodeHasMeasureFunc(yg)) {
        YGNodeSetMeasureFunc(yg, nullptr);
    }
}

YGSize Element::measureCallback(YGNodeConstRef node, float width, YGMeasureMode widthMode, float height, YGMeasureMode heightMode) {
    auto* el = static_cast<Element*>(YGNodeGetContext(node));
    if (!el) return {0.f, 0.f};

    float w = el->intrinsicW;
    float h = el->intrinsicH;

    if (!el->textContent.empty() && el->_measureFont) {
        float maxW = (widthMode == YGMeasureModeUndefined || !el->style.textWrap) ? 1e9f : width;
        float tw = 0.f, th = 0.f;
        el->_measureFont->measureText(el->textContent, el->style.fontSize, maxW, el->style.textWrap, tw, th);
        if (widthMode == YGMeasureModeExactly) tw = width;
        else if (widthMode == YGMeasureModeAtMost) tw = std::min(tw, width);
        if (heightMode == YGMeasureModeExactly) th = height;
        w = std::max(w, tw);
        h = std::max(h, th);
    } else {
        if (widthMode == YGMeasureModeExactly) w = width;
        if (heightMode == YGMeasureModeExactly) h = height;
    }
    return {w, h};
}

static float resolveTranslate(const Length& len, float selfSize) {
    if (len.unit == LengthUnit::Px) return len.value;
    if (len.unit == LengthUnit::Percent) return len.value * 0.01f * selfSize;
    return 0.f;
}

float Element::computeMinContentWidth() const {
    if (isTextNode() || !yg || style.displayNone) return 0.f;

    float padL = pxEdge(YGNodeStyleGetPadding(yg, YGEdgeLeft));
    float padR = pxEdge(YGNodeStyleGetPadding(yg, YGEdgeRight));
    float brdL = YGNodeStyleGetBorder(yg, YGEdgeLeft); if (std::isnan(brdL)) brdL = 0.f;
    float brdR = YGNodeStyleGetBorder(yg, YGEdgeRight); if (std::isnan(brdR)) brdR = 0.f;
    float extra = padL + padR + brdL + brdR;

    float contentW = intrinsicW;
    if (!textContent.empty() && _measureFont) {
        if (style.textWrap)
            contentW = std::max(contentW, _measureFont->longestWordWidth(textContent, style.fontSize));
        else {
            float tw = 0.f, th = 0.f;
            _measureFont->measureText(textContent, style.fontSize, 1e9f, false, tw, th);
            contentW = std::max(contentW, tw);
        }
    }

    if (!children.empty()) {
        auto dir = YGNodeStyleGetFlexDirection(yg);
        bool isRow = (dir == YGFlexDirectionRow || dir == YGFlexDirectionRowReverse);
        bool wraps = YGNodeStyleGetFlexWrap(yg) != YGWrapNoWrap;
        float colGap = pxEdge(YGNodeStyleGetGap(yg, YGGutterColumn));

        if (isRow && !wraps) {
            float sum = 0.f;
            int cnt = 0;
            for (const auto& ch : children) {
                if (ch->isTextNode() || !ch->yg || ch->style.displayNone || YGNodeStyleGetPositionType(ch->yg) == YGPositionTypeAbsolute)
                    continue;
                float mL = pxEdge(YGNodeStyleGetMargin(ch->yg, YGEdgeLeft));
                float mR = pxEdge(YGNodeStyleGetMargin(ch->yg, YGEdgeRight));
                YGValue cw = YGNodeStyleGetWidth(ch->yg);
                float cMin = (cw.unit == YGUnitPoint && !std::isnan(cw.value))
                    ? std::min(cw.value, std::max(cw.value, ch->computeMinContentWidth()))
                    : ch->computeMinContentWidth();
                if (cnt > 0) sum += colGap;
                sum += cMin + mL + mR;
                cnt++;
            }
            contentW = std::max(contentW, sum);
        } else {
            float mx = 0.f;
            for (const auto& ch : children) {
                if (ch->isTextNode() || !ch->yg || ch->style.displayNone || YGNodeStyleGetPositionType(ch->yg) == YGPositionTypeAbsolute)
                    continue;
                float mL = pxEdge(YGNodeStyleGetMargin(ch->yg, YGEdgeLeft));
                float mR = pxEdge(YGNodeStyleGetMargin(ch->yg, YGEdgeRight));
                YGValue cw = YGNodeStyleGetWidth(ch->yg);
                float cMin = (cw.unit == YGUnitPoint && !std::isnan(cw.value))
                    ? cw.value
                    : ch->computeMinContentWidth();
                mx = std::max(mx, cMin + mL + mR);
            }
            contentW = std::max(contentW, mx);
        }
    }

    float minContent = contentW + extra;
    YGValue specW = YGNodeStyleGetWidth(yg);
    if (specW.unit == YGUnitPoint && !std::isnan(specW.value))
        return std::min(specW.value, minContent);
    return minContent;
}

void Element::applyAutoMinSizeSelf() {
    if (isTextNode() || !yg || !parent || style.displayNone) return;
    if (YGNodeStyleGetPositionType(yg) == YGPositionTypeAbsolute) return;

    auto pDir = YGNodeStyleGetFlexDirection(parent->yg);
    bool parentIsRow = (pDir == YGFlexDirectionRow || pDir == YGFlexDirectionRowReverse);
    if (parentIsRow && !hasExplicitMinW) {
        if (style.overflow == OverflowMode::Visible) {
            float autoMinW = computeMinContentWidth();
            YGNodeStyleSetMinWidth(yg, autoMinW > 0.f ? autoMinW : YGUndefined);
        } else {
            YGNodeStyleSetMinWidth(yg, YGUndefined);
        }
    }
}

void Element::applyAutoMinSizes() {
    if (isTextNode() || !yg) return;
    for (auto& ch : children)
        if (!ch->isTextNode()) ch->applyAutoMinSizes();
    applyAutoMinSizeSelf();
}

void Element::markTransformDirty() {
    _localDirty = true;
    _parentWorldVersion = -1;
    for (Element* p = this; p; p = p->parent)
        p->transformDirty = true;
}

void Element::rebuildLocalMatrix() const {
    float px = _lw * 0.5f;
    float py = _lh * 0.5f;
    float ox = _lx + _tx;
    float oy = _ly + _ty;

    bool has3D = (std::fabs(_rotX) > 1e-4f || std::fabs(_rotY) > 1e-4f);
    _is3D = has3D;

    if (!has3D) {
        // 2D hizli yol: T(ox + px, oy + py) * Rz * S(sx, sy) * T(-px, -py)
        _localMatrix = Mat4::identity();
        if (std::fabs(_rotZ) < 1e-4f) {
            _localMatrix.m[0] = _sx;
            _localMatrix.m[5] = _sy;
            _localMatrix.m[12] = ox + px * (1.f - _sx);
            _localMatrix.m[13] = oy + py * (1.f - _sy);
        } else {
            float rad = _rotZ * 0.0174532925f;
            float c = std::cos(rad), s = std::sin(rad);
            float a = c * _sx, b = s * _sx;
            float d = -s * _sy, e = c * _sy;
            _localMatrix.m[0] = a;
            _localMatrix.m[1] = b;
            _localMatrix.m[4] = d;
            _localMatrix.m[5] = e;
            _localMatrix.m[12] = ox + px - (a * px + d * py);
            _localMatrix.m[13] = oy + py - (b * px + e * py);
        }
    } else {
        // 3D yol (rotateX / rotateY kart flip): T(ox+px, oy+py) * Rz * Ry * Rx * S(sx,sy) * T(-px,-py)
        auto makeRot = [](float deg, int axis) {
            Mat4 r = Mat4::identity();
            float rad = deg * 0.0174532925f;
            float c = std::cos(rad), s = std::sin(rad);
            if (axis == 0) { r.m[5] = c; r.m[6] = s; r.m[9] = -s; r.m[10] = c; }
            else if (axis == 1) { r.m[0] = c; r.m[2] = -s; r.m[8] = s; r.m[10] = c; }
            else { r.m[0] = c; r.m[1] = s; r.m[4] = -s; r.m[5] = c; }
            return r;
        };
        Mat4 t0 = Mat4::identity(); t0.m[12] = ox + px; t0.m[13] = oy + py;
        Mat4 t1 = Mat4::identity(); t1.m[0] = _sx; t1.m[5] = _sy; t1.m[12] = -px * _sx; t1.m[13] = -py * _sy;
        Mat4 rzy, rzyx, tmp;
        Mat4::multiply(makeRot(_rotZ, 2), makeRot(_rotY, 1), rzy);
        Mat4::multiply(rzy, makeRot(_rotX, 0), rzyx);
        Mat4::multiply(t0, rzyx, tmp);
        Mat4::multiply(tmp, t1, _localMatrix);
    }
    _localDirty = false;
}

const Mat4& Element::getWorldMatrix() const {
    if (parent != nullptr) {
        const Mat4& pm = parent->getWorldMatrix();
        int pv = parent->_worldVersion;
        if (_localDirty || _parentWorldVersion != pv) {
            if (_localDirty) rebuildLocalMatrix();
            if (!_is3D && !parent->_is3D)
                Mat4::multiply2D(pm, _localMatrix, _worldMatrix);
            else
                Mat4::multiply(pm, _localMatrix, _worldMatrix);
            _parentWorldVersion = pv;
            _worldVersion++;
        }
    } else if (_localDirty) {
        rebuildLocalMatrix();
        _worldMatrix = _localMatrix;
        _worldVersion++;
    }
    return _worldMatrix;
}

bool Element::setScroll(float x, float y) {
    float nx = std::clamp(x, 0.f, maxScrollX());
    float ny = std::clamp(y, 0.f, maxScrollY());
    if (std::fabs(nx - scrollX) < 1e-3f && std::fabs(ny - scrollY) < 1e-3f)
        return false;
    scrollX = nx;
    scrollY = ny;
    for (Element* p = this; p; p = p->parent)
        p->scrollDirty = true;
    return true;
}

void Element::syncTransformFromLayout(bool parentMoved, bool forceWalk) {
    if (isTextNode() || !yg) return;
    if (style.displayNone) {
        worldRect = {0, 0, 0, 0};
        YGNodeSetHasNewLayout(yg, false);
        return;
    }

    // Yoga'nin hasNewLayout bayragi degismemis + parent hareket etmemis + scroll/transform degisikligi yoksa alt agaci atla!
    bool hasNewLayout = YGNodeGetHasNewLayout(yg);
    if (!forceWalk && !parentMoved && !hasNewLayout && !_localDirty && !scrollDirty && !transformDirty)
        return;
    transformDirty = false;

    if (hasNewLayout)
        YGNodeSetHasNewLayout(yg, false);

    float lx = YGNodeLayoutGetLeft(yg);
    float ly = YGNodeLayoutGetTop(yg);
    float lw = YGNodeLayoutGetWidth(yg);
    float lh = YGNodeLayoutGetHeight(yg);
    if (std::isnan(lx)) lx = 0.f;
    if (std::isnan(ly)) ly = 0.f;
    if (std::isnan(lw)) lw = 0.f;
    if (std::isnan(lh)) lh = 0.f;

    // Ebeveynin scroll ofsetini cocugun lokal pozisyonuna uygula (0 Yoga relayout!)
    if (parent) {
        lx -= parent->scrollX;
        ly -= parent->scrollY;
    }

    const Length& trX = anim.hasEffective ? anim.effTranslateX : style.translateX;
    const Length& trY = anim.hasEffective ? anim.effTranslateY : style.translateY;
    float tx = resolveTranslate(trX, lw);
    float ty = resolveTranslate(trY, lh);
    float sx = anim.hasEffective ? anim.effScaleX : style.scaleX;
    float sy = anim.hasEffective ? anim.effScaleY : style.scaleY;
    float rz = anim.hasEffective ? anim.effRotDeg : style.rotationDeg;
    float rx = style.rotationXDeg;
    float ry = style.rotationYDeg;

    if (lx != _lx || ly != _ly || lw != _lw || lh != _lh ||
        tx != _tx || ty != _ty || sx != _sx || sy != _sy ||
        rz != _rotZ || rx != _rotX || ry != _rotY)
    {
        _lx = lx; _ly = ly; _lw = lw; _lh = lh;
        _tx = tx; _ty = ty; _sx = sx; _sy = sy;
        _rotZ = rz; _rotX = rx; _rotY = ry;
        _localDirty = true;
    }

    int prevVer = _worldVersion;
    const Mat4& wm = getWorldMatrix();
    bool moved = (_worldVersion != prevVer);
    if (moved || (worldRect.w == 0.f && lw > 0.f)) {
        // 4 koseyi dunyaya cevirip AABB'yi (getBoundingClientRect / scissor) yalniz matris degistiyse tazele
        float x0, y0, x1, y1, x2, y2, x3, y3;
        wm.transformPoint2D(0.f, 0.f, x0, y0);
        wm.transformPoint2D(lw,  0.f, x1, y1);
        wm.transformPoint2D(lw,  lh,  x2, y2);
        wm.transformPoint2D(0.f, lh,  x3, y3);
        float minX = std::min(std::min(x0, x1), std::min(x2, x3));
        float maxX = std::max(std::max(x0, x1), std::max(x2, x3));
        float minY = std::min(std::min(y0, y1), std::min(y2, y3));
        float maxY = std::max(std::max(y0, y1), std::max(y2, y3));
        worldRect = {minX, minY, maxX - minX, maxY - minY};
    }

    // Scrollable konteyner: icerik boyutunu (scrollWidth/scrollHeight) cocuk layout'larindan hesapla ve clamp et
    bool scChanged = scrollDirty;
    scrollDirty = false;
    if (style.canScrollX() || style.canScrollY()) {
        float maxX = lw, maxY = lh;
        float padR = YGNodeLayoutGetPadding(yg, YGEdgeRight);
        float padB = YGNodeLayoutGetPadding(yg, YGEdgeBottom);
        if (std::isnan(padR)) padR = 0.f;
        if (std::isnan(padB)) padB = 0.f;
        for (const auto& ch : children) {
            if (ch->isTextNode() || !ch->yg || ch->style.displayNone) continue;
            float cx = YGNodeLayoutGetLeft(ch->yg);
            float cy = YGNodeLayoutGetTop(ch->yg);
            float cw = YGNodeLayoutGetWidth(ch->yg);
            float chh = YGNodeLayoutGetHeight(ch->yg);
            float mR = YGNodeLayoutGetMargin(ch->yg, YGEdgeRight);
            float mB = YGNodeLayoutGetMargin(ch->yg, YGEdgeBottom);
            if (!std::isnan(cx) && !std::isnan(cw)) maxX = std::max(maxX, cx + cw + (std::isnan(mR) ? 0.f : mR) + padR);
            if (!std::isnan(cy) && !std::isnan(chh)) maxY = std::max(maxY, cy + chh + (std::isnan(mB) ? 0.f : mB) + padB);
        }
        contentW = maxX;
        contentH = maxY;
        float clX = std::clamp(scrollX, 0.f, maxScrollX());
        float clY = std::clamp(scrollY, 0.f, maxScrollY());
        if (clX != scrollX || clY != scrollY) {
            scrollX = clX;
            scrollY = clY;
            scChanged = true;
        }
    } else {
        contentW = lw;
        contentH = lh;
        if (scrollX != 0.f || scrollY != 0.f) { scrollX = scrollY = 0.f; scChanged = true; }
    }

    for (auto& ch : children)
        ch->syncTransformFromLayout(moved || scChanged, forceWalk);
}

void Element::computeWorldRects(float, float) {
    syncTransformFromLayout();
}

Element* Element::hitTest(float px, float py) {
    if (isTextNode() || !yg) return nullptr;
    float effOp = anim.hasEffective ? anim.effOpacity : style.opacity;
    if (style.displayNone || effOp <= 0.001f)
        return nullptr;

    // Dunya noktasini ters matrisle elementin lokal [0.._lw, 0.._lh] uzayina cevir (donmus/olcekli cocuklar tam isabet!)
    float lx = 0.f, ly = 0.f;
    bool inside = false;
    if (_lw > 0.f && _lh > 0.f && getWorldMatrix().inversePoint2D(px, py, lx, ly)) {
        inside = (lx >= 0.f && lx <= _lw && ly >= 0.f && ly <= _lh);
    }

    if (style.overflow != OverflowMode::Visible && !inside)
        return nullptr;

    // z-index varsa en ustteki z-index once test edilir (yoksa 0-alloc ters sira)
    bool hasZ = false;
    for (const auto& ch : children)
        if (ch->style.zIndex != 0) { hasZ = true; break; }

    if (hasZ && children.size() > 1) {
        std::vector<Element*> order;
        order.reserve(children.size());
        for (const auto& ch : children) order.push_back(ch.get());
        std::stable_sort(order.begin(), order.end(),
                         [](const Element* a, const Element* b) { return a->style.zIndex < b->style.zIndex; });
        for (int i = static_cast<int>(order.size()) - 1; i >= 0; i--) {
            if (auto* hit = order[i]->hitTest(px, py))
                return hit;
        }
    } else {
        for (int i = static_cast<int>(children.size()) - 1; i >= 0; i--) {
            if (auto* hit = children[i]->hitTest(px, py))
                return hit;
        }
    }

    if (inside && !style.pointerEventsNone)
        return this;
    return nullptr;
}

} // namespace dc
