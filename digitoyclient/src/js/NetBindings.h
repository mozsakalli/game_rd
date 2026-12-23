#pragma once

#include <string>

struct JSContext;

namespace dc {

// Standart Web Storage + Network API'leri (cross-platform: WinHTTP / NSURLSession / Android JNI):
// - localStorage (getItem, setItem, removeItem, clear) -> de_prefs_*
// - fetch(url, init) -> Promise<Response> (ok, status, text(), json(), arrayBuffer()) -> de_http_request
// - new WebSocket(url) -> binary ArrayBuffer/Uint8Array + text -> de_ws_*
class NetBindings {
public:
    static void install(JSContext* ctx, const std::string& prefsRootDir);
    static void pump(JSContext* ctx);
    static void shutdown(JSContext* ctx);
};

} // namespace dc
