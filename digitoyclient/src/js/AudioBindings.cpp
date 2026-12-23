#include "js/AudioBindings.h"
#include "pak/PakArchive.h"
#include "platform/de_music.h"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <unordered_map>
#include <vector>

#include "quickjs.h"

namespace fs = std::filesystem;

namespace dc {

namespace {

struct AudioListener {
    std::string type;
    JSValue fn;
};

struct AudioInstance {
    int handle = -1;
    std::string src;
    float volume = 1.0f;
    bool muted = false;
    bool loop = false;
    bool wantPlay = false;
    double pendingSeek = -1.0;
    int lastState = -2; // -2 = hic acilmadi
    JSValue jsSelf = JS_UNDEFINED; // non-owning / weak ref (finalize'da temizlenir)
    std::vector<AudioListener> listeners;
};

struct AudioState {
    JSClassID audioClassId = 0;
    std::string baseDir;
    std::vector<AudioInstance*> active;
};

std::unordered_map<JSContext*, AudioState> g_audioStates;

AudioState* stateOf(JSContext* ctx) {
    auto it = g_audioStates.find(ctx);
    return it != g_audioStates.end() ? &it->second : nullptr;
}

AudioInstance* unwrapAudio(JSContext* ctx, JSValueConst val) {
    auto* st = stateOf(ctx);
    if (!st) return nullptr;
    return static_cast<AudioInstance*>(JS_GetOpaque2(ctx, val, st->audioClassId));
}

void dumpErr(JSContext* ctx) {
    JSValue ex = JS_GetException(ctx);
    const char* s = JS_ToCString(ctx, ex);
    std::fprintf(stderr, "[audio:js] %s\n", s ? s : "(exception)");
    if (s) JS_FreeCString(ctx, s);
    JS_FreeValue(ctx, ex);
}

void fireEvent(JSContext* ctx, AudioInstance* a, const char* type) {
    if (!a || JS_IsUndefined(a->jsSelf)) return;
    JSValue ev = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, ev, "type", JS_NewString(ctx, type));

    // 1) on<type> ozelligi
    std::string onName = std::string("on") + type;
    JSValue onFn = JS_GetPropertyStr(ctx, a->jsSelf, onName.c_str());
    if (JS_IsFunction(ctx, onFn)) {
        JSValue r = JS_Call(ctx, onFn, a->jsSelf, 1, &ev);
        if (JS_IsException(r)) dumpErr(ctx);
        JS_FreeValue(ctx, r);
    }
    JS_FreeValue(ctx, onFn);

