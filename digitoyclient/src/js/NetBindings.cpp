#include "js/NetBindings.h"

#include <cstdio>
#include <cstring>
#include <string>
#include <unordered_map>
#include <vector>

#include "quickjs.h"
#include "de_async.h"
#include "de_fs.h"
#include "de_net.h"

namespace dc {

namespace {

struct PendingFetch {
    JSValue resolve = JS_UNDEFINED;
    JSValue reject = JS_UNDEFINED;
};

struct ActiveWs {
    int id = 0;
    int readyState = 0; // 0=CONNECTING, 1=OPEN, 2=CLOSING, 3=CLOSED
    JSValue jsObj = JS_UNDEFINED;
};

std::unordered_map<int, PendingFetch> g_fetches;
std::unordered_map<int, ActiveWs> g_sockets;
JSClassID g_wsClassId = 0;

struct NetAtoms {
    JSContext* ctx = nullptr;
    JSAtom type = JS_ATOM_NULL;
    JSAtom data = JS_ATOM_NULL;
    JSAtom code = JS_ATOM_NULL;
    JSAtom reason = JS_ATOM_NULL;
    JSAtom message = JS_ATOM_NULL;
    JSAtom readyState = JS_ATOM_NULL;
    JSAtom listeners = JS_ATOM_NULL;
    JSAtom onopen = JS_ATOM_NULL;
    JSAtom onmessage = JS_ATOM_NULL;
    JSAtom onclose = JS_ATOM_NULL;
    JSAtom onerror = JS_ATOM_NULL;
    JSAtom evOpen = JS_ATOM_NULL;
    JSAtom evMessage = JS_ATOM_NULL;
    JSAtom evClose = JS_ATOM_NULL;
    JSAtom evError = JS_ATOM_NULL;

    void init(JSContext* c) {
        free();
        ctx = c;
        type       = JS_NewAtom(c, "type");
        data       = JS_NewAtom(c, "data");
        code       = JS_NewAtom(c, "code");
        reason     = JS_NewAtom(c, "reason");
        message    = JS_NewAtom(c, "message");
        readyState = JS_NewAtom(c, "readyState");
        listeners  = JS_NewAtom(c, "__listeners");
        onopen     = JS_NewAtom(c, "onopen");
        onmessage  = JS_NewAtom(c, "onmessage");
        onclose    = JS_NewAtom(c, "onclose");
        onerror    = JS_NewAtom(c, "onerror");
        evOpen     = JS_NewAtom(c, "open");
        evMessage  = JS_NewAtom(c, "message");
        evClose    = JS_NewAtom(c, "close");
        evError    = JS_NewAtom(c, "error");
    }

