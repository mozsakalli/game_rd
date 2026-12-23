#include "js/DomBindings.h"

#include <algorithm>
#include <cctype>
#include <cstdio>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#include "quickjs.h"
#include "dom/Node.h"
#include "render/MtsdfFont.h"

namespace dc {

namespace {

struct ListenerEntry {
    std::string type;
    JSValue fn = JS_UNDEFINED;
};

struct DomState {
    DomBindings::Host host;
    JSClassID elemClassId = 0;
    JSValue elemProto = JS_UNDEFINED;
    JSValue styleProxyHelper = JS_UNDEFINED;

    // Onceden internlenmis JSAtom'lar (her event'te string hash/alloc = 0)
    JSAtom aType = JS_ATOM_NULL;
    JSAtom aClientX = JS_ATOM_NULL;
    JSAtom aClientY = JS_ATOM_NULL;
    JSAtom aTarget = JS_ATOM_NULL;
    JSAtom aCurrentTarget = JS_ATOM_NULL;
    JSAtom aStopped = JS_ATOM_NULL;
    JSAtom aStopPropagation = JS_ATOM_NULL;

    // Ortak Event prototipi (stopPropagation/preventDefault paylasilir; her dispatch taze W3C event objesi uretir)
    JSValue evProto = JS_UNDEFINED;

    // JS'te yaratilip henuz agaca eklenmemis (detached) elementlerin sahipligi
    std::unordered_map<Element*, std::unique_ptr<Element>> detached;
    // Element -> JS wrapper kimlik cache'i (=== kimligi + Preact expando alanlari korunur, 0 tekrar alloc)
    std::unordered_map<Element*, JSValue> wrappers;
    // Element -> dinleyici listesi
    std::unordered_map<Element*, std::vector<ListenerEntry>> listeners;
};

// Tek aktif JSContext basina durum (selftest'te birden fazla context icin map)
std::unordered_map<JSContext*, DomState> g_domStates;

DomState* domOf(JSContext* ctx) {
    auto it = g_domStates.find(ctx);
    return it != g_domStates.end() ? &it->second : nullptr;
}

void dumpErr(JSContext* ctx) {
    JSValue exc = JS_GetException(ctx);
    const char* s = JS_ToCString(ctx, exc);
    std::fprintf(stderr, "[dom:js] %s\n", s ? s : "<error>");
    if (s) JS_FreeCString(ctx, s);
    JS_FreeValue(ctx, exc);
}

std::string camelToKebab(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 4);
    for (char c : s) {
        if (c >= 'A' && c <= 'Z') {
            out.push_back('-');
            out.push_back(static_cast<char>(c - 'A' + 'a'));
        } else {
            out.push_back(c);
        }
    }
    return out;
}

Element* unwrapElement(JSContext* ctx, JSValueConst val) {
    auto* st = domOf(ctx);
    if (!st) return nullptr;
    return static_cast<Element*>(JS_GetOpaque(val, st->elemClassId));
}

JSValue wrapElement(JSContext* ctx, Element* el) {
    if (!el) return JS_NULL;
    auto* st = domOf(ctx);
    if (!st) return JS_NULL;
    auto it = st->wrappers.find(el);
    if (it != st->wrappers.end())
        return JS_DupValue(ctx, it->second);
    JSValue obj = JS_NewObjectProtoClass(ctx, st->elemProto, st->elemClassId);
    JS_SetOpaque(obj, el);
    st->wrappers[el] = JS_DupValue(ctx, obj);
    return obj;
}

void notifyDirty(DomState* st, Element* el = nullptr, bool subtree = false) {
    if (el) el->markStyleDirty(subtree);
    if (st && st->host.markDirty) st->host.markDirty();
}

std::unique_ptr<Element> takeOwnership(DomState* st, Element* child);

// --- Element metodlari & getter/setter -------------------------------------

JSValue jsElGetId(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? JS_NewString(ctx, el->id.c_str()) : JS_NewString(ctx, "");
}

JSValue jsElSetId(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) {
        if (el->id != s) {
            el->setAttr("id", s);
            notifyDirty(domOf(ctx), el, true);
        }
        JS_FreeCString(ctx, s);
    }
    return JS_UNDEFINED;
}

JSValue jsElGetTagName(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el) return JS_NewString(ctx, "");
    std::string up = el->tag;
    for (char& c : up) c = static_cast<char>(std::toupper(static_cast<unsigned char>(c)));
    return JS_NewString(ctx, up.c_str());
}

JSValue jsElGetNodeType(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewInt32(ctx, el ? el->nodeType() : 1);
}

JSValue jsElGetTextContent(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? JS_NewString(ctx, el->textContent.c_str()) : JS_NewString(ctx, "");
}

JSValue jsElSetTextContent(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!el || !st || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    const char* next = s ? s : "";
    if (el->textContent == next) {
        if (s) JS_FreeCString(ctx, s);
        return JS_UNDEFINED;
    }
    el->textContent = next;
    if (s) JS_FreeCString(ctx, s);
    Element* owner = el->isTextNode() ? el->parent : el;
    if (el->isTextNode()) {
        if (owner) owner->syncTextFromChildren();
    } else {
        MtsdfFont* resolved = st->host.fonts ? st->host.fonts->resolve(el->style.fontFamily) : st->host.font;
        el->setMeasureContext(resolved ? resolved : st->host.font, el->intrinsicW, el->intrinsicH);
    }
    // Metin degisince flex min-width: auto tabanini yapraktan koke O(derinlik) tazele (dil degisimi vb.)
    for (Element* p = owner; p != nullptr; p = p->parent)
        p->applyAutoMinSizeSelf();
    notifyDirty(st);
    return JS_UNDEFINED;
}

