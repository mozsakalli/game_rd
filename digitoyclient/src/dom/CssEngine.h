#pragma once

#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

#include "dom/Node.h"

namespace dc {

struct CssDecl {
    std::string prop;
    std::string val;
};

struct CssSelectorPart {
    std::string tag;   // "*" veya tag adi
    std::string id;
    std::vector<std::string> classes;
    bool directChild = false;
};

struct CssRule {
    std::vector<CssSelectorPart> parts;
    std::string pseudo; // "", "active", "hover", "disabled"
    std::vector<CssDecl> decls;
};

struct FontFaceDecl {
    std::string family;
    std::string srcUrl;
    std::string baseDir;
};

struct FilterDecl {
    std::string name;
    std::string srcUrl;
    std::string baseDir;
};

struct KeyframeClip {
    std::string name;
    std::vector<KeyframeStop> stops;
};

// Standart CSS stil sayfasi: :root var(--*), *, tag, #id, .class, descendant, >, :active/:hover/:disabled,
// @keyframes, @font-face, @filter, transition, animation, text-shadow, rotate, Yoga Flexbox, gradient, border, shadow.
class CssEngine {
public:
    void clear();
    void addStylesheet(const std::string& css, const std::string& baseDir = {});
    void setSafeAreaInsets(float top, float right, float bottom, float left);

    // Tum DOM agacina stilleri uygular (Yoga + ComputedStyle).
    void applyTree(Element* root) const;
    // Yalniz styleDirty == true olan dugumlere uygular (O(degisen) — statik dugumlere dokunmaz).
    bool applyDirtyTree(Element* root, bool* outNeedsAnim = nullptr) const;
    void applyElement(Element* el) const;

    const KeyframeClip* findKeyframes(const std::string& name) const;
    const std::vector<FontFaceDecl>& fontFaces() const { return _fontFaces; }
    const std::vector<FilterDecl>& filters() const { return _filters; }

    static bool parseColor(const std::string& s, Color& out);

private:
    std::unordered_map<std::string, std::string> _vars;
    std::vector<CssRule> _rules;
    std::unordered_map<std::string, KeyframeClip> _keyframes;
    std::vector<FontFaceDecl> _fontFaces;
    std::vector<FilterDecl> _filters;
    float _safeTop = 0.f, _safeRight = 0.f, _safeBottom = 0.f, _safeLeft = 0.f;

    std::string resolveVars(const std::string& val) const;
    static std::vector<CssDecl> parseDecls(const std::string& block);
    static bool parseSelector(const std::string& sel, CssRule& outRule);
    static bool matchesRule(const CssRule& rule, const Element* el);
    void parseKeyframesBlock(const std::string& name, const std::string& body);
    void applyDeclList(Element* el, const std::vector<CssDecl>& decls) const;
};

} // namespace dc