    void free() {
        if (!ctx) return;
        JSAtom* all[] = {
            &type, &data, &code, &reason, &message, &readyState, &listeners,
            &onopen, &onmessage, &onclose, &onerror, &evOpen, &evMessage, &evClose, &evError
        };
        for (JSAtom* a : all) {
            if (*a != JS_ATOM_NULL) { JS_FreeAtom(ctx, *a); *a = JS_ATOM_NULL; }
        }
        ctx = nullptr;
    }
};

NetAtoms g_netAtoms;

// Zero-copy WS binary ArrayBuffer serbest birakma (de_async_complete buffer'ini kopyalamadan JS'e devreder)
void* wsReallocAsyncBuf(JSRuntime*, void*, void* ptr, size_t size) {
    if (size == 0) {
        if (ptr) de_async_free(ptr);
        return nullptr;
    }
    return nullptr; // max_len == 0 -> resize desteklenmez
}

void dumpJsErr(JSContext* ctx) {
    JSValue exc = JS_GetException(ctx);
    const char* s = JS_ToCString(ctx, exc);
    std::fprintf(stderr, "[net:js] %s\n", s ? s : "<error>");
    if (s) JS_FreeCString(ctx, s);
    JS_FreeValue(ctx, exc);
}

void callListener(JSContext* ctx, JSValue obj, JSAtom onAtom, JSAtom evAtom, JSValue arg) {
    JSValue fn = JS_GetProperty(ctx, obj, onAtom);
    if (JS_IsFunction(ctx, fn)) {
        JSValue r = JS_Call(ctx, fn, obj, 1, &arg);
        if (JS_IsException(r)) dumpJsErr(ctx);
        JS_FreeValue(ctx, r);
    }
    JS_FreeValue(ctx, fn);

    // addEventListener ile eklenenler (__listeners[type])
    JSValue map = JS_GetProperty(ctx, obj, g_netAtoms.listeners);
    if (JS_IsObject(map)) {
        JSValue arr = JS_GetProperty(ctx, map, evAtom);
        if (JS_IsArray(arr)) {
            int64_t len = 0;
            JS_GetLength(ctx, arr, &len);
            for (int64_t i = 0; i < len; i++) {
                JSValue cb = JS_GetPropertyUint32(ctx, arr, static_cast<uint32_t>(i));
                if (JS_IsFunction(ctx, cb)) {
                    JSValue r = JS_Call(ctx, cb, obj, 1, &arg);
                    if (JS_IsException(r)) dumpJsErr(ctx);
                    JS_FreeValue(ctx, r);
                }
                JS_FreeValue(ctx, cb);
            }
        }
        JS_FreeValue(ctx, arr);
    }
    JS_FreeValue(ctx, map);
}

// --- localStorage (de_prefs_*) ---------------------------------------------

JSValue jsLsGetItem(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 1) return JS_NULL;
    const char* k = JS_ToCString(ctx, argv[0]);
    if (!k) return JS_NULL;
    void* out = nullptr;
    int len = 0;
    int ok = de_prefs_get(k, &out, &len);
    JS_FreeCString(ctx, k);
    if (!ok || !out) return JS_NULL;
    JSValue str = JS_NewStringLen(ctx, static_cast<const char*>(out), static_cast<size_t>(len));
    de_prefs_free(out);
    return str;
}

JSValue jsLsSetItem(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_UNDEFINED;
    const char* k = JS_ToCString(ctx, argv[0]);
    const char* v = JS_ToCString(ctx, argv[1]);
    if (k && v) {
        de_prefs_set(k, v);
        de_prefs_save();
    }
    if (k) JS_FreeCString(ctx, k);
    if (v) JS_FreeCString(ctx, v);
    return JS_UNDEFINED;
}

JSValue jsLsRemoveItem(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 1) return JS_UNDEFINED;
    const char* k = JS_ToCString(ctx, argv[0]);
    if (k) {
        de_prefs_delete(k);
        de_prefs_save();
        JS_FreeCString(ctx, k);
    }
    return JS_UNDEFINED;
}

JSValue jsLsClear(JSContext*, JSValueConst, int, JSValueConst*) {
    de_prefs_delete_all();
    de_prefs_save();
    return JS_UNDEFINED;
}

// --- fetch(url, init) -> Promise<Response> ---------------------------------

JSValue jsRespText(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JSValue body = JS_GetPropertyStr(ctx, thisVal, "__body");
    size_t len = 0;
    uint8_t* ptr = JS_GetArrayBuffer(ctx, &len, body);
    JSValue res = ptr ? JS_NewStringLen(ctx, reinterpret_cast<const char*>(ptr), len) : JS_NewString(ctx, "");
    JS_FreeValue(ctx, body);

    JSValue funcs[2];
    JSValue p = JS_NewPromiseCapability(ctx, funcs);
    JSValue r = JS_Call(ctx, funcs[0], JS_UNDEFINED, 1, &res);
    JS_FreeValue(ctx, r);
    JS_FreeValue(ctx, res);
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return p;
}

