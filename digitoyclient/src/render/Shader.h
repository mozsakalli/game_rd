#pragma once

#include <cstdint>
#include <string>
#include <unordered_map>

#include "sokol_gfx.h"

namespace dc {

enum class ShaderBackend : uint8_t {
    GlCore410 = 0,
    Gles300 = 1,
    MetalMsl = 2,
};

enum class BlendMode : uint8_t {
    Normal = 0,
    Additive = 1,
    Premultiplied = 2,
};

struct UiShader {
    uint32_t id = 0;
    sg_shader handle = {SG_INVALID_ID};
    bool hasFx = false;
    bool valid() const { return handle.id != SG_INVALID_ID; }
};

// Cross-platform instanced UI shader + .fx compose cache.
// Tek DSL govdesi Windows/Linux (GLSL 410), Android/WebGL2 (GLES 300) ve iOS/macOS (Metal MSL) icin uretilir.
// .fx efektleri (Shine, Pulse, Stripe, Vignette, Grayscale...) ek pass olmadan core shader'a compose edilir.
class ShaderLibrary {
public:
    ~ShaderLibrary();

    bool init();
    void shutdown();

    // .fx dosyasini isimle kaydeder (or. "shine", "pulse", "grayscale").
    void registerEffect(const std::string& name, const std::string& fxBody);
    bool loadEffectsFromDir(const std::string& dirPath);

    // Core UI shader'i (efektsiz), lazy ozel varyantlar veya efektle compose edilmis shader'i cache'ten dondurur.
    const UiShader* getCore();
    const UiShader* getImageClip();
    const UiShader* getShadowCut();
    const UiShader* getComposed(const std::string& effectName);

    static ShaderBackend activeBackend();
    static void generateSources(ShaderBackend backend, const std::string& fxBody, std::string& outVs, std::string& outFs, const char* customCoreBody = nullptr);

private:
    uint32_t _nextId = 1;
    UiShader _core{};
    UiShader _imageClip{};
    UiShader _shadowCut{};
    std::unordered_map<std::string, std::string> _fxBodies;
    std::unordered_map<std::string, UiShader> _composed;

    UiShader compileShader(const std::string& fxBody, const char* customCoreBody = nullptr);
};

} // namespace dc