    // 2) addEventListener dinleyicileri
    std::vector<JSValue> cbs;
    for (const auto& l : a->listeners)
        if (l.type == type) cbs.push_back(JS_DupValue(ctx, l.fn));
    for (JSValue cb : cbs) {
        JSValue r = JS_Call(ctx, cb, a->jsSelf, 1, &ev);
        if (JS_IsException(r)) dumpErr(ctx);
        JS_FreeValue(ctx, r);
        JS_FreeValue(ctx, cb);
    }
    JS_FreeValue(ctx, ev);
}

void closeHandle(AudioInstance* a) {
    if (a && a->handle >= 0) {
        de_music_close(a->handle);
        a->handle = -1;
    }
    if (a) {
        a->lastState = -2;
        a->wantPlay = false;
    }
}

bool openSrc(JSContext* ctx, AudioInstance* a, const std::string& rawSrc) {
    closeHandle(a);
    a->src = rawSrc;
    if (rawSrc.empty()) return false;

    std::string target = rawSrc;
    bool isHttp = (rawSrc.rfind("http://", 0) == 0 || rawSrc.rfind("https://", 0) == 0);
    if (!isHttp) {
        auto* st = stateOf(ctx);
        if (st && !st->baseDir.empty() && fs::path(rawSrc).is_relative()) {
            target = (fs::path(st->baseDir) / rawSrc).lexically_normal().string();
        }
    }

    a->handle = de_music_open(target.c_str(), 0, 0);
    if (a->handle >= 0) {
        de_music_set_volume(a->handle, a->muted ? 0.0f : a->volume);
        de_music_set_loop(a->handle, a->loop ? 1 : 0);
        a->lastState = 0;
        return true;
    }
    a->lastState = -1;
    return false;
}

void audioFinalizer(JSRuntime* rt, JSValue val) {
    for (auto& kv : g_audioStates) {
        auto* a = static_cast<AudioInstance*>(JS_GetOpaque(val, kv.second.audioClassId));
        if (a) {
            closeHandle(a);
            for (auto& l : a->listeners) JS_FreeValueRT(rt, l.fn);
            a->listeners.clear();
            auto& vec = kv.second.active;
            vec.erase(std::remove(vec.begin(), vec.end(), a), vec.end());
            delete a;
            return;
        }
    }
}

JSValue jsAudioPlay(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (a) {
        if (a->handle < 0 && !a->src.empty()) openSrc(ctx, a, a->src);
        a->wantPlay = true;
        if (a->handle >= 0) {
            de_music_play(a->handle);
            fireEvent(ctx, a, "play");
        }
    }
    // Standart HTMLAudioElement.play() Promise dondurur
    JSValue resolving[2];
    JSValue prom = JS_NewPromiseCapability(ctx, resolving);
    if (!JS_IsException(prom)) {
        JSValue r = JS_Call(ctx, resolving[0], JS_UNDEFINED, 0, nullptr);
        JS_FreeValue(ctx, r);
        JS_FreeValue(ctx, resolving[0]);
        JS_FreeValue(ctx, resolving[1]);
    }
    return prom;
}

JSValue jsAudioPause(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (a) {
        a->wantPlay = false;
        if (a->handle >= 0) {
            de_music_pause(a->handle);
            fireEvent(ctx, a, "pause");
        }
    }
    return JS_UNDEFINED;
}

JSValue jsAudioLoad(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (a && !a->src.empty()) openSrc(ctx, a, a->src);
    return JS_UNDEFINED;
}

JSValue jsAudioAddEventListener(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || argc < 2 || !JS_IsFunction(ctx, argv[1])) return JS_UNDEFINED;
    const char* t = JS_ToCString(ctx, argv[0]);
    if (!t) return JS_UNDEFINED;
    a->listeners.push_back({t, JS_DupValue(ctx, argv[1])});
    JS_FreeCString(ctx, t);
    return JS_UNDEFINED;
}

JSValue jsAudioRemoveEventListener(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || argc < 2) return JS_UNDEFINED;
    const char* t = JS_ToCString(ctx, argv[0]);
    if (!t) return JS_UNDEFINED;
    for (auto it = a->listeners.begin(); it != a->listeners.end(); ) {
        if (it->type == t && JS_VALUE_GET_PTR(it->fn) == JS_VALUE_GET_PTR(argv[1])) {
            JS_FreeValue(ctx, it->fn);
            it = a->listeners.erase(it);
        } else ++it;
    }
    JS_FreeCString(ctx, t);
    return JS_UNDEFINED;
}

JSValue jsAudioGetSrc(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    return JS_NewString(ctx, a ? a->src.c_str() : "");
}
JSValue jsAudioSetSrc(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || argc < 1) return JS_UNDEFINED;
    const char* s = JS_ToCString(ctx, argv[0]);
    if (s) {
        openSrc(ctx, a, s);
        JS_FreeCString(ctx, s);
    }
    return JS_UNDEFINED;
}

JSValue jsAudioGetVolume(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    return JS_NewFloat64(ctx, a ? a->volume : 1.0);
}
JSValue jsAudioSetVolume(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    double v = 1.0;
    if (a && argc >= 1 && JS_ToFloat64(ctx, &v, argv[0]) == 0) {
        a->volume = static_cast<float>(std::clamp(v, 0.0, 1.0));
        if (a->handle >= 0) de_music_set_volume(a->handle, a->muted ? 0.0f : a->volume);
    }
    return JS_UNDEFINED;
}

JSValue jsAudioGetMuted(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    return JS_NewBool(ctx, a && a->muted);
}
JSValue jsAudioSetMuted(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (a && argc >= 1) {
        a->muted = JS_ToBool(ctx, argv[0]) != 0;
        if (a->handle >= 0) de_music_set_volume(a->handle, a->muted ? 0.0f : a->volume);
    }
    return JS_UNDEFINED;
}

JSValue jsAudioGetLoop(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    return JS_NewBool(ctx, a && a->loop);
}
JSValue jsAudioSetLoop(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (a && argc >= 1) {
        a->loop = JS_ToBool(ctx, argv[0]) != 0;
        if (a->handle >= 0) de_music_set_loop(a->handle, a->loop ? 1 : 0);
    }
    return JS_UNDEFINED;
}