JSValue jsRespJson(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JSValue body = JS_GetPropertyStr(ctx, thisVal, "__body");
    size_t len = 0;
    uint8_t* ptr = JS_GetArrayBuffer(ctx, &len, body);
    JSValue parsed = ptr ? JS_ParseJSON(ctx, reinterpret_cast<const char*>(ptr), len, "<fetch.json>") : JS_NULL;
    JS_FreeValue(ctx, body);

    JSValue funcs[2];
    JSValue p = JS_NewPromiseCapability(ctx, funcs);
    if (JS_IsException(parsed)) {
        JSValue exc = JS_GetException(ctx);
        JSValue r = JS_Call(ctx, funcs[1], JS_UNDEFINED, 1, &exc);
        JS_FreeValue(ctx, r);
        JS_FreeValue(ctx, exc);
    } else {
        JSValue r = JS_Call(ctx, funcs[0], JS_UNDEFINED, 1, &parsed);
        JS_FreeValue(ctx, r);
        JS_FreeValue(ctx, parsed);
    }
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return p;
}

JSValue jsRespArrayBuffer(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    JSValue body = JS_GetPropertyStr(ctx, thisVal, "__body");
    JSValue funcs[2];
    JSValue p = JS_NewPromiseCapability(ctx, funcs);
    JSValue r = JS_Call(ctx, funcs[0], JS_UNDEFINED, 1, &body);
    JS_FreeValue(ctx, r);
    JS_FreeValue(ctx, body);
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return p;
}

JSValue jsFetch(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    JSValue funcs[2];
    JSValue promise = JS_NewPromiseCapability(ctx, funcs);
    if (argc < 1) {
        JSValue err = JS_NewString(ctx, "fetch requires a url");
        JSValue r = JS_Call(ctx, funcs[1], JS_UNDEFINED, 1, &err);
        JS_FreeValue(ctx, r); JS_FreeValue(ctx, err);
        JS_FreeValue(ctx, funcs[0]); JS_FreeValue(ctx, funcs[1]);
        return promise;
    }

    const char* url = JS_ToCString(ctx, argv[0]);
    std::string method = "GET";
    std::string headers;
    std::vector<uint8_t> bodyBytes;

    if (argc >= 2 && JS_IsObject(argv[1])) {
        JSValue m = JS_GetPropertyStr(ctx, argv[1], "method");
        if (JS_IsString(m)) {
            const char* ms = JS_ToCString(ctx, m);
            if (ms) { method = ms; JS_FreeCString(ctx, ms); }
        }
        JS_FreeValue(ctx, m);

        JSValue h = JS_GetPropertyStr(ctx, argv[1], "headers");
        if (JS_IsObject(h)) {
            JSPropertyEnum* props = nullptr;
            uint32_t count = 0;
            if (JS_GetOwnPropertyNames(ctx, &props, &count, h, JS_GPN_STRING_MASK | JS_GPN_ENUM_ONLY) == 0) {
                for (uint32_t i = 0; i < count; i++) {
                    const char* k = JS_AtomToCString(ctx, props[i].atom);
                    JSValue v = JS_GetProperty(ctx, h, props[i].atom);
                    const char* vs = JS_ToCString(ctx, v);
                    if (k && vs) { headers += k; headers += ": "; headers += vs; headers += "\n"; }
                    if (k) JS_FreeCString(ctx, k);
                    if (vs) JS_FreeCString(ctx, vs);
                    JS_FreeValue(ctx, v);
                }
                JS_FreePropertyEnum(ctx, props, count);
            }
        }
        JS_FreeValue(ctx, h);

        JSValue b = JS_GetPropertyStr(ctx, argv[1], "body");
        if (JS_IsString(b)) {
            size_t blen = 0;
            const char* bs = JS_ToCStringLen(ctx, &blen, b);
            if (bs) { bodyBytes.assign(bs, bs + blen); JS_FreeCString(ctx, bs); }
        } else if (!JS_IsUndefined(b) && !JS_IsNull(b)) {
            size_t off = 0, blen = 0, bpe = 0;
            JSValue ab = JS_GetTypedArrayBuffer(ctx, b, &off, &blen, &bpe);
            if (!JS_IsException(ab)) {
                size_t abLen = 0;
                uint8_t* p = JS_GetArrayBuffer(ctx, &abLen, ab);
                if (p && off + blen <= abLen) bodyBytes.assign(p + off, p + off + blen);
                JS_FreeValue(ctx, ab);
            } else {
                JS_FreeValue(ctx, JS_GetException(ctx));
                size_t abLen = 0;
                uint8_t* p = JS_GetArrayBuffer(ctx, &abLen, b);
                if (p) bodyBytes.assign(p, p + abLen);
            }
        }
        JS_FreeValue(ctx, b);
    }

    int job = de_http_request(
        method.c_str(), url ? url : "",
        headers.empty() ? nullptr : headers.c_str(),
        bodyBytes.empty() ? nullptr : bodyBytes.data(),
        static_cast<int>(bodyBytes.size()),
        30000);
    if (url) JS_FreeCString(ctx, url);

    if (job <= 0) {
        JSValue err = JS_NewString(ctx, "de_http_request failed");
        JSValue r = JS_Call(ctx, funcs[1], JS_UNDEFINED, 1, &err);
        JS_FreeValue(ctx, r); JS_FreeValue(ctx, err);
        JS_FreeValue(ctx, funcs[0]); JS_FreeValue(ctx, funcs[1]);
        return promise;
    }

    g_fetches[job] = {funcs[0], funcs[1]};
    return promise;
}

