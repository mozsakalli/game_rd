#include "JsRuntime.h"
#include "pak/PakArchive.h"

#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <vector>

#include "quickjs.h"

namespace fs = std::filesystem;

namespace dc {

namespace {

struct JsTimerEntry {
    int id = 0;
    double fireAtMs = 0.0;
    double intervalMs = 0.0;
    bool cancelled = false;
    JSValue fn = JS_UNDEFINED;
};

struct JsRafEntry {
    int id = 0;
    bool cancelled = false;
    JSValue fn = JS_UNDEFINED;
};

struct RuntimeState {
    double nowMs = 0.0;
    int nextId = 1;
    std::vector<JsTimerEntry> timers;
    std::vector<JsRafEntry> rafs;
};

RuntimeState* getState(JSContext* ctx) {
    return static_cast<RuntimeState*>(JS_GetContextOpaque(ctx));
}

void dumpException(JSContext* ctx) {
    JSValue exc = JS_GetException(ctx);
    const char* msg = JS_ToCString(ctx, exc);
    std::fprintf(stderr, "[js:error] %s\n", msg ? msg : "<unknown>");
    if (msg) JS_FreeCString(ctx, msg);

    if (JS_IsError(exc)) {
        JSValue stack = JS_GetPropertyStr(ctx, exc, "stack");
        if (!JS_IsUndefined(stack)) {
            const char* st = JS_ToCString(ctx, stack);
            if (st) {
                std::fprintf(stderr, "%s\n", st);
                JS_FreeCString(ctx, st);
            }
        }
        JS_FreeValue(ctx, stack);
    }
    JS_FreeValue(ctx, exc);
}

JSValue jsConsolePrint(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv, int magic) {
    const char* tag = magic == 2 ? "[js:error] " : (magic == 1 ? "[js:warn] " : "[js] ");
    FILE* out = magic == 2 ? stderr : stdout;
    std::fputs(tag, out);
    for (int i = 0; i < argc; i++) {
        if (i > 0) std::fputc(' ', out);
        const char* s = JS_ToCString(ctx, argv[i]);
        std::fputs(s ? s : "<unprintable>", out);
        if (s) JS_FreeCString(ctx, s);
    }
    std::fputc('\n', out);
    std::fflush(out);
    return JS_UNDEFINED;
}

JSValue jsPerformanceNow(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    auto* st = getState(ctx);
    return JS_NewFloat64(ctx, st ? st->nowMs : 0.0);
}

JSValue jsSetTimer(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv, int isInterval) {
    auto* st = getState(ctx);
    if (!st || argc < 1 || !JS_IsFunction(ctx, argv[0]))
        return JS_NewInt32(ctx, 0);
    double delay = 0.0;
    if (argc >= 2)
        JS_ToFloat64(ctx, &delay, argv[1]);
    if (delay < 0.0) delay = 0.0;

    int id = st->nextId++;
    JsTimerEntry e;
    e.id = id;
    e.fireAtMs = st->nowMs + delay;
    e.intervalMs = isInterval ? (delay > 0.0 ? delay : 1.0) : 0.0;
    e.fn = JS_DupValue(ctx, argv[0]);
    st->timers.push_back(e);
    return JS_NewInt32(ctx, id);
}

JSValue jsClearTimer(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = getState(ctx);
    if (!st || argc < 1) return JS_UNDEFINED;
    int32_t id = 0;
    JS_ToInt32(ctx, &id, argv[0]);
    for (auto& t : st->timers) {
        if (t.id == id) {
            t.cancelled = true;
            break;
        }
    }
    return JS_UNDEFINED;
}

JSValue jsRequestAnimationFrame(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = getState(ctx);
    if (!st || argc < 1 || !JS_IsFunction(ctx, argv[0]))
        return JS_NewInt32(ctx, 0);
    int id = st->nextId++;
    JsRafEntry r;
    r.id = id;
    r.fn = JS_DupValue(ctx, argv[0]);
    st->rafs.push_back(r);
    return JS_NewInt32(ctx, id);
}

JSValue jsCancelAnimationFrame(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    auto* st = getState(ctx);
    if (!st || argc < 1) return JS_UNDEFINED;
    int32_t id = 0;
    JS_ToInt32(ctx, &id, argv[0]);
    for (auto& r : st->rafs) {
        if (r.id == id) {
            r.cancelled = true;
            break;
        }
    }
    return JS_UNDEFINED;
}

char* jsModuleNormalize(JSContext* ctx, const char* baseName, const char* name, void*) {
    std::string s;
    if (name[0] == '/') {
        // Sanal kok yolu: import("/offer/index.js") -> AssetVfs "offer/index.js"
        s = dc::PakArchive::normalizePath(name);
    } else if (name[0] == '.' && baseName && baseName[0]) {
        fs::path p = (fs::path(baseName).parent_path() / name).lexically_normal();
        s = p.string();
    } else {
        fs::path p = fs::path(name).lexically_normal();
        s = p.string();
    }
    for (char& c : s) if (c == '\\') c = '/';
    char* out = static_cast<char*>(js_malloc(ctx, s.size() + 1));
    if (out) std::memcpy(out, s.c_str(), s.size() + 1);
    return out;
}

JSModuleDef* jsModuleLoader(JSContext* ctx, const char* moduleName, void*) {
    std::string code = dc::AssetVfs::instance().readText(moduleName);
    if (code.empty() && !dc::AssetVfs::instance().exists(moduleName)) {
        JS_ThrowReferenceError(ctx, "Could not load ES module '%s'", moduleName);
        return nullptr;
    }
    JSValue func = JS_Eval(ctx, code.c_str(), code.size(), moduleName, JS_EVAL_TYPE_MODULE | JS_EVAL_FLAG_COMPILE_ONLY);
    if (JS_IsException(func)) return nullptr;
    auto* m = static_cast<JSModuleDef*>(JS_VALUE_GET_PTR(func));
    JS_FreeValue(ctx, func);
    return m;
}

} // namespace

JsRuntime::JsRuntime() = default;
JsRuntime::~JsRuntime() { shutdown(); }

bool JsRuntime::init() {
    if (_rt) return true;
    _rt = JS_NewRuntime();
    if (!_rt) return false;
    JS_SetModuleLoaderFunc(_rt, jsModuleNormalize, jsModuleLoader, nullptr);
    _ctx = JS_NewContext(_rt);
    if (!_ctx) {
        JS_FreeRuntime(_rt);
        _rt = nullptr;
        return false;
    }

    auto* st = new RuntimeState();
    JS_SetContextOpaque(_ctx, st);

    JSValue global = JS_GetGlobalObject(_ctx);

    // window / self / globalThis paritesi + native isaretcisi (fit.js cift olcekleme yapmaz)
    JS_SetPropertyStr(_ctx, global, "window", JS_DupValue(_ctx, global));
    JS_SetPropertyStr(_ctx, global, "self", JS_DupValue(_ctx, global));
    JS_SetPropertyStr(_ctx, global, "__digitoyNative", JS_NewBool(_ctx, 1));

    // console.log / warn / error
    JSValue console = JS_NewObject(_ctx);
    JS_SetPropertyStr(_ctx, console, "log", JS_NewCFunctionMagic(_ctx, jsConsolePrint, "log", 1, JS_CFUNC_generic_magic, 0));
    JS_SetPropertyStr(_ctx, console, "warn", JS_NewCFunctionMagic(_ctx, jsConsolePrint, "warn", 1, JS_CFUNC_generic_magic, 1));
    JS_SetPropertyStr(_ctx, console, "error", JS_NewCFunctionMagic(_ctx, jsConsolePrint, "error", 1, JS_CFUNC_generic_magic, 2));
    JS_SetPropertyStr(_ctx, global, "console", console);

    // performance.now()
    JSValue perf = JS_NewObject(_ctx);
    JS_SetPropertyStr(_ctx, perf, "now", JS_NewCFunction(_ctx, jsPerformanceNow, "now", 0));
    JS_SetPropertyStr(_ctx, global, "performance", perf);

    // Timers + requestAnimationFrame
    JS_SetPropertyStr(_ctx, global, "setTimeout", JS_NewCFunctionMagic(_ctx, jsSetTimer, "setTimeout", 2, JS_CFUNC_generic_magic, 0));
    JS_SetPropertyStr(_ctx, global, "setInterval", JS_NewCFunctionMagic(_ctx, jsSetTimer, "setInterval", 2, JS_CFUNC_generic_magic, 1));
    JS_SetPropertyStr(_ctx, global, "clearTimeout", JS_NewCFunction(_ctx, jsClearTimer, "clearTimeout", 1));
    JS_SetPropertyStr(_ctx, global, "clearInterval", JS_NewCFunction(_ctx, jsClearTimer, "clearInterval", 1));
    JS_SetPropertyStr(_ctx, global, "requestAnimationFrame", JS_NewCFunction(_ctx, jsRequestAnimationFrame, "requestAnimationFrame", 1));
    JS_SetPropertyStr(_ctx, global, "cancelAnimationFrame", JS_NewCFunction(_ctx, jsCancelAnimationFrame, "cancelAnimationFrame", 1));

    JS_FreeValue(_ctx, global);
    return true;
}

void JsRuntime::shutdown() {
    if (_ctx) {
        auto* st = getState(_ctx);
        if (st) {
            for (auto& t : st->timers) JS_FreeValue(_ctx, t.fn);
            for (auto& r : st->rafs) JS_FreeValue(_ctx, r.fn);
            delete st;
            JS_SetContextOpaque(_ctx, nullptr);
        }
        JS_FreeContext(_ctx);
        _ctx = nullptr;
    }
    if (_rt) {
        JS_FreeRuntime(_rt);
        _rt = nullptr;
    }
}

bool JsRuntime::evalScript(const std::string& code, const std::string& filename) {
    if (!_ctx) return false;
    JSValue v = JS_Eval(_ctx, code.c_str(), code.size(), filename.c_str(), JS_EVAL_TYPE_GLOBAL);
    bool ok = !JS_IsException(v);
    if (!ok) dumpException(_ctx);
    JS_FreeValue(_ctx, v);
    drainJobs();
    return ok;
}

bool JsRuntime::evalFile(const std::string& filepath) {
    if (!AssetVfs::instance().exists(filepath)) {
        std::fprintf(stderr, "[js:error] Cannot open file: %s\n", filepath.c_str());
        return false;
    }
    return evalScript(AssetVfs::instance().readText(filepath), filepath);
}

bool JsRuntime::evalModuleFile(const std::string& filepath) {
    if (!_ctx) return false;
    if (!AssetVfs::instance().exists(filepath)) {
        std::fprintf(stderr, "[js:error] Cannot open module: %s\n", filepath.c_str());
        return false;
    }
    std::string code = AssetVfs::instance().readText(filepath);
    JSValue v = JS_Eval(_ctx, code.c_str(), code.size(), filepath.c_str(), JS_EVAL_TYPE_MODULE);
    bool ok = !JS_IsException(v);
    if (!ok) {
        dumpException(_ctx);
    } else {
        drainJobs();
        if (JS_PromiseState(_ctx, v) == JS_PROMISE_REJECTED) {
            JSValue reason = JS_PromiseResult(_ctx, v);
            const char* msg = JS_ToCString(_ctx, reason);
            std::fprintf(stderr, "[js:module:error] %s\n", msg ? msg : "<rejected>");
            if (msg) JS_FreeCString(_ctx, msg);
            if (JS_IsError(reason)) {
                JSValue st = JS_GetPropertyStr(_ctx, reason, "stack");
                const char* ss2 = JS_ToCString(_ctx, st);
                if (ss2) { std::fprintf(stderr, "%s\n", ss2); JS_FreeCString(_ctx, ss2); }
                JS_FreeValue(_ctx, st);
            }
            JS_FreeValue(_ctx, reason);
            ok = false;
        }
    }
    JS_FreeValue(_ctx, v);
    return ok;
}

void JsRuntime::tick(double nowMs) {
    if (!_ctx) return;
    auto* st = getState(_ctx);
    if (!st) return;
    st->nowMs = nowMs;

    // 1) Due timer'lari once topla, sonra calistir (callback ici setTimeout/clearInterval container bozmaz, 0ms sonsuz dongu olmaz)
    std::vector<JSValue> dueFns;
    for (size_t i = 0; i < st->timers.size(); ) {
        if (st->timers[i].cancelled) {
            JS_FreeValue(_ctx, st->timers[i].fn);
            st->timers.erase(st->timers.begin() + static_cast<ptrdiff_t>(i));
            continue;
        }
        if (st->timers[i].fireAtMs <= nowMs) {
            dueFns.push_back(JS_DupValue(_ctx, st->timers[i].fn));
            if (st->timers[i].intervalMs > 0.0) {
                st->timers[i].fireAtMs = nowMs + st->timers[i].intervalMs;
                i++;
            } else {
                JS_FreeValue(_ctx, st->timers[i].fn);
                st->timers.erase(st->timers.begin() + static_cast<ptrdiff_t>(i));
            }
            continue;
        }
        i++;
    }
    for (JSValue fn : dueFns) {
        JSValue res = JS_Call(_ctx, fn, JS_UNDEFINED, 0, nullptr);
        if (JS_IsException(res)) dumpException(_ctx);
        JS_FreeValue(_ctx, res);
        JS_FreeValue(_ctx, fn);
        drainJobs();
    }

    // 2) requestAnimationFrame kuyrugu (bu karede eklenenler bir sonraki kareye kalir)
    if (!st->rafs.empty()) {
        std::vector<JsRafEntry> batch;
        batch.swap(st->rafs);
        JSValue ts = JS_NewFloat64(_ctx, nowMs);
        for (auto& r : batch) {
            if (!r.cancelled) {
                JSValue res = JS_Call(_ctx, r.fn, JS_UNDEFINED, 1, &ts);
                if (JS_IsException(res)) dumpException(_ctx);
                JS_FreeValue(_ctx, res);
                drainJobs();
            }
            JS_FreeValue(_ctx, r.fn);
        }
        JS_FreeValue(_ctx, ts);
    }
}

void JsRuntime::drainJobs() {
    JSContext* jctx = nullptr;
    while (true) {
        int err = JS_ExecutePendingJob(_rt, &jctx);
        if (err <= 0) {
            if (err < 0) dumpException(jctx);
            break;
        }
    }
}

} // namespace dc