JSValue jsElGetCssText(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? JS_NewString(ctx, el->inlineStyle.c_str()) : JS_NewString(ctx, "");
}

JSValue jsElSetCssText(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    const char* next = s ? s : "";
    if (el->inlineStyle != next) {
        el->setAttr("style", next);
        notifyDirty(domOf(ctx), el, false);
    }
    if (s) JS_FreeCString(ctx, s);
    return JS_UNDEFINED;
}

JSValue jsElGetFirstChild(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? wrapElement(ctx, el->firstChildNode()) : JS_NULL;
}

JSValue jsElGetNextSibling(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? wrapElement(ctx, el->nextSiblingNode()) : JS_NULL;
}

JSValue jsElRemove(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!el || !st || !el->parent) return JS_UNDEFINED;
    auto own = el->parent->removeChild(el);
    if (own) {
        st->detached[el] = std::move(own);
        notifyDirty(st);
    }
    return JS_UNDEFINED;
}

JSValue jsElReplaceChild(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* parent = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!parent || !st || argc < 2) return JS_UNDEFINED;
    auto* newChild = unwrapElement(ctx, argv[0]);
    auto* oldChild = unwrapElement(ctx, argv[1]);
    if (!newChild || !oldChild || newChild == oldChild) return JS_DupValue(ctx, argv[1]);
    auto ownNew = takeOwnership(st, newChild);
    if (ownNew) parent->insertBefore(std::move(ownNew), oldChild);
    auto ownOld = parent->removeChild(oldChild);
    if (ownOld) st->detached[oldChild] = std::move(ownOld);
    notifyDirty(st);
    return JS_DupValue(ctx, argv[1]);
}

JSValue jsElGetDisabled(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewBool(ctx, el && el->disabled ? 1 : 0);
}

JSValue jsElSetDisabled(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    bool next = JS_ToBool(ctx, argv[0]) != 0;
    if (el->disabled != next) {
        el->disabled = next;
        notifyDirty(domOf(ctx), el, false);
    }
    return JS_UNDEFINED;
}

JSValue jsDocCreateTextNode(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = domOf(ctx);
    if (!st) return JS_NULL;
    auto el = std::make_unique<Element>("#text");
    if (argc >= 1) {
        const char* s = JS_ToCString(ctx, argv[0]);
        if (s) { el->textContent = s; JS_FreeCString(ctx, s); }
    }
    Element* raw = el.get();
    st->detached[raw] = std::move(el);
    return wrapElement(ctx, raw);
}

JSValue jsQueueMicrotask(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 1 || !JS_IsFunction(ctx, argv[0])) return JS_UNDEFINED;
    JSValue funcs[2];
    JSValue p = JS_NewPromiseCapability(ctx, funcs);
    JSValue r = JS_Call(ctx, funcs[0], JS_UNDEFINED, 0, nullptr);
    JS_FreeValue(ctx, r);
    JSValue thenFn = JS_GetPropertyStr(ctx, p, "then");
    if (JS_IsFunction(ctx, thenFn)) {
        JSValue cb = JS_DupValue(ctx, argv[0]);
        JSValue pr = JS_Call(ctx, thenFn, p, 1, &cb);
        JS_FreeValue(ctx, pr);
        JS_FreeValue(ctx, cb);
    }
    JS_FreeValue(ctx, thenFn);
    JS_FreeValue(ctx, p);
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return JS_UNDEFINED;
}

JSValue jsElGetClassName(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return el ? JS_NewString(ctx, el->classNameString().c_str()) : JS_NewString(ctx, "");
}

JSValue jsElSetClassName(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    const char* next = s ? s : "";
    if (el->getAttr("class") != next) {
        el->setAttr("class", next);
        notifyDirty(domOf(ctx), el, true);
    }
    if (s) JS_FreeCString(ctx, s);
    return JS_UNDEFINED;
}

JSValue jsElGetAttr(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_NULL;
    const char* k = JS_ToCString(ctx, argv[0]);
    if (!k) return JS_NULL;
    std::string kl = k;
    for (char& c : kl) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    JS_FreeCString(ctx, k);
    auto it = el->attrs.find(kl);
    return it != el->attrs.end() ? JS_NewString(ctx, it->second.c_str()) : JS_NULL;
}

JSValue jsElSetAttr(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 2) return JS_UNDEFINED;
    const char* k = JS_ToCString(ctx, argv[0]);
    const char* v = JS_ToCString(ctx, argv[1]);
    if (k && v) {
        std::string kl = k;
        for (char& c : kl) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        auto it = el->attrs.find(kl);
        if (it == el->attrs.end() || it->second != v) {
            el->setAttr(k, v);
            bool sub = (kl == "class" || kl == "id");
            notifyDirty(domOf(ctx), el, sub);
        }
    }
    if (k) JS_FreeCString(ctx, k);
    if (v) JS_FreeCString(ctx, v);
    return JS_UNDEFINED;
}

JSValue jsElRemoveAttr(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* k = JS_ToCString(ctx, argv[0]);
    if (k) {
        std::string kl = k;
        for (char& c : kl) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        if (el->attrs.find(kl) != el->attrs.end()) {
            el->removeAttr(k);
            bool sub = (kl == "class" || kl == "id");
            notifyDirty(domOf(ctx), el, sub);
        }
        JS_FreeCString(ctx, k);
    }
    return JS_UNDEFINED;
}

