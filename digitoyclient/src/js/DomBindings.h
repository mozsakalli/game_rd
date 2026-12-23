#pragma once

#include <functional>
#include <string>

struct JSContext;

namespace dc {

class Element;
class FontTable;
class MtsdfFont;

// Standart Web DOM API baglamasi:
// - document.body, getElementById, querySelector, createElement
// - Element: appendChild, insertBefore, removeChild, textContent, id, className, classList,
//   getAttribute/setAttribute/removeAttribute, style (Proxy: camelCase & kebab-case + setProperty),
//   addEventListener/removeEventListener, getBoundingClientRect
class DomBindings {
public:
    struct Host {
        Element* root = nullptr;
        MtsdfFont* font = nullptr;
        std::function<void()> markDirty;
        std::function<void(Element*)> onFocus;
        std::function<void()> onBlur;
        FontTable* fonts = nullptr;
    };

    static void install(JSContext* ctx, Host host);
    static void setRoot(JSContext* ctx, Element* root, MtsdfFont* font, FontTable* fonts = nullptr);
    static void shutdown(JSContext* ctx);

    // Native pointer / click olaylarini bubble sirasiyla JS listener'lara iletir.
    static void dispatchPointerEvent(JSContext* ctx, Element* target, const char* type, float clientX, float clientY);
    // Scroll olayini hedef elemanda tetikler.
    static void dispatchScrollEvent(JSContext* ctx, Element* target);
    // Input / change / focus / blur olaylarini hedef elemanda tetikler.
    static void dispatchSimpleEvent(JSContext* ctx, Element* target, const char* type);
};

} // namespace dc
