#pragma once

#include <string>

struct JSContext;

namespace dc {

// Standart HTMLAudioElement / new Audio(src) JS baglamasi (de_music_* OS donanim calicisi uzerinde).
// Destek: src, play(), pause(), load(), volume, muted, loop, currentTime, duration, paused, ended,
//         readyState, oncanplay, onended, onerror, onplay, onpause, addEventListener/removeEventListener.
class AudioBindings {
public:
    static void install(JSContext* ctx, const std::string& baseDir);
    static void setBaseDir(JSContext* ctx, const std::string& baseDir);
    static void pump(JSContext* ctx);
    static void shutdown(JSContext* ctx);
};

} // namespace dc
