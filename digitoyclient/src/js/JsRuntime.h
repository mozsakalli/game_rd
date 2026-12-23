#pragma once

#include <cstdint>
#include <string>
#include <vector>

struct JSRuntime;
struct JSContext;

namespace dc {

// QuickJS-ng tabanli nihai JS runtime: ES2023, TypedArrays/ArrayBuffer, Promise,
// console.log/warn/error, performance.now(), setTimeout/clearTimeout, requestAnimationFrame.
class JsRuntime {
public:
    JsRuntime();
    ~JsRuntime();

    JsRuntime(const JsRuntime&) = delete;
    JsRuntime& operator=(const JsRuntime&) = delete;

    bool init();
    void shutdown();

    bool evalScript(const std::string& code, const std::string& filename);
    bool evalFile(const std::string& filepath);
    bool evalModuleFile(const std::string& filepath);
    void drainJobs();

    // Her frame cagrilir: due timer'lar + requestAnimationFrame callback'leri + microtask'lar.
    void tick(double nowMs);

    JSContext* ctx() const { return _ctx; }

private:
    struct Timer {
        int id;
        double fireAtMs;
        double intervalMs;
        bool cancelled;
        uint64_t fnTag;
        // JSValue saklamak icin raw bytes (header'a quickjs.h sizdirmamak icin)
        uint64_t fnBits;
    };

    JSRuntime* _rt = nullptr;
    JSContext* _ctx = nullptr;
    int _nextTimerId = 1;
    double _nowMs = 0.0;
};

} // namespace dc