JSValue jsElSetStyleProp(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 2) return JS_UNDEFINED;
    const char* p = JS_ToCString(ctx, argv[0]);
    const char* v = JS_ToCString(ctx, argv[1]);
    if (p) {
        std::string kebab = camelToKebab(p);
        const char* next = v ? v : "";
        if (el->getInlineStyleProp(kebab) != next) {
            el->setInlineStyleProp(kebab, next);
            notifyDirty(domOf(ctx), el, false);
        }
    }
    if (p) JS_FreeCString(ctx, p);
    if (v) JS_FreeCString(ctx, v);
    return JS_UNDEFINED;
}

JSValue jsElGetStyleProp(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_NewString(ctx, "");
    const char* p = JS_ToCString(ctx, argv[0]);
    if (!p) return JS_NewString(ctx, "");
    std::string val = el->getInlineStyleProp(camelToKebab(p));
    JS_FreeCString(ctx, p);
    return JS_NewString(ctx, val.c_str());
}

JSValue jsElGetStyle(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JSValue cached = JS_GetPropertyStr(ctx, thisVal, "__styleCache");
    if (JS_IsObject(cached)) return cached;
    JS_FreeValue(ctx, cached);

    auto* st = domOf(ctx);
    if (!st || JS_IsUndefined(st->styleProxyHelper)) return JS_UNDEFINED;
    JSValue arg = JS_DupValue(ctx, thisVal);
    JSValue res = JS_Call(ctx, st->styleProxyHelper, JS_UNDEFINED, 1, &arg);
    JS_FreeValue(ctx, arg);
    if (JS_IsObject(res))
        JS_SetPropertyStr(ctx, const_cast<JSValue&>(thisVal), "__styleCache", JS_DupValue(ctx, res));
    return res;
}

// classList: add / remove / toggle / contains
JSValue jsClAdd(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    JSValue owner = JS_GetPropertyStr(ctx, thisVal, "__el");
    auto* el = unwrapElement(ctx, owner);
    JS_FreeValue(ctx, owner);
    if (!el) return JS_UNDEFINED;
    bool changed = false;
    for (int i = 0; i < argc; i++) {
        const char* s = JS_ToCString(ctx, argv[i]);
        if (s) {
            if (!el->hasClass(s)) { el->addClass(s); changed = true; }
            JS_FreeCString(ctx, s);
        }
    }
    if (changed) notifyDirty(domOf(ctx), el, true);
    return JS_UNDEFINED;
}

JSValue jsClRemove(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    JSValue owner = JS_GetPropertyStr(ctx, thisVal, "__el");
    auto* el = unwrapElement(ctx, owner);
    JS_FreeValue(ctx, owner);
    if (!el) return JS_UNDEFINED;
    bool changed = false;
    for (int i = 0; i < argc; i++) {
        const char* s = JS_ToCString(ctx, argv[i]);
        if (s) {
            if (el->hasClass(s)) { el->removeClass(s); changed = true; }
            JS_FreeCString(ctx, s);
        }
    }
    if (changed) notifyDirty(domOf(ctx), el, true);
    return JS_UNDEFINED;
}

JSValue jsClToggle(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    JSValue owner = JS_GetPropertyStr(ctx, thisVal, "__el");
    auto* el = unwrapElement(ctx, owner);
    JS_FreeValue(ctx, owner);
    if (!el || argc < 1) return JS_FALSE;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (!s) return JS_FALSE;
    bool nowHas = false;
    if (el->hasClass(s)) { el->removeClass(s); nowHas = false; }
    else { el->addClass(s); nowHas = true; }
    JS_FreeCString(ctx, s);
    notifyDirty(domOf(ctx), el, true);
    return JS_NewBool(ctx, nowHas);
}

JSValue jsClContains(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    JSValue owner = JS_GetPropertyStr(ctx, thisVal, "__el");
    auto* el = unwrapElement(ctx, owner);
    JS_FreeValue(ctx, owner);
    if (!el || argc < 1) return JS_FALSE;
    const char* s = JS_ToCString(ctx, argv[0]);
    bool has = s && el->hasClass(s);
    if (s) JS_FreeCString(ctx, s);
    return JS_NewBool(ctx, has);
}

JSValue jsElGetClassList(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JSValue cached = JS_GetPropertyStr(ctx, thisVal, "__clCache");
    if (JS_IsObject(cached)) return cached;
    JS_FreeValue(ctx, cached);

    JSValue cl = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, cl, "__el", JS_DupValue(ctx, thisVal));
    JS_SetPropertyStr(ctx, cl, "add", JS_NewCFunction(ctx, jsClAdd, "add", 1));
    JS_SetPropertyStr(ctx, cl, "remove", JS_NewCFunction(ctx, jsClRemove, "remove", 1));
    JS_SetPropertyStr(ctx, cl, "toggle", JS_NewCFunction(ctx, jsClToggle, "toggle", 1));
    JS_SetPropertyStr(ctx, cl, "contains", JS_NewCFunction(ctx, jsClContains, "contains", 1));
    JS_SetPropertyStr(ctx, const_cast<JSValue&>(thisVal), "__clCache", JS_DupValue(ctx, cl));
    return cl;
}

std::unique_ptr<Element> takeOwnership(DomState* st, Element* child) {
    if (child->parent)
        return child->parent->removeChild(child);
    auto it = st->detached.find(child);
    if (it != st->detached.end()) {
        auto own = std::move(it->second);
        st->detached.erase(it);
        return own;
    }
    return nullptr;
}

bool isAncestorOrSelf(const Element* candidateAncestor, const Element* node) {
    for (const Element* cur = node; cur != nullptr; cur = cur->parent) {
        if (cur == candidateAncestor) return true;
    }
    return false;
}