// --- WebSocket (de_ws_*) ---------------------------------------------------

int getWsId(JSValueConst thisVal) {
    return static_cast<int>(reinterpret_cast<intptr_t>(JS_GetOpaque(thisVal, g_wsClassId)));
}

JSValue jsWsSend(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    int id = getWsId(thisVal);
    if (id <= 0 || argc < 1) return JS_UNDEFINED;

    if (JS_IsString(argv[0])) {
        size_t len = 0;
        const char* s = JS_ToCStringLen(ctx, &len, argv[0]);
        if (s) {
            de_ws_send(id, s, static_cast<int>(len), 1);
            JS_FreeCString(ctx, s);
        }
        return JS_UNDEFINED;
    }

    size_t off = 0, blen = 0, bpe = 0;
    JSValue ab = JS_GetTypedArrayBuffer(ctx, argv[0], &off, &blen, &bpe);
    if (!JS_IsException(ab)) {
        size_t abLen = 0;
        uint8_t* p = JS_GetArrayBuffer(ctx, &abLen, ab);
        if (p && off + blen <= abLen)
            de_ws_send(id, p + off, static_cast<int>(blen), 0);
        JS_FreeValue(ctx, ab);
        return JS_UNDEFINED;
    }
    JS_FreeValue(ctx, JS_GetException(ctx));

    size_t abLen = 0;
    uint8_t* p = JS_GetArrayBuffer(ctx, &abLen, argv[0]);
    if (p) de_ws_send(id, p, static_cast<int>(abLen), 0);
    return JS_UNDEFINED;
}

JSValue jsWsClose(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    int id = getWsId(thisVal);
    if (id <= 0) return JS_UNDEFINED;
    int32_t code = 1000;
    const char* reason = "";
    if (argc >= 1) JS_ToInt32(ctx, &code, argv[0]);
    if (argc >= 2) reason = JS_ToCString(ctx, argv[1]);
    auto it = g_sockets.find(id);
    if (it != g_sockets.end()) {
        it->second.readyState = 2; // CLOSING
        JS_SetPropertyStr(ctx, it->second.jsObj, "readyState", JS_NewInt32(ctx, 2));
    }
    de_ws_close(id, code, reason ? reason : "");
    if (argc >= 2 && reason) JS_FreeCString(ctx, reason);
    return JS_UNDEFINED;
}

