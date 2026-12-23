#pragma once

#include <cstdint>
#include <string>
#include <unordered_map>
#include <vector>

#include "sokol_gfx.h"

namespace dc {

class Element;

struct ModelVertex {
    float px, py, pz;
    float nx, ny, nz;
    float u, v;
};

struct ModelMesh {
    sg_buffer vbuf = {SG_INVALID_ID};
    sg_buffer ibuf = {SG_INVALID_ID};
    int indexCount = 0;
    float baseColor[4] = {1.f, 1.f, 1.f, 1.f};
    sg_image texImg = {SG_INVALID_ID};
    sg_view texView = {SG_INVALID_ID};
};

struct LoadedModel {
    std::vector<ModelMesh> meshes;
    float center[3] = {0.f, 0.f, 0.f};
    float normScale = 1.f;
    bool valid() const { return !meshes.empty(); }
};

struct ModelViewResult {
    sg_view view = {SG_INVALID_ID};
    int width = 0;
    int height = 0;
    bool flipV = false;
    bool valid() const { return view.id != SG_INVALID_ID; }
};

// Basit, yuksek performansli glTF 2.0 (.glb) 3D renderer (cgltf + sokol_gfx offscreen RGBA8+DEPTH pass).
// 2D swapchain'e depth buffer eklemez (2D sahnelere 0 maliyet); <model-viewer> elemanlari 2D akista
// tam z-index, opacity, border-radius ve .fx uyumlu normal sprite olarak kompozit edilir.
class ModelRenderer {
public:
    ~ModelRenderer();

    bool init();
    void shutdown();

    // .glb dosyasini (AssetVfs / .pak veya diskten) yukleyip GPU'ya aktarir; cache'li.
    const LoadedModel* loadModel(const std::string& path);

    // Sahne agacindaki tum gorunur <model-viewer> elemanlarini ana 2D pass ONCESINDE offscreen cizer.
    void renderModelsInTree(const Element* root, const std::string& baseDir, float dpiScale, float timeSec);

    // Ana 2D pass icinde <model-viewer> elemaninin cizilmis GPU texture view'unu dondurur.
    ModelViewResult getRenderedView(const Element* el) const;

    // Selftest icin GPU gerektirmeyen .glb parse + bounding-box normalizasyon testi
    static bool testParseGlb(const uint8_t* data, size_t size, int& outVerts, int& outIndices);

private:
    struct OffscreenTarget {
        sg_image colorImg = {SG_INVALID_ID};
        sg_image depthImg = {SG_INVALID_ID};
        sg_view colorAtt = {SG_INVALID_ID};
        sg_view depthAtt = {SG_INVALID_ID};
        sg_view texView = {SG_INVALID_ID};
        int width = 0;
        int height = 0;
    };

    sg_shader _shader = {SG_INVALID_ID};
    sg_pipeline _pip = {SG_INVALID_ID};
    sg_sampler _smp = {SG_INVALID_ID};
    sg_image _whiteImg = {SG_INVALID_ID};
    sg_view _whiteView = {SG_INVALID_ID};

    std::unordered_map<std::string, LoadedModel> _models;
    std::unordered_map<const Element*, OffscreenTarget> _targets;
    std::unordered_map<const Element*, ModelViewResult> _frameResults;

    OffscreenTarget& ensureTarget(const Element* el, int w, int h);
    void destroyTarget(OffscreenTarget& t);
    void renderElementModel(const Element* el, const std::string& baseDir, float dpiScale, float timeSec);
};

} // namespace dc