JSValue jsElAppendChild(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* parent = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!parent || !st || argc < 1) return JS_UNDEFINED;
    auto* child = unwrapElement(ctx, argv[0]);
    if (!child || isAncestorOrSelf(child, parent)) return JS_DupValue(ctx, argv[0]);
    auto own = takeOwnership(st, child);
    if (own) {
        parent->appendChild(std::move(own));
        notifyDirty(st, child, true);
    }
    return JS_DupValue(ctx, argv[0]);
}

JSValue jsElContains(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* self = unwrapElement(ctx, thisVal);
    if (!self || argc < 1) return JS_FALSE;
    auto* other = unwrapElement(ctx, argv[0]);
    for (const Element* cur = other; cur != nullptr; cur = cur->parent) {
        if (cur == self) return JS_TRUE;
    }
    return JS_FALSE;
}

JSValue jsElInsertBefore(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* parent = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!parent || !st || argc < 1) return JS_UNDEFINED;
    auto* child = unwrapElement(ctx, argv[0]);
    auto* ref = argc >= 2 ? unwrapElement(ctx, argv[1]) : nullptr;
    if (!child || isAncestorOrSelf(child, parent) || child == ref) return JS_DupValue(ctx, argv[0]);
    bool sameParent = (child->parent == parent);
    auto own = takeOwnership(st, child);
    if (own) {
        parent->insertBefore(std::move(own), ref);
        // Ayni parent icinde sira degisimi: stil ayni kalir, yalniz layout kirlenir (0 CSS maliyeti)
        notifyDirty(st, sameParent ? nullptr : child, !sameParent);
    }
    return JS_DupValue(ctx, argv[0]);
}

JSValue jsElRemoveChild(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* parent = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!parent || !st || argc < 1) return JS_UNDEFINED;
    auto* child = unwrapElement(ctx, argv[0]);
    if (!child) return JS_NULL;
    auto own = parent->removeChild(child);
    if (own) {
        st->detached[child] = std::move(own);
        notifyDirty(st, parent, false);
    }
    return JS_DupValue(ctx, argv[0]);
}

JSValue jsElGetParentNode(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return (el && el->parent) ? wrapElement(ctx, el->parent) : JS_NULL;
}

JSValue jsElGetChildren(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    JSValue arr = JS_NewArray(ctx);
    if (!el) return arr;
    for (size_t i = 0; i < el->children.size(); i++)
        JS_SetPropertyUint32(ctx, arr, static_cast<uint32_t>(i), wrapElement(ctx, el->children[i].get()));
    return arr;
}

JSValue jsElGetBoundingClientRect(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    JSValue r = JS_NewObject(ctx);
    float x = el ? el->worldRect.x : 0.f;
    float y = el ? el->worldRect.y : 0.f;
    float w = el ? el->worldRect.w : 0.f;
    float h = el ? el->worldRect.h : 0.f;
    JS_SetPropertyStr(ctx, r, "x", JS_NewFloat64(ctx, x));
    JS_SetPropertyStr(ctx, r, "y", JS_NewFloat64(ctx, y));
    JS_SetPropertyStr(ctx, r, "left", JS_NewFloat64(ctx, x));
    JS_SetPropertyStr(ctx, r, "top", JS_NewFloat64(ctx, y));
    JS_SetPropertyStr(ctx, r, "width", JS_NewFloat64(ctx, w));
    JS_SetPropertyStr(ctx, r, "height", JS_NewFloat64(ctx, h));
    JS_SetPropertyStr(ctx, r, "right", JS_NewFloat64(ctx, x + w));
    JS_SetPropertyStr(ctx, r, "bottom", JS_NewFloat64(ctx, y + h));
    return r;
}

JSValue jsElAddEventListener(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!el || !st || argc < 2 || !JS_IsFunction(ctx, argv[1])) return JS_UNDEFINED;
    const char* type = JS_ToCString(ctx, argv[0]);
    if (!type) return JS_UNDEFINED;
    st->listeners[el].push_back({type, JS_DupValue(ctx, argv[1])});
    JS_FreeCString(ctx, type);
    return JS_UNDEFINED;
}

JSValue jsElRemoveEventListener(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (!el || !st || argc < 2) return JS_UNDEFINED;
    const char* type = JS_ToCString(ctx, argv[0]);
    if (!type) return JS_UNDEFINED;
    auto it = st->listeners.find(el);
    if (it != st->listeners.end()) {
        auto& vec = it->second;
        for (size_t i = 0; i < vec.size(); i++) {
            if (vec[i].type == type && JS_VALUE_GET_PTR(vec[i].fn) == JS_VALUE_GET_PTR(argv[1])) {
                JS_FreeValue(ctx, vec[i].fn);
                vec.erase(vec.begin() + static_cast<ptrdiff_t>(i));
                break;
            }
        }
    }
    JS_FreeCString(ctx, type);
    return JS_UNDEFINED;
}

// --- document metodlari ----------------------------------------------------

JSValue jsDocGetBody(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    auto* st = domOf(ctx);
    return (st && st->host.root) ? wrapElement(ctx, st->host.root) : JS_NULL;
}

JSValue jsDocGetElementById(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = domOf(ctx);
    if (!st || !st->host.root || argc < 1) return JS_NULL;
    const char* id = JS_ToCString(ctx, argv[0]);
    if (!id) return JS_NULL;
    Element* found = st->host.root->findById(id);
    JS_FreeCString(ctx, id);
    return wrapElement(ctx, found);
}

JSValue jsDocQuerySelector(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = domOf(ctx);
    if (!st || !st->host.root || argc < 1) return JS_NULL;
    const char* sel = JS_ToCString(ctx, argv[0]);
    if (!sel) return JS_NULL;
    Element* found = st->host.root->querySelector(sel);
    JS_FreeCString(ctx, sel);
    return wrapElement(ctx, found);
}