JSValue jsAudioGetCurrentTime(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a) return JS_NewFloat64(ctx, 0.0);
    if (a->pendingSeek >= 0.0) return JS_NewFloat64(ctx, a->pendingSeek);
    if (a->handle < 0) return JS_NewFloat64(ctx, 0.0);
    return JS_NewFloat64(ctx, de_music_position(a->handle));
}
JSValue jsAudioSetCurrentTime(JSContext* ctx, JSValueConst thisVal, int argc, JSValueConst* argv) {
    auto* a = unwrapAudio(ctx, thisVal);
    double sec = 0.0;
    if (a && argc >= 1 && JS_ToFloat64(ctx, &sec, argv[0]) == 0) {
        if (sec < 0.0) sec = 0.0;
        if (a->handle >= 0 && de_music_state(a->handle) >= 1) {
            de_music_seek(a->handle, sec);
            a->pendingSeek = -1.0;
        } else {
            // Hala aciliyorsa (canli radyo katilimi) hazir olunca aninda sar
            a->pendingSeek = sec;
        }
    }
    return JS_UNDEFINED;
}

JSValue jsAudioGetDuration(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || a->handle < 0) return JS_NewFloat64(ctx, NAN);
    double d = de_music_duration(a->handle);
    return JS_NewFloat64(ctx, d < 0.0 ? INFINITY : d);
}

JSValue jsAudioGetPaused(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || a->handle < 0) return JS_NewBool(ctx, true);
    return JS_NewBool(ctx, de_music_state(a->handle) != 2);
}

JSValue jsAudioGetEnded(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    return JS_NewBool(ctx, a && a->handle >= 0 && de_music_state(a->handle) == 3);
}

JSValue jsAudioGetReadyState(JSContext* ctx, JSValueConst thisVal, int, JSValueConst*) {
    auto* a = unwrapAudio(ctx, thisVal);
    if (!a || a->handle < 0) return JS_NewInt32(ctx, 0);
    int s = de_music_state(a->handle);
    return JS_NewInt32(ctx, (s >= 1) ? 4 : 0); // HAVE_ENOUGH_DATA = 4
}

JSValue jsAudioCtor(JSContext* ctx, JSValueConst newTarget, int argc, JSValueConst* argv) {
    auto* st = stateOf(ctx);
    if (!st) return JS_EXCEPTION;
    JSValue proto = JS_GetPropertyStr(ctx, newTarget, "prototype");
    JSValue obj = JS_NewObjectProtoClass(ctx, proto, st->audioClassId);
    JS_FreeValue(ctx, proto);
    if (JS_IsException(obj)) return obj;

    auto* a = new AudioInstance();
    a->jsSelf = obj;
    JS_SetOpaque(obj, a);
    st->active.push_back(a);

    if (argc >= 1 && !JS_IsUndefined(argv[0]) && !JS_IsNull(argv[0])) {
        const char* s = JS_ToCString(ctx, argv[0]);
        if (s) {
            openSrc(ctx, a, s);
            JS_FreeCString(ctx, s);
        }
    }
    return obj;
}

void defineProp(JSContext* ctx, JSValue proto, const char* name, JSCFunction* getter, JSCFunction* setter) {
    JSAtom atom = JS_NewAtom(ctx, name);
    JSValue g = getter ? JS_NewCFunction(ctx, getter, name, 0) : JS_UNDEFINED;
    JSValue s = setter ? JS_NewCFunction(ctx, setter, name, 1) : JS_UNDEFINED;
    JS_DefinePropertyGetSet(ctx, proto, atom, g, s, JS_PROP_CONFIGURABLE | JS_PROP_ENUMERABLE);
    JS_FreeAtom(ctx, atom);
}

} // namespace