JSValue jsWsAddEventListener(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    if (argc < 2 || !JS_IsFunction(ctx, argv[1])) return JS_UNDEFINED;
    const char* type = JS_ToCString(ctx, argv[0]);
    if (!type) return JS_UNDEFINED;
    JSValue map = JS_GetPropertyStr(ctx, thisVal, "__listeners");
    if (!JS_IsObject(map)) {
        JS_FreeValue(ctx, map);
        map = JS_NewObject(ctx);
        JS_SetPropertyStr(ctx, const_cast<JSValue&>(thisVal), "__listeners", JS_DupValue(ctx, map));
    }
    JSValue arr = JS_GetPropertyStr(ctx, map, type);
    if (!JS_IsArray(arr)) {
        JS_FreeValue(ctx, arr);
        arr = JS_NewArray(ctx);
        JS_SetPropertyStr(ctx, map, type, JS_DupValue(ctx, arr));
    }
    int64_t len = 0;
    JS_GetLength(ctx, arr, &len);
    JS_SetPropertyUint32(ctx, arr, static_cast<uint32_t>(len), JS_DupValue(ctx, argv[1]));
    JS_FreeValue(ctx, arr);
    JS_FreeValue(ctx, map);
    JS_FreeCString(ctx, type);
    return JS_UNDEFINED;
}

JSValue jsWsCtor(JSContext* ctx, JSValueConst newTarget, int argc, JSValueConst* argv) {
    if (argc < 1) return JS_ThrowTypeError(ctx, "WebSocket requires a url");
    const char* url = JS_ToCString(ctx, argv[0]);
    if (!url) return JS_EXCEPTION;

    JSValue proto = JS_GetPropertyStr(ctx, newTarget, "prototype");
    JSValue obj = JS_NewObjectProtoClass(ctx, proto, g_wsClassId);
    JS_FreeValue(ctx, proto);

    int id = de_ws_open(url, nullptr);
    JS_SetPropertyStr(ctx, obj, "url", JS_NewString(ctx, url));
    JS_FreeCString(ctx, url);
    JS_SetPropertyStr(ctx, obj, "binaryType", JS_NewString(ctx, "arraybuffer"));
    JS_SetPropertyStr(ctx, obj, "readyState", JS_NewInt32(ctx, id > 0 ? 0 : 3));
    JS_SetOpaque(obj, reinterpret_cast<void*>(static_cast<intptr_t>(id)));

    if (id > 0) {
        g_sockets[id] = {id, 0, JS_DupValue(ctx, obj)};
    }
    return obj;
}

} // namespace

void NetBindings::install(JSContext* ctx, const std::string& prefsRootDir) {
    g_netAtoms.init(ctx);
    if (!prefsRootDir.empty())
        de_prefs_set_root(prefsRootDir.c_str());

    JSValue global = JS_GetGlobalObject(ctx);

    // 1) localStorage
    JSValue ls = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, ls, "getItem", JS_NewCFunction(ctx, jsLsGetItem, "getItem", 1));
    JS_SetPropertyStr(ctx, ls, "setItem", JS_NewCFunction(ctx, jsLsSetItem, "setItem", 2));
    JS_SetPropertyStr(ctx, ls, "removeItem", JS_NewCFunction(ctx, jsLsRemoveItem, "removeItem", 1));
    JS_SetPropertyStr(ctx, ls, "clear", JS_NewCFunction(ctx, jsLsClear, "clear", 0));
    JS_SetPropertyStr(ctx, global, "localStorage", ls);

    // 2) fetch
    JS_SetPropertyStr(ctx, global, "fetch", JS_NewCFunction(ctx, jsFetch, "fetch", 2));

    // 3) WebSocket
    if (g_wsClassId == 0) {
        JSClassDef def{};
        def.class_name = "WebSocket";
        JS_NewClassID(JS_GetRuntime(ctx), &g_wsClassId);
        JS_NewClass(JS_GetRuntime(ctx), g_wsClassId, &def);
    }
    JSValue wsProto = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, wsProto, "send", JS_NewCFunction(ctx, jsWsSend, "send", 1));
    JS_SetPropertyStr(ctx, wsProto, "close", JS_NewCFunction(ctx, jsWsClose, "close", 2));
    JS_SetPropertyStr(ctx, wsProto, "addEventListener", JS_NewCFunction(ctx, jsWsAddEventListener, "addEventListener", 2));

    JSValue wsCtor = JS_NewCFunction2(ctx, jsWsCtor, "WebSocket", 1, JS_CFUNC_constructor, 0);
    JS_SetConstructor(ctx, wsCtor, wsProto);
    JS_SetPropertyStr(ctx, wsCtor, "CONNECTING", JS_NewInt32(ctx, 0));
    JS_SetPropertyStr(ctx, wsCtor, "OPEN", JS_NewInt32(ctx, 1));
    JS_SetPropertyStr(ctx, wsCtor, "CLOSING", JS_NewInt32(ctx, 2));
    JS_SetPropertyStr(ctx, wsCtor, "CLOSED", JS_NewInt32(ctx, 3));
    JS_SetPropertyStr(ctx, global, "WebSocket", wsCtor);
    JS_FreeValue(ctx, wsProto);

    JS_FreeValue(ctx, global);
}