JSValue jsDocCreateElement(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = domOf(ctx);
    if (!st || argc < 1) return JS_NULL;
    const char* tag = JS_ToCString(ctx, argv[0]);
    if (!tag) return JS_NULL;
    auto el = std::make_unique<Element>(tag);
    JS_FreeCString(ctx, tag);
    el->setMeasureContext(st->host.font, 0.f, 0.f);
    Element* raw = el.get();
    st->detached[raw] = std::move(el);
    return wrapElement(ctx, raw);
}

JSValue jsDocCreateElementNS(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_NULL;
    return jsDocCreateElement(ctx, thisVal, 1, &argv[1]);
}

JSValue jsEvStopProp(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JS_SetPropertyStr(ctx, const_cast<JSValue&>(thisVal), "__stopped", JS_TRUE);
    return JS_UNDEFINED;
}

JSValue jsEvPreventDefault(JSContext*, JSValueConst, int, JSValueConst*) {
    return JS_UNDEFINED;
}

JSValue jsElGetScrollTop(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->scrollY : 0.0);
}
JSValue jsElSetScrollTop(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    double v = 0.0;
    if (el && argc >= 1 && JS_ToFloat64(ctx, &v, argv[0]) == 0) {
        if (el->setScroll(el->scrollX, static_cast<float>(v)))
            DomBindings::dispatchScrollEvent(ctx, el);
    }
    return JS_UNDEFINED;
}
JSValue jsElGetScrollLeft(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->scrollX : 0.0);
}
JSValue jsElSetScrollLeft(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    double v = 0.0;
    if (el && argc >= 1 && JS_ToFloat64(ctx, &v, argv[0]) == 0) {
        if (el->setScroll(static_cast<float>(v), el->scrollY))
            DomBindings::dispatchScrollEvent(ctx, el);
    }
    return JS_UNDEFINED;
}
JSValue jsElGetScrollWidth(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->contentW : 0.0);
}
JSValue jsElGetScrollHeight(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->contentH : 0.0);
}
JSValue jsElGetClientWidth(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->layoutWidth() : 0.0);
}
JSValue jsElGetClientHeight(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewFloat64(ctx, el ? el->layoutHeight() : 0.0);
}
JSValue jsElScrollTo(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    float nx = el->scrollX, ny = el->scrollY;
    if (JS_IsObject(argv[0])) {
        JSValue jl = JS_GetPropertyStr(ctx, argv[0], "left");
        JSValue jt = JS_GetPropertyStr(ctx, argv[0], "top");
        double d = 0.0;
        if (!JS_IsUndefined(jl) && JS_ToFloat64(ctx, &d, jl) == 0) nx = static_cast<float>(d);
        if (!JS_IsUndefined(jt) && JS_ToFloat64(ctx, &d, jt) == 0) ny = static_cast<float>(d);
        JS_FreeValue(ctx, jl);
        JS_FreeValue(ctx, jt);
    } else {
        double dx = 0.0, dy = 0.0;
        if (JS_ToFloat64(ctx, &dx, argv[0]) == 0) nx = static_cast<float>(dx);
        if (argc >= 2 && JS_ToFloat64(ctx, &dy, argv[1]) == 0) ny = static_cast<float>(dy);
    }
    if (el->setScroll(nx, ny))
        DomBindings::dispatchScrollEvent(ctx, el);
    return JS_UNDEFINED;
}

JSValue jsElGetValue(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewString(ctx, el ? el->inputValue.c_str() : "");
}
JSValue jsElSetValue(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) {
        el->inputValue = s;
        JS_FreeCString(ctx, s);
    }
    return JS_UNDEFINED;
}
JSValue jsElGetPlaceholder(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewString(ctx, el ? el->getAttr("placeholder").c_str() : "");
}
JSValue jsElSetPlaceholder(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) { el->setAttr("placeholder", s); JS_FreeCString(ctx, s); }
    return JS_UNDEFINED;
}
JSValue jsElGetType(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    std::string t = el ? el->getAttr("type") : "";
    return JS_NewString(ctx, t.empty() ? "text" : t.c_str());
}
JSValue jsElSetType(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) { el->setAttr("type", s); JS_FreeCString(ctx, s); }
    return JS_UNDEFINED;
}
JSValue jsElGetSrc(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    return JS_NewString(ctx, el ? el->getAttr("src").c_str() : "");
}
JSValue jsElSetSrc(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* el = unwrapElement(ctx, thisVal);
    if (!el || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) {
        if (el->getAttr("src") != s) {
            el->setAttr("src", s);
            notifyDirty(domOf(ctx));
        }
        JS_FreeCString(ctx, s);
    }
    return JS_UNDEFINED;
}
JSValue jsElFocus(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* el = unwrapElement(ctx, thisVal);
    auto* st = domOf(ctx);
    if (el && st && st->host.onFocus) st->host.onFocus(el);
    return JS_UNDEFINED;
}
JSValue jsElBlur(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    auto* st = domOf(ctx);
    if (st && st->host.onBlur) st->host.onBlur();
    return JS_UNDEFINED;
}

void defineGetterSetter(JSContext* ctx, JSValue proto, const char* name, JSCFunction* getter, JSCFunction* setter) {
    JSAtom atom = JS_NewAtom(ctx, name);
    JSValue g = getter ? JS_NewCFunction(ctx, getter, name, 0) : JS_UNDEFINED;
    JSValue s = setter ? JS_NewCFunction(ctx, setter, name, 1) : JS_UNDEFINED;
    JS_DefinePropertyGetSet(ctx, proto, atom, g, s, JS_PROP_CONFIGURABLE | JS_PROP_ENUMERABLE);
    JS_FreeAtom(ctx, atom);
}

} // namespace

