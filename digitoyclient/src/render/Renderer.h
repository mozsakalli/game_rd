#pragma once

#include <cstdint>
#include <unordered_map>
#include <vector>

#include "sokol_gfx.h"
#include "dom/Node.h"
#include "render/ModelRenderer.h"
#include "render/MtsdfFont.h"
#include "render/Shader.h"
#include "render/TextureCache.h"

namespace dc {

// Hardware-Instanced, Cross-Platform (GL410 / GLES300 / Metal MSL) SDF + MTSDF + .fx UI Renderer.
// - 1 sabit birim quad (4 vertex + 6 index, immutable) + 1 stream InstanceBuffer (SG_VERTEXSTEP_PER_INSTANCE).
// - PipelineCache: (shaderId, blendMode) anahtarli lazy sg_pipeline cache.
// - Kutu (rounded rect, gradient, border, shadow) + MTSDF metin ayni font atlas view'uyla TEK draw call'da birlesir.
// - .fx efektleri (shine/pulse/stripe/vignette/grayscale) per-instance FXP + global TIME ile ek pass olmadan kosar.
class Renderer {
public:
    ~Renderer();

    bool init();
    void shutdown();

    ShaderLibrary& shaders() { return _shaders; }

    void beginFrame(float viewportW, float viewportH, float dpiScale, float timeSec, float dtSec, uint32_t frameIdx);
    void renderTree(const Element* root, const FontTable& fonts, TextureCache& textures, const ModelRenderer* models = nullptr);
    void endFrame();

    struct BatchStat {
        int index = 0;
        int instances = 0;
        const char* reason = "FIRST";
        std::string label;
        bool scissor = false;
        bool roundClip = false;
        bool hasFx = false;
    };

    // Gozlem / test istatistikleri (yalniz capture acikken batch detaylari toplanir -> kapaliyken 0 alloc)
    int lastDrawCalls() const { return _lastDrawCalls; }
    int lastInstanceCount() const { return _lastInstanceCount; }
    void setCaptureBatchStats(bool on) { _captureBatchStats = on; }
    bool captureBatchStats() const { return _captureBatchStats; }
    const std::vector<BatchStat>& lastBatchStats() const { return _lastBatchStats; }

private:
    struct Instance {
        float m0[4];     // model mat4 sutun 0
        float m1[4];     // model mat4 sutun 1
        float m2[4];     // model mat4 sutun 2
        float m3[4];     // model mat4 sutun 3
        float uvRect[4]; // u0, v0, du, dv
        float c0[4];     // ana renk / gradient start (ust veya sol)
        float c1[4];     // gradient end (alt veya sag)
        float user[4];   // UiPieces USER.x/y/z/w
        float fxp[4];    // .fx per-instance parametreleri
        float localRect[4]; // .fx LOCALUV penceresi (lu0, lv0, dlu, dlv — 9-slice alt quad'larda tam kutu 0..1)
    };

    struct PiecesRef {
        sg_view view;
        float texW;
        float texH;
        float ox;
        float oy;
    };

    struct DrawBatch {
        const UiShader* shader;
        BlendMode blend;
        sg_view view;
        int firstInstance;
        int instanceCount;
        bool hasScissor;
        int sx, sy, sw, sh;
        bool hasRoundClip;
        float clipRect[4];
        float clipRadii[4];
    };

    ShaderLibrary _shaders;
    std::unordered_map<uint64_t, sg_pipeline> _pipelines;

    sg_buffer _quadVbuf = {SG_INVALID_ID};
    sg_buffer _quadIbuf = {SG_INVALID_ID};
    sg_buffer _instBuf = {SG_INVALID_ID};
    sg_sampler _smp = {SG_INVALID_ID};
    sg_image _whiteImg = {SG_INVALID_ID};
    sg_view _whiteView = {SG_INVALID_ID};

    float _vpW = 1280.f, _vpH = 720.f, _dpi = 1.f;
    float _timeVec[4] = {0.f, 0.f, 0.f, 0.f};
    int _lastDrawCalls = 0;
    int _lastInstanceCount = 0;

    std::vector<Instance> _instances;
    std::vector<DrawBatch> _batches;
    std::unordered_map<uint32_t, PiecesRef> _viewPieces; // sg_view.id -> o sayfadaki UiPieces (0 texture switch!)
    bool _captureBatchStats = false;
    std::vector<BatchStat> _lastBatchStats;
    std::string _debugElLabel;

    PiecesRef selectPieces(const PiecesRef& fallback) const;

    struct ClipRect {
        float x, y, w, h;
        bool hasRound = false;
        float roundRect[4] = {0.f, 0.f, 0.f, 0.f}; // cx, cy, hw, hh
        float radii[4] = {0.f, 0.f, 0.f, 0.f};     // rTL, rTR, rBR, rBL
    };
    std::vector<ClipRect> _clipStack;

    sg_pipeline getPipeline(const UiShader* shader, BlendMode blend);

    void pushInstance(
        const UiShader* shader, BlendMode blend, sg_view view,
        const Mat4& parentWorld, float lx, float ly, float lw, float lh,
        float u0, float v0, float u1, float v1,
        const Color& c0, const Color& c1,
        float ux, float uy, float uz, float uw,
        const float fxp[4],
        float lu0 = 0.f, float lv0 = 0.f, float lu1 = 1.f, float lv1 = 1.f);

    void emitRoundedBox(
        const UiShader* shader, BlendMode blend, const PiecesRef& pr,
        const Mat4& world, float w, float h,
        const float radii[4], const FillStyle& fill, float opacity,
        bool isBorder, float ringT, float ringR, float ringB, float ringL,
        float innerBlur, const float fxp[4]);

    void emitBoxShadow(
        const UiShader* shader, const PiecesRef& pr,
        const Mat4& world, float w, float h,
        const float radii[4], float offX, float offY, float blur, const Color& color, bool cutInner);

    void renderElement(const Element* el, float parentOpacity, const FontTable& fonts, const PiecesRef& pr, TextureCache& textures, const ModelRenderer* models);
    void renderText(const Element* el, const Mat4& world, float opacity, const MtsdfFont* font, const UiShader* shd, BlendMode blend);
    void flush();
};

} // namespace dc