void NetBindings::pump(JSContext* ctx) {
    DeCompletion items[32];
    int n = de_async_drain(items, 32);
    for (int i = 0; i < n; i++) {
        const auto& c = items[i];

        // A) HTTP fetch tamamlanmasi
        auto fit = g_fetches.find(c.job);
        if (fit != g_fetches.end()) {
            PendingFetch pf = fit->second;
            g_fetches.erase(fit);
            if (c.code == 1) {
                JSValue resp = JS_NewObject(ctx);
                int status = c.a;
                JS_SetPropertyStr(ctx, resp, "status", JS_NewInt32(ctx, status));
                JS_SetPropertyStr(ctx, resp, "ok", JS_NewBool(ctx, status >= 200 && status < 300));

                const uint8_t* raw = static_cast<const uint8_t*>(c.data);
                size_t hdrLen = c.b > 0 ? static_cast<size_t>(c.b) : 0;
                size_t totalLen = c.len > 0 ? static_cast<size_t>(c.len) : 0;
                size_t bodyLen = totalLen > hdrLen ? (totalLen - hdrLen) : 0;
                JSValue ab = JS_NewArrayBufferCopy(ctx, (raw && bodyLen > 0) ? (raw + hdrLen) : reinterpret_cast<const uint8_t*>(""), bodyLen);
                JS_SetPropertyStr(ctx, resp, "__body", ab);
                JS_SetPropertyStr(ctx, resp, "text", JS_NewCFunction(ctx, jsRespText, "text", 0));
                JS_SetPropertyStr(ctx, resp, "json", JS_NewCFunction(ctx, jsRespJson, "json", 0));
                JS_SetPropertyStr(ctx, resp, "arrayBuffer", JS_NewCFunction(ctx, jsRespArrayBuffer, "arrayBuffer", 0));

                JSValue r = JS_Call(ctx, pf.resolve, JS_UNDEFINED, 1, &resp);
                if (JS_IsException(r)) dumpJsErr(ctx);
                JS_FreeValue(ctx, r);
                JS_FreeValue(ctx, resp);
            } else {
                const char* errTxt = c.data ? static_cast<const char*>(c.data) : "Network error";
                JSValue err = JS_NewString(ctx, errTxt);
                JSValue r = JS_Call(ctx, pf.reject, JS_UNDEFINED, 1, &err);
                if (JS_IsException(r)) dumpJsErr(ctx);
                JS_FreeValue(ctx, r);
                JS_FreeValue(ctx, err);
            }
            JS_FreeValue(ctx, pf.resolve);
            JS_FreeValue(ctx, pf.reject);
            if (c.data) de_async_free(c.data);
            continue;
        }

        // B) WebSocket olaylari
        auto wit = g_sockets.find(c.job);
        if (wit != g_sockets.end()) {
            JSValue wsObj = JS_DupValue(ctx, wit->second.jsObj);
            bool dataTransferred = false;
            if (c.code == DE_WS_OPEN) {
                wit->second.readyState = 1;
                JS_SetProperty(ctx, wsObj, g_netAtoms.readyState, JS_NewInt32(ctx, 1));
                JSValue ev = JS_NewObject(ctx);
                JS_SetProperty(ctx, ev, g_netAtoms.type, JS_NewString(ctx, "open"));
                callListener(ctx, wsObj, g_netAtoms.onopen, g_netAtoms.evOpen, ev);
                JS_FreeValue(ctx, ev);
            } else if (c.code == DE_WS_MESSAGE) {
                JSValue ev = JS_NewObject(ctx);
                JS_SetProperty(ctx, ev, g_netAtoms.type, JS_NewString(ctx, "message"));
                size_t len = c.len > 0 ? static_cast<size_t>(c.len) : 0;
                JSValue payload;
                if (c.a == 1) {
                    payload = JS_NewStringLen(ctx, c.data ? static_cast<const char*>(c.data) : "", len);
                } else if (c.data && len > 0) {
                    // Zero-copy: de_async buffer'inin sahipligi dogrudan JS ArrayBuffer'a devredilir (0 memcpy!)
                    payload = JS_NewArrayBuffer(ctx, static_cast<uint8_t*>(c.data), len, 0, wsReallocAsyncBuf, nullptr, false);
                    if (!JS_IsException(payload)) dataTransferred = true;
                } else {
                    payload = JS_NewArrayBufferCopy(ctx, reinterpret_cast<const uint8_t*>(""), 0);
                }
                JS_SetProperty(ctx, ev, g_netAtoms.data, payload);
                callListener(ctx, wsObj, g_netAtoms.onmessage, g_netAtoms.evMessage, ev);
                JS_FreeValue(ctx, ev);
            } else if (c.code == DE_WS_CLOSE || c.code < 0) {
                // JS callback'i (onclose/onerror) yeni WebSocket acip g_sockets'i rehash edebilir:
                // iterator'i callback'ten ONCE sil, ownedObj'u guvenle elinde tut.
                JSValue ownedObj = wit->second.jsObj;
                g_sockets.erase(wit);

                JS_SetProperty(ctx, wsObj, g_netAtoms.readyState, JS_NewInt32(ctx, 3));
                if (c.code < 0) {
                    JSValue ev = JS_NewObject(ctx);
                    JS_SetProperty(ctx, ev, g_netAtoms.type, JS_NewString(ctx, "error"));
                    JS_SetProperty(ctx, ev, g_netAtoms.message, JS_NewString(ctx, c.data ? static_cast<const char*>(c.data) : "WebSocket error"));
                    callListener(ctx, wsObj, g_netAtoms.onerror, g_netAtoms.evError, ev);
                    JS_FreeValue(ctx, ev);
                }
                JSValue cev = JS_NewObject(ctx);
                JS_SetProperty(ctx, cev, g_netAtoms.type, JS_NewString(ctx, "close"));
                JS_SetProperty(ctx, cev, g_netAtoms.code, JS_NewInt32(ctx, c.code == DE_WS_CLOSE ? c.a : 1006));
                JS_SetProperty(ctx, cev, g_netAtoms.reason, JS_NewString(ctx, c.data ? static_cast<const char*>(c.data) : ""));
                callListener(ctx, wsObj, g_netAtoms.onclose, g_netAtoms.evClose, cev);
                JS_FreeValue(ctx, cev);

                JS_FreeValue(ctx, ownedObj);
                de_ws_free(c.job);
            }
            JS_FreeValue(ctx, wsObj);
            if (c.data && !dataTransferred) de_async_free(c.data);
            continue;
        }

        if (c.data) de_async_free(c.data);
    }
}

void NetBindings::shutdown(JSContext* ctx) {
    for (auto& kv : g_fetches) {
        de_http_cancel(kv.first);
        if (ctx) {
            JS_FreeValue(ctx, kv.second.resolve);
            JS_FreeValue(ctx, kv.second.reject);
        }
    }
    g_fetches.clear();

    for (auto& kv : g_sockets) {
        de_ws_close(kv.first, 1001, "shutdown");
        de_ws_free(kv.first);
        if (ctx) JS_FreeValue(ctx, kv.second.jsObj);
    }
    g_sockets.clear();
    g_netAtoms.free();
}

} // namespace dc