void DomBindings::install(JSContext* ctx, Host host) {
    auto& st = g_domStates[ctx];
    st.host = std::move(host);

    if (st.elemClassId == 0) {
        JSClassDef def{};
        def.class_name = "Element";
        JS_NewClassID(JS_GetRuntime(ctx), &st.elemClassId);
        JS_NewClass(JS_GetRuntime(ctx), st.elemClassId, &def);
    }

    st.elemProto = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, st.elemProto, "appendChild", JS_NewCFunction(ctx, jsElAppendChild, "appendChild", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "insertBefore", JS_NewCFunction(ctx, jsElInsertBefore, "insertBefore", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "removeChild", JS_NewCFunction(ctx, jsElRemoveChild, "removeChild", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "replaceChild", JS_NewCFunction(ctx, jsElReplaceChild, "replaceChild", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "remove", JS_NewCFunction(ctx, jsElRemove, "remove", 0));
    JS_SetPropertyStr(ctx, st.elemProto, "contains", JS_NewCFunction(ctx, jsElContains, "contains", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "getAttribute", JS_NewCFunction(ctx, jsElGetAttr, "getAttribute", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "setAttribute", JS_NewCFunction(ctx, jsElSetAttr, "setAttribute", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "removeAttribute", JS_NewCFunction(ctx, jsElRemoveAttr, "removeAttribute", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "getBoundingClientRect", JS_NewCFunction(ctx, jsElGetBoundingClientRect, "getBoundingClientRect", 0));
    JS_SetPropertyStr(ctx, st.elemProto, "scrollTo", JS_NewCFunction(ctx, jsElScrollTo, "scrollTo", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "focus", JS_NewCFunction(ctx, jsElFocus, "focus", 0));
    JS_SetPropertyStr(ctx, st.elemProto, "blur", JS_NewCFunction(ctx, jsElBlur, "blur", 0));
    JS_SetPropertyStr(ctx, st.elemProto, "addEventListener", JS_NewCFunction(ctx, jsElAddEventListener, "addEventListener", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "removeEventListener", JS_NewCFunction(ctx, jsElRemoveEventListener, "removeEventListener", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "__setStyleProp", JS_NewCFunction(ctx, jsElSetStyleProp, "__setStyleProp", 2));
    JS_SetPropertyStr(ctx, st.elemProto, "__getStyleProp", JS_NewCFunction(ctx, jsElGetStyleProp, "__getStyleProp", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "__setCssText", JS_NewCFunction(ctx, jsElSetCssText, "__setCssText", 1));
    JS_SetPropertyStr(ctx, st.elemProto, "onclick", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onscroll", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "oninput", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onchange", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onfocus", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onblur", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onkeydown", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onpointerdown", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onpointermove", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onpointerup", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onmousedown", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onmousemove", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "onmouseup", JS_NULL);
    JS_SetPropertyStr(ctx, st.elemProto, "__getCssText", JS_NewCFunction(ctx, jsElGetCssText, "__getCssText", 0));

    defineGetterSetter(ctx, st.elemProto, "id", jsElGetId, jsElSetId);
    defineGetterSetter(ctx, st.elemProto, "tagName", jsElGetTagName, nullptr);
    defineGetterSetter(ctx, st.elemProto, "nodeName", jsElGetTagName, nullptr);
    defineGetterSetter(ctx, st.elemProto, "nodeType", jsElGetNodeType, nullptr);
    defineGetterSetter(ctx, st.elemProto, "textContent", jsElGetTextContent, jsElSetTextContent);
    defineGetterSetter(ctx, st.elemProto, "data", jsElGetTextContent, jsElSetTextContent);
    defineGetterSetter(ctx, st.elemProto, "nodeValue", jsElGetTextContent, jsElSetTextContent);
    defineGetterSetter(ctx, st.elemProto, "className", jsElGetClassName, jsElSetClassName);
    defineGetterSetter(ctx, st.elemProto, "classList", jsElGetClassList, nullptr);
    defineGetterSetter(ctx, st.elemProto, "style", jsElGetStyle, nullptr);
    defineGetterSetter(ctx, st.elemProto, "disabled", jsElGetDisabled, jsElSetDisabled);
    defineGetterSetter(ctx, st.elemProto, "parentNode", jsElGetParentNode, nullptr);
    defineGetterSetter(ctx, st.elemProto, "firstChild", jsElGetFirstChild, nullptr);
    defineGetterSetter(ctx, st.elemProto, "nextSibling", jsElGetNextSibling, nullptr);
    defineGetterSetter(ctx, st.elemProto, "children", jsElGetChildren, nullptr);
    defineGetterSetter(ctx, st.elemProto, "childNodes", jsElGetChildren, nullptr);
    defineGetterSetter(ctx, st.elemProto, "scrollTop", jsElGetScrollTop, jsElSetScrollTop);
    defineGetterSetter(ctx, st.elemProto, "scrollLeft", jsElGetScrollLeft, jsElSetScrollLeft);
    defineGetterSetter(ctx, st.elemProto, "scrollWidth", jsElGetScrollWidth, nullptr);
    defineGetterSetter(ctx, st.elemProto, "scrollHeight", jsElGetScrollHeight, nullptr);
    defineGetterSetter(ctx, st.elemProto, "clientWidth", jsElGetClientWidth, nullptr);
    defineGetterSetter(ctx, st.elemProto, "clientHeight", jsElGetClientHeight, nullptr);
    defineGetterSetter(ctx, st.elemProto, "value", jsElGetValue, jsElSetValue);
    defineGetterSetter(ctx, st.elemProto, "placeholder", jsElGetPlaceholder, jsElSetPlaceholder);
    defineGetterSetter(ctx, st.elemProto, "type", jsElGetType, jsElSetType);
    defineGetterSetter(ctx, st.elemProto, "src", jsElGetSrc, jsElSetSrc);

    // el.style Proxy: el.style.width = "80%" / el.style.cssText = "..." / el.style.setProperty(...)
    const char* helperSrc =
        "(function(el){ return new Proxy({}, {"
        "  get(_, p) {"
        "    if (p === 'cssText') return el.__getCssText();"
        "    if (p === 'setProperty') return (k, v) => el.__setStyleProp(k, String(v));"
        "    if (p === 'getPropertyValue') return (k) => el.__getStyleProp(k);"
        "    return typeof p === 'string' ? el.__getStyleProp(p) : undefined;"
        "  },"
        "  set(_, p, v) {"
        "    if (p === 'cssText') { el.__setCssText(v == null ? '' : String(v)); return true; }"
        "    if (typeof p === 'string') el.__setStyleProp(p, v == null ? '' : String(v));"
        "    return true;"
        "  }"
        "}); })";
    st.styleProxyHelper = JS_Eval(ctx, helperSrc, std::strlen(helperSrc), "<style-proxy>", JS_EVAL_TYPE_GLOBAL);

    JSValue doc = JS_NewObject(ctx);
    defineGetterSetter(ctx, doc, "body", jsDocGetBody, nullptr);
    JS_SetPropertyStr(ctx, doc, "getElementById", JS_NewCFunction(ctx, jsDocGetElementById, "getElementById", 1));
    JS_SetPropertyStr(ctx, doc, "querySelector", JS_NewCFunction(ctx, jsDocQuerySelector, "querySelector", 1));
    JS_SetPropertyStr(ctx, doc, "createElement", JS_NewCFunction(ctx, jsDocCreateElement, "createElement", 1));
    JS_SetPropertyStr(ctx, doc, "createElementNS", JS_NewCFunction(ctx, jsDocCreateElementNS, "createElementNS", 2));
    JS_SetPropertyStr(ctx, doc, "createTextNode", JS_NewCFunction(ctx, jsDocCreateTextNode, "createTextNode", 1));

    st.aType            = JS_NewAtom(ctx, "type");
    st.aClientX         = JS_NewAtom(ctx, "clientX");
    st.aClientY         = JS_NewAtom(ctx, "clientY");
    st.aTarget          = JS_NewAtom(ctx, "target");
    st.aCurrentTarget   = JS_NewAtom(ctx, "currentTarget");
    st.aStopped         = JS_NewAtom(ctx, "__stopped");
    st.aStopPropagation = JS_NewAtom(ctx, "stopPropagation");

    st.evProto = JS_NewObject(ctx);
    JS_SetProperty(ctx, st.evProto, st.aStopPropagation, JS_NewCFunction(ctx, jsEvStopProp, "stopPropagation", 0));
    JS_SetPropertyStr(ctx, st.evProto, "preventDefault", JS_NewCFunction(ctx, jsEvPreventDefault, "preventDefault", 0));

    JSValue global = JS_GetGlobalObject(ctx);
    JS_SetPropertyStr(ctx, global, "document", doc);
    JS_SetPropertyStr(ctx, global, "queueMicrotask", JS_NewCFunction(ctx, jsQueueMicrotask, "queueMicrotask", 1));
    JS_FreeValue(ctx, global);
}

void DomBindings::setRoot(JSContext* ctx, Element* root, MtsdfFont* font, FontTable* fonts) {
    auto* st = domOf(ctx);
    if (!st) return;
    st->host.root = root;
    st->host.font = font;
    st->host.fonts = fonts;
}

void DomBindings::shutdown(JSContext* ctx) {
    auto it = g_domStates.find(ctx);
    if (it == g_domStates.end()) return;
    auto& st = it->second;
    for (auto& kv : st.listeners) {
        for (auto& le : kv.second)
            JS_FreeValue(ctx, le.fn);
    }
    st.listeners.clear();
    for (auto& kv : st.wrappers)
        JS_FreeValue(ctx, kv.second);
    st.wrappers.clear();
    st.detached.clear();
    if (!JS_IsUndefined(st.evProto)) JS_FreeValue(ctx, st.evProto);
    if (!JS_IsUndefined(st.elemProto)) JS_FreeValue(ctx, st.elemProto);
    if (!JS_IsUndefined(st.styleProxyHelper)) JS_FreeValue(ctx, st.styleProxyHelper);
    JSAtom* atoms[] = {
        &st.aType, &st.aClientX, &st.aClientY, &st.aTarget, &st.aCurrentTarget, &st.aStopped, &st.aStopPropagation
    };
    for (JSAtom* a : atoms) {
        if (*a != JS_ATOM_NULL) { JS_FreeAtom(ctx, *a); *a = JS_ATOM_NULL; }
    }
    g_domStates.erase(it);
}

void DomBindings::dispatchPointerEvent(JSContext* ctx, Element* target, const char* type, float clientX, float clientY) {
    auto* st = domOf(ctx);
    if (!st || !target || !type) return;

    const bool isClick = (std::strcmp(type, "click") == 0);

    // Bubble zincirini onceden topla + bu olay tipi icin hic dinleyici yoksa JS'e hic gecme (0 alloc!)
    std::vector<Element*> chain;
    bool hasAnyListener = false;
    for (Element* cur = target; cur != nullptr; cur = cur->parent) {
        chain.push_back(cur);
        if (!hasAnyListener) {
            auto lit = st->listeners.find(cur);
            if (lit != st->listeners.end()) {
                for (const auto& le : lit->second) {
                    if (le.type == type) { hasAnyListener = true; break; }
                }
            }
            if (!hasAnyListener && isClick && !cur->getAttr("onclick").empty())
                hasAnyListener = true;
        }
    }
    if (!hasAnyListener) return;

    // W3C sozlesmesi: her dispatch benzersiz bir Event ornegidir (Preact vb. event ustune ozel stamp yazar).
    // stopPropagation/preventDefault evProto'dan miras alinir (0 fonksiyon alloc) ve refcount ile aninda free edilir.
    JSValue ev = JS_NewObjectProto(ctx, st->evProto);
    JS_SetProperty(ctx, ev, st->aType, JS_NewString(ctx, type));
    JS_SetProperty(ctx, ev, st->aClientX, JS_NewFloat64(ctx, clientX));
    JS_SetProperty(ctx, ev, st->aClientY, JS_NewFloat64(ctx, clientY));
    JS_SetProperty(ctx, ev, st->aTarget, wrapElement(ctx, target));
    JS_SetProperty(ctx, ev, st->aStopped, JS_FALSE);

    for (Element* cur : chain) {
        st = domOf(ctx);
        if (!st) break;
        JS_SetProperty(ctx, ev, st->aCurrentTarget, wrapElement(ctx, cur));

        // 1) addEventListener dinleyicileri
        auto it = st->listeners.find(cur);
        if (it != st->listeners.end()) {
            // Kopya uzerinden don (handler icinde remove/add guvenli olsun)
            std::vector<JSValue> cbs;
            for (const auto& le : it->second)
                if (le.type == type) cbs.push_back(JS_DupValue(ctx, le.fn));
            if (!cbs.empty()) {
                JSValue thisEl = wrapElement(ctx, cur);
                for (JSValue cb : cbs) {
                    JSValue r = JS_Call(ctx, cb, thisEl, 1, &ev);
                    if (JS_IsException(r)) dumpErr(ctx);
                    JS_FreeValue(ctx, r);
                    JS_FreeValue(ctx, cb);
                }
                JS_FreeValue(ctx, thisEl);
            }
        }

        // 2) Inline onclick="..." attribute (yalniz "click" olayinda)
        if (isClick && domOf(ctx) != nullptr) {
            std::string attr = cur->getAttr("onclick");
            if (!attr.empty()) {
                JSValue r = JS_Eval(ctx, attr.c_str(), attr.size(), "<onclick>", JS_EVAL_TYPE_GLOBAL);
                if (JS_IsException(r)) dumpErr(ctx);
                JS_FreeValue(ctx, r);
            }
        }

        st = domOf(ctx);
        if (!st) break;
        JSValue stopped = JS_GetProperty(ctx, ev, st->aStopped);
        bool isStopped = JS_ToBool(ctx, stopped) != 0;
        JS_FreeValue(ctx, stopped);
        if (isStopped) break;
    }

    JS_FreeValue(ctx, ev);
}

void DomBindings::dispatchScrollEvent(JSContext* ctx, Element* target) {
    auto* st = domOf(ctx);
    if (!st || !target) return;
    auto it = st->listeners.find(target);
    if (it == st->listeners.end()) return;
    std::vector<JSValue> cbs;
    for (const auto& le : it->second)
        if (le.type == "scroll") cbs.push_back(JS_DupValue(ctx, le.fn));
    if (cbs.empty()) return;

    JSValue ev = JS_NewObjectProto(ctx, st->evProto);
    JS_SetProperty(ctx, ev, st->aType, JS_NewString(ctx, "scroll"));
    JS_SetProperty(ctx, ev, st->aTarget, wrapElement(ctx, target));
    JS_SetProperty(ctx, ev, st->aCurrentTarget, wrapElement(ctx, target));
    JSValue thisEl = wrapElement(ctx, target);
    for (JSValue cb : cbs) {
        JSValue r = JS_Call(ctx, cb, thisEl, 1, &ev);
        if (JS_IsException(r)) dumpErr(ctx);
        JS_FreeValue(ctx, r);
        JS_FreeValue(ctx, cb);
    }
    JS_FreeValue(ctx, thisEl);
    JS_FreeValue(ctx, ev);
}

void DomBindings::dispatchSimpleEvent(JSContext* ctx, Element* target, const char* type) {
    auto* st = domOf(ctx);
    if (!st || !target) return;
    JSValue ev = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, ev, "type", JS_NewString(ctx, type));
    JS_SetPropertyStr(ctx, ev, "target", wrapElement(ctx, target));
    JSValue thisEl = wrapElement(ctx, target);

    // 1) on<type> ozelligi
    std::string onName = std::string("on") + type;
    JSValue onFn = JS_GetPropertyStr(ctx, thisEl, onName.c_str());
    if (JS_IsFunction(ctx, onFn)) {
        JSValue r = JS_Call(ctx, onFn, thisEl, 1, &ev);
        if (JS_IsException(r)) dumpErr(ctx);
        JS_FreeValue(ctx, r);
    }
    JS_FreeValue(ctx, onFn);

    // 2) addEventListener dinleyicileri
    auto it = st->listeners.find(target);
    if (it != st->listeners.end()) {
        std::vector<JSValue> cbs;
        for (const auto& le : it->second)
            if (le.type == type) cbs.push_back(JS_DupValue(ctx, le.fn));
        for (JSValue cb : cbs) {
            JSValue r = JS_Call(ctx, cb, thisEl, 1, &ev);
            if (JS_IsException(r)) dumpErr(ctx);
            JS_FreeValue(ctx, r);
            JS_FreeValue(ctx, cb);
        }
    }
    JS_FreeValue(ctx, thisEl);
    JS_FreeValue(ctx, ev);
}

} // namespace dc