void AudioBindings::install(JSContext* ctx, const std::string& baseDir) {
    auto& st = g_audioStates[ctx];
    st.baseDir = baseDir;
    if (st.audioClassId == 0) {
        JSClassDef def{};
        def.class_name = "Audio";
        def.finalizer = audioFinalizer;
        JS_NewClassID(JS_GetRuntime(ctx), &st.audioClassId);
        JS_NewClass(JS_GetRuntime(ctx), st.audioClassId, &def);
    }

    JSValue proto = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, proto, "play", JS_NewCFunction(ctx, jsAudioPlay, "play", 0));
    JS_SetPropertyStr(ctx, proto, "pause", JS_NewCFunction(ctx, jsAudioPause, "pause", 0));
    JS_SetPropertyStr(ctx, proto, "load", JS_NewCFunction(ctx, jsAudioLoad, "load", 0));
    JS_SetPropertyStr(ctx, proto, "addEventListener", JS_NewCFunction(ctx, jsAudioAddEventListener, "addEventListener", 2));
    JS_SetPropertyStr(ctx, proto, "removeEventListener", JS_NewCFunction(ctx, jsAudioRemoveEventListener, "removeEventListener", 2));
    JS_SetPropertyStr(ctx, proto, "oncanplay", JS_NULL);
    JS_SetPropertyStr(ctx, proto, "onended", JS_NULL);
    JS_SetPropertyStr(ctx, proto, "onerror", JS_NULL);
    JS_SetPropertyStr(ctx, proto, "onplay", JS_NULL);
    JS_SetPropertyStr(ctx, proto, "onpause", JS_NULL);

    defineProp(ctx, proto, "src", jsAudioGetSrc, jsAudioSetSrc);
    defineProp(ctx, proto, "volume", jsAudioGetVolume, jsAudioSetVolume);
    defineProp(ctx, proto, "muted", jsAudioGetMuted, jsAudioSetMuted);
    defineProp(ctx, proto, "loop", jsAudioGetLoop, jsAudioSetLoop);
    defineProp(ctx, proto, "currentTime", jsAudioGetCurrentTime, jsAudioSetCurrentTime);
    defineProp(ctx, proto, "duration", jsAudioGetDuration, nullptr);
    defineProp(ctx, proto, "paused", jsAudioGetPaused, nullptr);
    defineProp(ctx, proto, "ended", jsAudioGetEnded, nullptr);
    defineProp(ctx, proto, "readyState", jsAudioGetReadyState, nullptr);

    JSValue ctor = JS_NewCFunction2(ctx, jsAudioCtor, "Audio", 1, JS_CFUNC_constructor, 0);
    JS_SetConstructor(ctx, ctor, proto);
    JS_SetClassProto(ctx, st.audioClassId, proto);

    JSValue g = JS_GetGlobalObject(ctx);
    JS_SetPropertyStr(ctx, g, "Audio", ctor);
    JS_FreeValue(ctx, g);
}

void AudioBindings::setBaseDir(JSContext* ctx, const std::string& baseDir) {
    if (auto* st = stateOf(ctx)) st->baseDir = baseDir;
}

void AudioBindings::pump(JSContext* ctx) {
    auto* st = stateOf(ctx);
    if (!st || st->active.empty()) return;

    // Kopya uzerinden don; callback icinde GC baska Audio'yu silebilecegi icin her adimda canlilik kontrolu yap.
    std::vector<AudioInstance*> snap = st->active;
    for (AudioInstance* a : snap) {
        if (!a) continue;
        if (std::find(st->active.begin(), st->active.end(), a) == st->active.end()) continue;
        if (a->handle < 0 || JS_IsUndefined(a->jsSelf)) continue;
        int cur = de_music_state(a->handle);
        if (cur == a->lastState) continue;
        int prev = a->lastState;
        a->lastState = cur;

        JSValue guardSelf = JS_DupValue(ctx, a->jsSelf);
        if (prev == 0 && (cur == 1 || cur == 2)) {
            if (a->pendingSeek >= 0.0) {
                de_music_seek(a->handle, a->pendingSeek);
                a->pendingSeek = -1.0;
            }
            if (a->wantPlay && cur == 1)
                de_music_play(a->handle);
            fireEvent(ctx, a, "canplay");
        } else if (cur == 3) {
            a->wantPlay = false;
            fireEvent(ctx, a, "ended");
        } else if (cur == -1) {
            a->wantPlay = false;
            fireEvent(ctx, a, "error");
        }
        JS_FreeValue(ctx, guardSelf);
    }
}

void AudioBindings::shutdown(JSContext* ctx) {
    auto it = g_audioStates.find(ctx);
    if (it == g_audioStates.end()) return;
    for (AudioInstance* a : it->second.active) {
        closeHandle(a);
        for (auto& l : a->listeners) JS_FreeValue(ctx, l.fn);
        a->listeners.clear();
        a->jsSelf = JS_UNDEFINED;
    }
    it->second.active.clear();
    g_audioStates.erase(it);
}

} // namespace dc
