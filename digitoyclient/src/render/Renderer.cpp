#include "render/Renderer.h"
#include "render/UiPieces.h"

#include <algorithm>
#include <cmath>
#include <cstring>

namespace dc {

namespace {

constexpr int kMaxInstances = 65536;
constexpr float kZeroFxp[4] = {0.f, 0.f, 0.f, 0.f};
constexpr int kFallbackPiecesW = 512;
constexpr int kFallbackPiecesH = 128;

Color lerpColor(const Color& a, const Color& b, float t) {
    t = std::clamp(t, 0.f, 1.f);
    return {
        a.r + (b.r - a.r) * t,
        a.g + (b.g - a.g) * t,
        a.b + (b.b - a.b) * t,
        a.a + (b.a - a.a) * t
    };
}

struct VsUniforms {
    float viewProj[16];
};

struct FsUniforms {
    float time[4];
    float clipRect[4];
    float clipRadii[4];
};

} // namespace

Renderer::~Renderer() { shutdown(); }

bool Renderer::init() {
    if (!_shaders.init())
        return false;

    // Fallback UiPieces dokusu (512x128 RGBA8 — font yuklenmediginde kullanilir; font varsa font atlasinin kendisi kullanilir)
    std::vector<uint8_t> fb(static_cast<size_t>(kFallbackPiecesW) * kFallbackPiecesH * 4, 0);
    UiPieces::bakeRegionRgba(fb.data(), kFallbackPiecesW, kFallbackPiecesH, 0, 0);
    sg_image_desc id{};
    id.width = kFallbackPiecesW;
    id.height = kFallbackPiecesH;
    id.pixel_format = SG_PIXELFORMAT_RGBA8;
    id.data.mip_levels[0].ptr = fb.data();
    id.data.mip_levels[0].size = fb.size();
    _whiteImg = sg_make_image(&id);
    sg_view_desc wvd{};
    wvd.texture.image = _whiteImg;
    _whiteView = sg_make_view(&wvd);

    sg_sampler_desc sd{};
    sd.min_filter = SG_FILTER_LINEAR;
    sd.mag_filter = SG_FILTER_LINEAR;
    sd.wrap_u = SG_WRAP_CLAMP_TO_EDGE;
    sd.wrap_v = SG_WRAP_CLAMP_TO_EDGE;
    _smp = sg_make_sampler(&sd);

    // Sabit birim quad (4 kose + 6 index, immutable — tum instance'lar bunu paylasir)
    const float corners[8] = {
        0.f, 0.f,
        1.f, 0.f,
        1.f, 1.f,
        0.f, 1.f,
    };
    sg_buffer_desc qvd{};
    qvd.usage.vertex_buffer = true;
    qvd.usage.immutable = true;
    qvd.data.ptr = corners;
    qvd.data.size = sizeof(corners);
    _quadVbuf = sg_make_buffer(&qvd);

    const uint16_t indices[6] = {0, 1, 2, 0, 2, 3};
    sg_buffer_desc qid{};
    qid.usage.index_buffer = true;
    qid.usage.immutable = true;
    qid.data.ptr = indices;
    qid.data.size = sizeof(indices);
    _quadIbuf = sg_make_buffer(&qid);

    // Per-instance stream buffer
    sg_buffer_desc ibd{};
    ibd.size = kMaxInstances * sizeof(Instance);
    ibd.usage.vertex_buffer = true;
    ibd.usage.stream_update = true;
    _instBuf = sg_make_buffer(&ibd);

    _instances.reserve(1024);
    _batches.reserve(32);
    return _quadVbuf.id != SG_INVALID_ID && _instBuf.id != SG_INVALID_ID;
}

void Renderer::shutdown() {
    for (auto& kv : _pipelines) {
        if (kv.second.id != SG_INVALID_ID)
            sg_destroy_pipeline(kv.second);
    }
    _pipelines.clear();
    if (_instBuf.id != SG_INVALID_ID) { sg_destroy_buffer(_instBuf); _instBuf.id = SG_INVALID_ID; }
    if (_quadIbuf.id != SG_INVALID_ID) { sg_destroy_buffer(_quadIbuf); _quadIbuf.id = SG_INVALID_ID; }
    if (_quadVbuf.id != SG_INVALID_ID) { sg_destroy_buffer(_quadVbuf); _quadVbuf.id = SG_INVALID_ID; }
    if (_smp.id != SG_INVALID_ID) { sg_destroy_sampler(_smp); _smp.id = SG_INVALID_ID; }
    if (_whiteView.id != SG_INVALID_ID) { sg_destroy_view(_whiteView); _whiteView.id = SG_INVALID_ID; }
    if (_whiteImg.id != SG_INVALID_ID) { sg_destroy_image(_whiteImg); _whiteImg.id = SG_INVALID_ID; }
    _shaders.shutdown();
}

sg_pipeline Renderer::getPipeline(const UiShader* shader, BlendMode blend) {
    if (!shader || !shader->valid()) return {SG_INVALID_ID};
    uint64_t key = (static_cast<uint64_t>(shader->id) << 8) | static_cast<uint64_t>(blend);
    auto it = _pipelines.find(key);
    if (it != _pipelines.end()) return it->second;

    sg_pipeline_desc pd{};
    pd.shader = shader->handle;
    pd.index_type = SG_INDEXTYPE_UINT16;

    // Buffer 0: per-vertex birim quad (float2 a_corner)
    pd.layout.buffers[0].stride = sizeof(float) * 2;
    pd.layout.buffers[0].step_func = SG_VERTEXSTEP_PER_VERTEX;
    // Buffer 1: per-instance veri
    pd.layout.buffers[1].stride = sizeof(Instance);
    pd.layout.buffers[1].step_func = SG_VERTEXSTEP_PER_INSTANCE;

    pd.layout.attrs[0]  = {0, 0, SG_VERTEXFORMAT_FLOAT2}; // a_corner
    pd.layout.attrs[1]  = {1, offsetof(Instance, m0),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[2]  = {1, offsetof(Instance, m1),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[3]  = {1, offsetof(Instance, m2),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[4]  = {1, offsetof(Instance, m3),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[5] = {1, offsetof(Instance, uvRect), SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[6] = {1, offsetof(Instance, c0),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[7] = {1, offsetof(Instance, c1),     SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[8]  = {1, offsetof(Instance, user),      SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[9]  = {1, offsetof(Instance, fxp),       SG_VERTEXFORMAT_FLOAT4};
    pd.layout.attrs[10] = {1, offsetof(Instance, localRect), SG_VERTEXFORMAT_FLOAT4};

    pd.colors[0].blend.enabled = true;
    if (blend == BlendMode::Additive) {
        pd.colors[0].blend.src_factor_rgb = SG_BLENDFACTOR_SRC_ALPHA;
        pd.colors[0].blend.dst_factor_rgb = SG_BLENDFACTOR_ONE;
        pd.colors[0].blend.src_factor_alpha = SG_BLENDFACTOR_ZERO;
        pd.colors[0].blend.dst_factor_alpha = SG_BLENDFACTOR_ONE;
    } else if (blend == BlendMode::Premultiplied) {
        pd.colors[0].blend.src_factor_rgb = SG_BLENDFACTOR_ONE;
        pd.colors[0].blend.dst_factor_rgb = SG_BLENDFACTOR_ONE_MINUS_SRC_ALPHA;
        pd.colors[0].blend.src_factor_alpha = SG_BLENDFACTOR_ONE;
        pd.colors[0].blend.dst_factor_alpha = SG_BLENDFACTOR_ONE_MINUS_SRC_ALPHA;
    } else {
        pd.colors[0].blend.src_factor_rgb = SG_BLENDFACTOR_SRC_ALPHA;
        pd.colors[0].blend.dst_factor_rgb = SG_BLENDFACTOR_ONE_MINUS_SRC_ALPHA;
        pd.colors[0].blend.src_factor_alpha = SG_BLENDFACTOR_ONE;
        pd.colors[0].blend.dst_factor_alpha = SG_BLENDFACTOR_ONE_MINUS_SRC_ALPHA;
    }

    sg_pipeline pip = sg_make_pipeline(&pd);
    _pipelines.emplace(key, pip);
    return pip;
}

void Renderer::beginFrame(float viewportW, float viewportH, float dpiScale, float timeSec, float dtSec, uint32_t frameIdx) {
    _vpW = viewportW;
    _vpH = viewportH;
    _dpi = dpiScale > 0.f ? dpiScale : 1.f;
    _timeVec[0] = timeSec;
    _timeVec[1] = dtSec;
    _timeVec[2] = timeSec;
    _timeVec[3] = static_cast<float>(frameIdx);
    _instances.clear();
    _batches.clear();
    _clipStack.clear();
    if (_captureBatchStats) _lastBatchStats.clear();
    _lastDrawCalls = 0;
    _lastInstanceCount = 0;
}

void Renderer::pushInstance(
    const UiShader* shader, BlendMode blend, sg_view view,
    const Mat4& parentWorld, float lx, float ly, float lw, float lh,
    float u0, float v0, float u1, float v1,
    const Color& c0, const Color& c1,
    float ux, float uy, float uz, float uw,
    const float fxp[4],
    float lu0, float lv0, float lu1, float lv1)
{
    if (!shader || lw <= 0.f || lh <= 0.f || _instances.size() >= kMaxInstances) return;
    if (view.id == SG_INVALID_ID) view = _whiteView;

    bool hasScissor = !_clipStack.empty();
    int sx = 0, sy = 0, sw = 0, sh = 0;
    bool hasRoundClip = false;
    float clipRect[4] = {0.f, 0.f, 0.f, 0.f};
    float clipRadii[4] = {0.f, 0.f, 0.f, 0.f};
    if (hasScissor) {
        const auto& cl = _clipStack.back();
        sx = static_cast<int>(std::floor(cl.x * _dpi));
        sy = static_cast<int>(std::floor(cl.y * _dpi));
        sw = std::max(0, static_cast<int>(std::ceil(cl.w * _dpi)));
        sh = std::max(0, static_cast<int>(std::ceil(cl.h * _dpi)));
        if (cl.hasRound) {
            hasRoundClip = true;
            std::memcpy(clipRect, cl.roundRect, sizeof(clipRect));
            std::memcpy(clipRadii, cl.radii, sizeof(clipRadii));
        }
    }

    // ux < -0.5 -> duz solid/gradient (u_tex sample etmez): mevcut son batch'in texture'ini koruyup batch kirmaz!
    const bool anyTex = (ux < -0.5f);
    const char* breakReason = "FIRST";
    bool canMerge = false;
    if (!_batches.empty()) {
        const auto& prev = _batches.back();
        if (prev.shader != shader) breakReason = "SHADER";
        else if (prev.blend != blend) breakReason = "BLEND";
        else if (!anyTex && prev.view.id != view.id) breakReason = "TEXTURE";
        else if (prev.hasScissor != hasScissor ||
                 (hasScissor && (prev.sx != sx || prev.sy != sy || prev.sw != sw || prev.sh != sh)))
            breakReason = "SCISSOR";
        else if (prev.hasRoundClip != hasRoundClip ||
                 (hasRoundClip && (std::memcmp(prev.clipRect, clipRect, sizeof(clipRect)) != 0 ||
                                   std::memcmp(prev.clipRadii, clipRadii, sizeof(clipRadii)) != 0)))
            breakReason = "ROUND_CLIP";
        else canMerge = true;
    }
    if (!canMerge) {
        DrawBatch nb{};
        nb.shader = shader; nb.blend = blend; nb.view = view;
        nb.firstInstance = static_cast<int>(_instances.size());
        nb.instanceCount = 0;
        nb.hasScissor = hasScissor; nb.sx = sx; nb.sy = sy; nb.sw = sw; nb.sh = sh;
        nb.hasRoundClip = hasRoundClip;
        std::memcpy(nb.clipRect, clipRect, sizeof(clipRect));
        std::memcpy(nb.clipRadii, clipRadii, sizeof(clipRadii));
        _batches.push_back(nb);
        if (_captureBatchStats) {
            BatchStat bs{};
            bs.index = static_cast<int>(_batches.size()) - 1;
            bs.reason = breakReason;
            bs.label = _debugElLabel;
            bs.scissor = hasScissor;
            bs.roundClip = hasRoundClip;
            bs.hasFx = shader->hasFx;
            _lastBatchStats.push_back(std::move(bs));
        }
    }

    Mat4 model{};
    Mat4::subQuad(parentWorld, lx, ly, lw, lh, model);

    Instance inst{};
    std::memcpy(inst.m0, &model.m[0],  16);
    std::memcpy(inst.m1, &model.m[4],  16);
    std::memcpy(inst.m2, &model.m[8],  16);
    std::memcpy(inst.m3, &model.m[12], 16);
    inst.uvRect[0] = u0; inst.uvRect[1] = v0; inst.uvRect[2] = u1 - u0; inst.uvRect[3] = v1 - v0;
    inst.c0[0] = c0.r; inst.c0[1] = c0.g; inst.c0[2] = c0.b; inst.c0[3] = c0.a;
    inst.c1[0] = c1.r; inst.c1[1] = c1.g; inst.c1[2] = c1.b; inst.c1[3] = c1.a;
    inst.user[0] = ux; inst.user[1] = uy; inst.user[2] = uz; inst.user[3] = uw;
    if (fxp) std::memcpy(inst.fxp, fxp, sizeof(inst.fxp));
    inst.localRect[0] = lu0; inst.localRect[1] = lv0;
    inst.localRect[2] = lu1 - lu0; inst.localRect[3] = lv1 - lv0;

    _instances.push_back(inst);
    _batches.back().instanceCount++;
}

void Renderer::emitRoundedBox(
    const UiShader* shader, BlendMode blend, const PiecesRef& prFallback,
    const Mat4& world, float w, float h,
    const float radii[4], const FillStyle& fill, float opacity,
    bool isBorder, float ringT, float ringR, float ringB, float ringL,
    float innerBlur, const float fxp[4])
{
    if (w <= 0.f || h <= 0.f) return;
    const PiecesRef pr = selectPieces(prFallback);
    const bool isInner = innerBlur > 0.f;
    const bool ring = isBorder || isInner;

    Color base0 = fill.c0; base0.a *= opacity;
    Color base1 = (fill.type == FillType::Solid) ? base0 : fill.c1;
    if (fill.type != FillType::Solid) base1.a *= opacity;

    const float su0 = (pr.ox + UiPieces::kSolidX + 8.f) / pr.texW;
    const float su1 = (pr.ox + UiPieces::kSolidX + 24.f) / pr.texW;
    const float sv0 = (pr.oy + UiPieces::kSolidY + 8.f) / pr.texH;
    const float sv1 = (pr.oy + UiPieces::kSolidY + 24.f) / pr.texH;

    const bool isH = (fill.type == FillType::LinearHorizontal);
    const bool isV = (fill.type == FillType::LinearVertical);
    const bool isR = (!ring && fill.type == FillType::Radial);
    const float gradUw = isR ? 1.f : (isH ? 2.f : 0.f);

    auto colorAt = [&](float t) -> Color {
        if (!isH && !isV) return base0;
        t = std::clamp(t, 0.f, 1.f);
        if (fill.stopCount >= 2) {
            if (t <= fill.stops[0].pos) {
                Color c = fill.stops[0].color; c.a *= opacity; return c;
            }
            for (uint8_t i = 0; i + 1 < fill.stopCount; i++) {
                float p0 = fill.stops[i].pos;
                float p1 = fill.stops[i + 1].pos;
                if (t <= p1 || i + 2 == fill.stopCount) {
                    float u = (p1 > p0 + 1e-5f) ? std::clamp((t - p0) / (p1 - p0), 0.f, 1.f) : 1.f;
                    Color c = lerpColor(fill.stops[i].color, fill.stops[i + 1].color, u);
                    c.a *= opacity;
                    return c;
                }
            }
        }
        return lerpColor(base0, base1, t);
    };
    auto emitSolidQuad = [&](float qx, float qy, float qw, float qh) {
        if (qw <= 0.f || qh <= 0.f) return;
        // 3+ stop gradient: quad'i icindeki stop noktalarindan dilimle (0 shader maliyeti, ayni batch!)
        if (fill.stopCount >= 3 && (isH || isV)) {
            float tStart = isH ? (qx / w) : (qy / h);
            float tEnd   = isH ? ((qx + qw) / w) : ((qy + qh) / h);
            float curT = tStart;
            for (uint8_t i = 0; i < fill.stopCount; i++) {
                float sp = fill.stops[i].pos;
                if (sp <= curT + 1e-4f || sp >= tEnd - 1e-4f) continue;
                Color qc0 = colorAt(curT), qc1 = colorAt(sp);
                if (isH) {
                    float sx = curT * w, sw = (sp - curT) * w;
                    pushInstance(shader, blend, pr.view, world, sx, qy, sw, qh,
                                 su0, sv0, su1, sv1, qc0, qc1, -1.f, 0.5f, 0.f, gradUw, fxp,
                                 curT, qy / h, sp, (qy + qh) / h);
                } else {
                    float sy = curT * h, sh = (sp - curT) * h;
                    pushInstance(shader, blend, pr.view, world, qx, sy, qw, sh,
                                 su0, sv0, su1, sv1, qc0, qc1, -1.f, 0.5f, 0.f, gradUw, fxp,
                                 qx / w, curT, (qx + qw) / w, sp);
                }
                curT = sp;
            }
            if (tEnd > curT + 1e-4f) {
                Color qc0 = colorAt(curT), qc1 = colorAt(tEnd);
                if (isH) {
                    float sx = curT * w, sw = (tEnd - curT) * w;
                    pushInstance(shader, blend, pr.view, world, sx, qy, sw, qh,
                                 su0, sv0, su1, sv1, qc0, qc1, -1.f, 0.5f, 0.f, gradUw, fxp,
                                 curT, qy / h, tEnd, (qy + qh) / h);
                } else {
                    float sy = curT * h, sh = (tEnd - curT) * h;
                    pushInstance(shader, blend, pr.view, world, qx, sy, qw, sh,
                                 su0, sv0, su1, sv1, qc0, qc1, -1.f, 0.5f, 0.f, gradUw, fxp,
                                 qx / w, curT, (qx + qw) / w, tEnd);
                }
            }
            return;
        }
        Color qc0 = base0, qc1 = isR ? base1 : base0;
        if (isV) { qc0 = colorAt(qy / h); qc1 = colorAt((qy + qh) / h); }
        else if (isH) { qc0 = colorAt(qx / w); qc1 = colorAt((qx + qw) / w); }
        pushInstance(shader, blend, pr.view, world, qx, qy, qw, qh,
                     su0, sv0, su1, sv1, qc0, qc1, -1.f, 0.5f, 0.f, gradUw, fxp,
                     qx / w, qy / h, (qx + qw) / w, (qy + qh) / h);
    };

    const float AaOut = 2.0f;
    const float ebx = pr.ox + UiPieces::kCornerX;
    const float eby = pr.oy + UiPieces::kCornerY;
    const float ER = UiPieces::kCornerRadius;
    const float ES = UiPieces::kCornerSpread;
    auto EU = [&](float px) { return (ebx + px) / pr.texW; };
    auto EV = [&](float py) { return (eby + py) / pr.texH; };

    // digiplay LayoutBox.cs HEdge / VEdge birebir portu: kenar seritleri de Corner SDF kesitinden
    // ayni AaOut + fwidth 1px AA ile cizilir -> 0 kalinlik farki, 0 kose dikisi!
    auto emitHEdge = [&](float xa, float xb, float ye, bool outUp, float b, bool fillEdge = false) {
        if (xb <= xa || b <= 0.f) return;
        float m = AaOut;
        float inTh = fillEdge ? b : (b + m);
        float qp = fillEdge
            ? std::min((127.f - ER) / m, (ER - 1.f) / inTh)
            : (ES * 0.5f) / (m + b);
        float c2 = 0.5f + b * qp / ES;
        float pyOut = std::min(ER + m * qp, 127.f);
        float pyIn = std::max(ER - inTh * qp, 1.f);
        float yA = outUp ? (ye - m) : (ye - inTh);
        float yB = outUp ? (ye + inTh) : (ye + m);
        float vOut = EV(pyOut), vIn = EV(pyIn);
        float v0 = outUp ? vOut : vIn;
        float v1 = outUp ? vIn : vOut;
        float ux = isInner ? (c2 - 0.5f) * 0.5f : 0.f;
        float uz = fillEdge ? 0.f : (isInner ? (0.5f + ux) : std::min(c2, 0.98f));
        Color qc0 = base0, qc1 = base0;
        if (isV) { qc0 = colorAt(yA / h); qc1 = colorAt(yB / h); }
        else if (isH) { qc0 = colorAt(xa / w); qc1 = colorAt(xb / w); }
        pushInstance(shader, blend, pr.view, world, xa, yA, xb - xa, yB - yA,
                     EU(0.35f), v0, EU(1.0f), v1, qc0, qc1, ux, 0.5f, uz, gradUw, fxp,
                     xa / w, yA / h, xb / w, yB / h);
    };
    auto emitVEdge = [&](float ya, float yb, float xe, bool outLeft, float b, bool fillEdge = false) {
        if (yb <= ya || b <= 0.f) return;
        float m = AaOut;
        float inTh = fillEdge ? b : (b + m);
        float qp = fillEdge
            ? std::min((127.f - ER) / m, (ER - 1.f) / inTh)
            : (ES * 0.5f) / (m + b);
        float c2 = 0.5f + b * qp / ES;
        float pxOut = std::min(ER + m * qp, 127.f);
        float pxIn = std::max(ER - inTh * qp, 1.f);
        float xA = outLeft ? (xe - m) : (xe - inTh);
        float xB = outLeft ? (xe + inTh) : (xe + m);
        float uOut = EU(pxOut), uIn = EU(pxIn);
        float u0 = outLeft ? uOut : uIn;
        float u1 = outLeft ? uIn : uOut;
        float ux = isInner ? (c2 - 0.5f) * 0.5f : 0.f;
        float uz = fillEdge ? 0.f : (isInner ? (0.5f + ux) : std::min(c2, 0.98f));
        Color qc0 = base0, qc1 = base0;
        if (isV) { qc0 = colorAt(ya / h); qc1 = colorAt(yb / h); }
        else if (isH) { qc0 = colorAt(xA / w); qc1 = colorAt(xB / w); }
        pushInstance(shader, blend, pr.view, world, xA, ya, xB - xA, yb - ya,
                     u0, EV(0.35f), u1, EV(1.0f), qc0, qc1, ux, 0.5f, uz, gradUw, fxp,
                     xA / w, ya / h, xB / w, yb / h);
    };

    float rtl = radii[0], rtr = radii[1], rbr = radii[2], rbl = radii[3];
    float maxR = std::max(std::max(rtl, rtr), std::max(rbr, rbl));

    // Duz kutu (radius == 0 ve ic golge degil): dolgu 1 quad, kenarlik SDF HEdge/VEdge (esit kalinlik + 0 ic overdraw)
    if (maxR <= 0.5f && !isInner) {
        if (!isBorder) {
            emitSolidQuad(0.f, 0.f, w, h);
        } else {
            float bT = std::min(ringT, h * 0.5f), bB = std::min(ringB, h * 0.5f);
            float bL = std::min(ringL, w * 0.5f), bR = std::min(ringR, w * 0.5f);
            emitHEdge(0.f, w, 0.f, true,  bT);
            emitHEdge(0.f, w, h,   false, bB);
            emitVEdge(bT, h - bB, 0.f, true,  bL);
            emitVEdge(bT, h - bB, w,   false, bR);
        }
        return;
    }

    // CSS pair radius sigdirma kurali (digiplay LayoutBox.EmitLayer ile birebir)
    if (ring) {
        float bm = std::max(std::max(ringL, ringR), std::max(ringT, ringB));
        rtl = std::max(rtl, bm); rtr = std::max(rtr, bm);
        rbr = std::max(rbr, bm); rbl = std::max(rbl, bm);
    }
    float k = 1.f;
    if (rtl + rtr > w) k = std::min(k, w / (rtl + rtr));
    if (rbl + rbr > w) k = std::min(k, w / (rbl + rbr));
    if (rtl + rbl > h) k = std::min(k, h / (rtl + rbl));
    if (rtr + rbr > h) k = std::min(k, h / (rtr + rbr));
    rtl *= k; rtr *= k; rbr *= k; rbl *= k;

    // Kosesiz duz dolgu veya duz kenarlik (orn. border-bottom: 1px): 0 texture sample, 0 batch kirilmasi
    if (!isInner && rtl <= 0.5f && rtr <= 0.5f && rbr <= 0.5f && rbl <= 0.5f) {
        if (!ring) {
            emitSolidQuad(0.f, 0.f, w, h);
        } else {
            if (ringT > 0.f) emitSolidQuad(0.f, 0.f, w, std::min(ringT, h));
            if (ringB > 0.f) emitSolidQuad(0.f, std::max(0.f, h - ringB), w, std::min(ringB, h));
            float midH = std::max(0.f, h - ringT - ringB);
            if (ringL > 0.f && midH > 0.f) emitSolidQuad(0.f, ringT, std::min(ringL, w), midH);
            if (ringR > 0.f && midH > 0.f) emitSolidQuad(std::max(0.f, w - ringR), ringT, std::min(ringR, w), midH);
        }
        return;
    }

    const float pbx = pr.ox + (ring ? UiPieces::kShadowX : UiPieces::kCornerX);
    const float pby = pr.oy + (ring ? UiPieces::kShadowY : UiPieces::kCornerY);
    const float pieceR = ring ? UiPieces::kShadowRadius : UiPieces::kCornerRadius;
    const float pieceS = ring ? UiPieces::kShadowSpread : UiPieces::kCornerSpread;
    auto CU = [&](float px) { return (pbx + px) / pr.texW; };
    auto CV = [&](float py) { return (pby + py) / pr.texH; };

    auto emitCorner = [&](float qx, float qy, float r, bool farLeft, bool farTop, float bC) {
        if (ring && bC <= 0.f) return;
        if (r <= 0.5f) {
            if (!ring) emitSolidQuad(qx, qy, r, r);
            return;
        }
        float m = isInner ? 0.f : std::min(AaOut, 0.4f * r);
        float pFar = (r + m) * (pieceR / r);
        float cx0 = farLeft ? (qx - m) : qx;
        float cy0 = farTop  ? (qy - m) : qy;
        float cw = r + m;
        float ch = r + m;
        float u0 = farLeft ? CU(pFar) : CU(0.f);
        float u1 = farLeft ? CU(0.f)  : CU(pFar);
        float v0 = farTop  ? CV(pFar) : CV(0.f);
        float v1 = farTop  ? CV(0.f)  : CV(pFar);

        float ux = 0.f, uz = 0.f;
        if (isInner) {
            float s = std::clamp((bC * (pieceR / r)) / (pieceS * 2.f), 0.02f, 0.45f);
            ux = s;
            uz = std::min(0.5f + s, 0.98f);
        } else if (isBorder) {
            float innerShift = (bC * (pieceR / r)) / pieceS;
            uz = std::min(0.5f + innerShift, 0.98f);
        }
        Color qc0 = base0, qc1 = isR ? base1 : base0;
        if (isV) { qc0 = colorAt(cy0 / h); qc1 = colorAt((cy0 + ch) / h); }
        else if (isH) { qc0 = colorAt(cx0 / w); qc1 = colorAt((cx0 + cw) / w); }

        pushInstance(shader, blend, pr.view, world, cx0, cy0, cw, ch,
                     u0, v0, u1, v1, qc0, qc1, ux, 0.5f, uz, gradUw, fxp,
                     cx0 / w, cy0 / h, (cx0 + cw) / w, (cy0 + ch) / h);
    };

    float bTL = isInner ? 0.5f * (ringL + ringT) : std::max(ringL, ringT);
    float bTR = isInner ? 0.5f * (ringR + ringT) : std::max(ringR, ringT);
    float bBR = isInner ? 0.5f * (ringR + ringB) : std::max(ringR, ringB);
    float bBL = isInner ? 0.5f * (ringL + ringB) : std::max(ringL, ringB);

    // 4 disjoint kose hucresi (SDF yalniz kucuk koselerde calisir!)
    emitCorner(0.f,     0.f,     rtl, true,  true,  bTL);
    emitCorner(w - rtr, 0.f,     rtr, false, true,  bTR);
    emitCorner(w - rbr, h - rbr, rbr, false, false, bBR);
    emitCorner(0.f,     h - rbl, rbl, true,  false, bBL);

    if (ring) {
        // Kenarlik ve ic golge: 4 kenar SDF kesiti (koseyle bit-esit dikissiz birlesim, 0 ic overdraw!)
        emitHEdge(rtl, w - rtr, 0.f, true,  ringT);
        emitHEdge(rbl, w - rbr, h,   false, ringB);
        emitVEdge(rtl, h - rbl, 0.f, true,  ringL);
        emitVEdge(rtr, h - rbr, w,   false, ringR);
    } else {
        // 4 dis duz kenar da koselerle ayni AaOut + fwidth AA ile cizilir (0 kose basamagi, 0 ic overdraw)
        float edgeT = std::min(AaOut, h * 0.5f);
        float edgeB = std::min(AaOut, h * 0.5f);
        float edgeL = std::min(AaOut, w * 0.5f);
        float edgeR = std::min(AaOut, w * 0.5f);

        emitHEdge(rtl, w - rtr, 0.f, true,  edgeT, true);
        emitHEdge(rbl, w - rbr, h,   false, edgeB, true);
        emitVEdge(std::max(rtl, edgeT), h - std::max(rbl, edgeB), 0.f, true,  edgeL, true);
        emitVEdge(std::max(rtr, edgeT), h - std::max(rbr, edgeB), w,   false, edgeR, true);

        // Disjoint ic dolgu (texture sample yok): ust serit, orta govde, alt serit
        float topH = std::max(std::max(rtl, rtr), edgeT);
        float botH = std::max(std::max(rbl, rbr), edgeB);
        if (topH > edgeT) {
            emitSolidQuad(rtl, edgeT, w - rtl - rtr, topH - edgeT);
            if (rtl < topH && rtl > edgeL) emitSolidQuad(edgeL, std::max(rtl, edgeT), rtl - edgeL, topH - std::max(rtl, edgeT));
            if (rtr < topH && rtr > edgeR) emitSolidQuad(w - rtr, std::max(rtr, edgeT), rtr - edgeR, topH - std::max(rtr, edgeT));
        }
        if (h - topH - botH > 0.f && w > edgeL + edgeR) {
            emitSolidQuad(edgeL, topH, w - edgeL - edgeR, h - topH - botH);
        }
        if (botH > edgeB) {
            emitSolidQuad(rbl, h - botH, w - rbl - rbr, botH - edgeB);
            if (rbl < botH && rbl > edgeL) emitSolidQuad(edgeL, h - botH, rbl - edgeL, botH - std::max(rbl, edgeB));
            if (rbr < botH && rbr > edgeR) emitSolidQuad(w - rbr, h - botH, rbr - edgeR, botH - std::max(rbr, edgeB));
        }
    }
}

void Renderer::emitBoxShadow(
    const UiShader* shader, const PiecesRef& prFallback,
    const Mat4& world, float w, float h,
    const float radii[4], float offX, float offY, float blur, const Color& color, bool cutInner)
{
    if (w <= 0.f || h <= 0.f || !color.visible()) return;
    const PiecesRef pr = selectPieces(prFallback);
    float b = std::max(blur, 1.f);
    float r = std::max(std::max(std::max(radii[0], radii[1]), std::max(radii[2], radii[3])), 2.f);
    r = std::min(r, std::min(w, h) * 0.5f);
    float ext = r + b;

    const float sbx = pr.ox + UiPieces::kShadowX;
    const float sby = pr.oy + UiPieces::kShadowY;
    const float R = UiPieces::kShadowRadius;
    const float S = UiPieces::kShadowSpread;
    auto SU = [&](float px) { return (sbx + px) / pr.texW; };
    auto SV = [&](float py) { return (sby + py) / pr.texH; };

    float pFar = std::min(static_cast<float>(UiPieces::kShadowSize) - 1.f, (r + b) * (R / std::max(r, 1.f)));
    float smooth = std::clamp((b * (R / std::max(r + b * 0.5f, 1.f))) / S, 0.04f, 0.45f);

    float x0 = offX - b, y0 = offY - b;
    float x1 = offX + w + b, y1 = offY + h + b;
    float cx0 = x0 + ext, cy0 = y0 + ext;
    float cx1 = x1 - ext, cy1 = y1 - ext;
    if (cx1 < cx0) { float mid = 0.5f * (x0 + x1); cx0 = cx1 = mid; ext = mid - x0; }
    if (cy1 < cy0) { float mid = 0.5f * (y0 + y1); cy0 = cy1 = mid; ext = std::min(ext, mid - y0); }

    float cutFxp[4] = {
        w * 0.5f, h * 0.5f,
        UiPieces::packRadiusPair(radii[0], radii[1]),
        UiPieces::packRadiusPair(radii[3], radii[2])
    };
    const float* shFxp = cutInner ? cutFxp : kZeroFxp;
    auto emitShQuad = [&](float qx, float qy, float qw, float qh, float u0, float v0, float u1, float v1, float ux) {
        if (qw <= 0.f || qh <= 0.f) return;
        Color c1Param = cutInner ? Color{qx - w * 0.5f, qy - h * 0.5f, qw, qh} : color;
        pushInstance(shader, BlendMode::Normal, pr.view, world, qx, qy, qw, qh,
                     u0, v0, u1, v1, color, c1Param, ux, 0.5f, 0.f, cutInner ? 1.f : 0.f, shFxp);
    };

    // 4 yumusak kose
    emitShQuad(x0,  y0,  cx0 - x0, cy0 - y0, SU(pFar), SV(pFar), SU(0.f), SV(0.f),  smooth);
    emitShQuad(cx1, y0,  x1 - cx1, cy0 - y0, SU(0.f),  SV(pFar), SU(pFar), SV(0.f), smooth);
    emitShQuad(cx1, cy1, x1 - cx1, y1 - cy1, SU(0.f),  SV(0.f),  SU(pFar), SV(pFar), smooth);
    emitShQuad(x0,  cy1, cx0 - x0, y1 - cy1, SU(pFar), SV(0.f),  SU(0.f),  SV(pFar), smooth);

    // 4 kenar blur seridi
    float u05 = SU(0.5f), v05 = SV(0.5f);
    emitShQuad(cx0, y0,  cx1 - cx0, cy0 - y0, u05, SV(pFar), u05, SV(0.f),  smooth);
    emitShQuad(cx0, cy1, cx1 - cx0, y1 - cy1, u05, SV(0.f),  u05, SV(pFar), smooth);
    emitShQuad(x0,  cy0, cx0 - x0, cy1 - cy0, SU(pFar), v05, SU(0.f),  v05, smooth);
    emitShQuad(cx1, cy0, x1 - cx1, cy1 - cy0, SU(0.f),  v05, SU(pFar), v05, smooth);

    // Merkez duz golge (ShadowOuterOnly aciksa merkez kutu altinda kaldigi icin cizmeye gerek yok!)
    if (!cutInner && cx1 > cx0 && cy1 > cy0) {
        float su0 = (pr.ox + UiPieces::kSolidX + 8.f) / pr.texW;
        float sv0 = (pr.oy + UiPieces::kSolidY + 8.f) / pr.texH;
        emitShQuad(cx0, cy0, cx1 - cx0, cy1 - cy0, su0, sv0, su0, sv0, 0.f);
    }
}

void Renderer::renderTree(const Element* root, const FontTable& fonts, TextureCache& textures, const ModelRenderer* models) {
    if (!root) return;
    _viewPieces.clear();
    auto regPage = [&](const AtlasPageView& pg) {
        if (pg.view.id != SG_INVALID_ID && pg.width > 0 && pg.height > 0 && pg.piecesX >= 0 && pg.piecesY >= 0) {
            _viewPieces[pg.view.id] = {pg.view, static_cast<float>(pg.width), static_cast<float>(pg.height),
                                       static_cast<float>(pg.piecesX), static_cast<float>(pg.piecesY)};
        }
    };
    for (const auto& pg : fonts.pages()) regPage(pg);
    for (const auto& pg : textures.atlasPages()) regPage(pg);
    for (const auto& kv : textures.modulePages())
        for (const auto& pg : kv.second) regPage(pg);

    const MtsdfFont* defFont = fonts.defaultFont();
    PiecesRef pr{};
    if (defFont && defFont->isLoaded() && defFont->gpuView().id != SG_INVALID_ID) {
        pr.view = defFont->gpuView();
        pr.texW = static_cast<float>(defFont->atlasW());
        pr.texH = static_cast<float>(defFont->atlasH());
        pr.ox   = static_cast<float>(defFont->piecesX());
        pr.oy   = static_cast<float>(defFont->piecesY());
        _viewPieces.emplace(pr.view.id, pr);
    } else {
        pr.view = _whiteView;
        pr.texW = static_cast<float>(kFallbackPiecesW);
        pr.texH = static_cast<float>(kFallbackPiecesH);
        pr.ox   = 0.f;
        pr.oy   = 0.f;
    }
    renderElement(root, 1.f, fonts, pr, textures, models);
}

Renderer::PiecesRef Renderer::selectPieces(const PiecesRef& fallback) const {
    if (!_batches.empty()) {
        auto it = _viewPieces.find(_batches.back().view.id);
        if (it != _viewPieces.end()) return it->second;
    }
    return fallback;
}

void Renderer::renderElement(const Element* el, float parentOpacity, const FontTable& fonts, const PiecesRef& pr, TextureCache& textures, const ModelRenderer* models) {
    if (!el || el->isTextNode() || !el->yg) return;
    const auto& st = el->style;
    if (st.displayNone) return;

    float localOp = el->anim.hasEffective ? el->anim.effOpacity : st.opacity;
    float op = parentOpacity * localOp;
    if (op <= 0.001f) return;

    if (_captureBatchStats) {
        _debugElLabel = el->tag;
        if (!el->classes.empty()) {
            for (const auto& c : el->classes) { _debugElLabel += '.'; _debugElLabel += c; }
        } else if (!el->id.empty()) { _debugElLabel += '#'; _debugElLabel += el->id; }
        if (_debugElLabel.size() > 42) _debugElLabel.resize(42);
    }

    // Ekran / clip disindaki alt agaclari aninda ele (0 CPU / 0 GPU!)
    if (!_clipStack.empty()) {
        const auto& cl = _clipStack.back();
        if (el->worldRect.x + el->worldRect.w <= cl.x || el->worldRect.x >= cl.x + cl.w ||
            el->worldRect.y + el->worldRect.h <= cl.y || el->worldRect.y >= cl.y + cl.h)
            return;
    }

    const Mat4& world = el->getWorldMatrix();
    float w = el->layoutWidth();
    float h = el->layoutHeight();

    const UiShader* coreShd = _shaders.getCore();
    const UiShader* bodyShd = st.fxName.empty() ? coreShd : _shaders.getComposed(st.fxName);
    auto blend = static_cast<BlendMode>(st.blendMode);

    // 1) Dis Box Shadow (yarisaydam kutularda ShadowCut varyantiyla kutu ici kesilir)
    Color effShadowCol = el->anim.hasColorTransition ? el->anim.effShadow : st.shadowColor;
    if (effShadowCol.visible() && w > 0.f && h > 0.f) {
        Color sc = effShadowCol; sc.a *= op;
        Color bg0Check = el->anim.hasColorTransition ? el->anim.effBg0 : st.background.c0;
        bool cutInner = !st.background.visible() || (bg0Check.a * op < 0.99f);
        const UiShader* shShd = cutInner ? _shaders.getShadowCut() : coreShd;
        emitBoxShadow(shShd, pr, world, w, h, st.radius, st.shadowOffsetX, st.shadowOffsetY, st.shadowBlur, sc, cutInner);
    }

    // 2) Background Fill (UiPieces disjoint 9-slice + .fx; background-clip: text ise metne akar)
    if (!st.backgroundClipText && st.background.visible() && w > 0.f && h > 0.f) {
        FillStyle bgFill = st.background;
        if (el->anim.hasColorTransition) {
            bgFill.c0 = el->anim.effBg0;
            bgFill.c1 = el->anim.effBg1;
        }
        emitRoundedBox(bodyShd, blend, pr, world, w, h, st.radius, bgFill, op, false, 0, 0, 0, 0, 0.f, st.fxParams);
    }

    // 2b) Ic Golge (box-shadow: inset ...)
    if (st.innerShadowColor.visible() && st.innerShadowBlur > 0.f && w > 0.f && h > 0.f) {
        float b = std::min(st.innerShadowBlur, std::min(w, h) * 0.5f);
        float lim = b * 0.95f;
        float ox = std::clamp(st.innerShadowOffsetX, -lim, lim);
        float oy = std::clamp(st.innerShadowOffsetY, -lim, lim);
        FillStyle isf{};
        isf.type = FillType::Solid;
        isf.c0 = st.innerShadowColor;
        isf.c1 = st.innerShadowColor;
        emitRoundedBox(coreShd, BlendMode::Normal, pr, world, w, h, st.radius, isf, op, false,
                       b + oy, b - ox, b - oy, b + ox, b, kZeroFxp);
    }

    // 3) Image (<img> + .fx; border-radius > 0 ise lazy ImageClip varyantiyla kose kirpar)
    if (el->tag == "img" && !el->resolvedSrc.empty() && w > 0.f && h > 0.f) {
        if (const auto* tex = textures.load(el->resolvedSrc)) {
            float dx = 0.f, dy = 0.f, dw = w, dh = h;
            if (st.imageFit == ImageFit::Contain && tex->width > 0 && tex->height > 0) {
                float ix = w / tex->width, iy = h / tex->height;
                float sc = std::min(ix, iy);
                dw = tex->width * sc;
                dh = tex->height * sc;
                dx = (w - dw) * 0.5f;
                dy = (h - dh) * 0.5f;
            }
            Color tint = {1, 1, 1, op};
            float maxR = std::max(std::max(st.radius[0], st.radius[1]), std::max(st.radius[2], st.radius[3]));
            if (maxR > 0.5f && st.fxName.empty()) {
                float clipFxp[4] = {
                    dw * 0.5f, dh * 0.5f,
                    UiPieces::packRadiusPair(st.radius[0], st.radius[1]),
                    UiPieces::packRadiusPair(st.radius[3], st.radius[2])
                };
                pushInstance(_shaders.getImageClip(), blend, tex->view,
                             world, dx, dy, dw, dh, tex->u0, tex->v0, tex->u1, tex->v1,
                             tint, tint, 0.f, 0.f, 0.f, -1.f, clipFxp);
            } else {
                pushInstance(bodyShd, blend, tex->view,
                             world, dx, dy, dw, dh, tex->u0, tex->v0, tex->u1, tex->v1,
                             tint, tint, 0.f, 0.f, 0.f, -1.f, st.fxParams);
            }
        }
    }

    // 3b) 3D <model-viewer> (offscreen RGBA8+DEPTH pass ile cizilmis glTF 2.0 .glb -> 2D akista tam z-index!)
    if (el->tag == "model-viewer" && models && w > 0.f && h > 0.f) {
        ModelViewResult mv = models->getRenderedView(el);
        if (mv.valid()) {
            Color tint = {1, 1, 1, op};
            float v0 = mv.flipV ? 1.f : 0.f;
            float v1 = mv.flipV ? 0.f : 1.f;
            float maxR = std::max(std::max(st.radius[0], st.radius[1]), std::max(st.radius[2], st.radius[3]));
            if (maxR > 0.5f && st.fxName.empty()) {
                float clipFxp[4] = {
                    w * 0.5f, h * 0.5f,
                    UiPieces::packRadiusPair(st.radius[0], st.radius[1]),
                    UiPieces::packRadiusPair(st.radius[3], st.radius[2])
                };
                pushInstance(_shaders.getImageClip(), blend, mv.view,
                             world, 0.f, 0.f, w, h, 0.f, v0, 1.f, v1,
                             tint, tint, 0.f, 0.f, 0.f, -1.f, clipFxp);
            } else {
                pushInstance(bodyShd, blend, mv.view,
                             world, 0.f, 0.f, w, h, 0.f, v0, 1.f, v1,
                             tint, tint, 0.f, 0.f, 0.f, -1.f, st.fxParams);
            }
        }
    }

    // 4) Border Ring (kenar basina bagimsiz kalinlik + disjoint 4 kose / 4 ince serit -> 0 ic overdraw!)
    float maxBw = std::max(std::max(st.borderWidths[0], st.borderWidths[1]), std::max(st.borderWidths[2], st.borderWidths[3]));
    Color effBorderCol = el->anim.hasColorTransition ? el->anim.effBorder : st.borderColor;
    if (maxBw > 0.f && effBorderCol.visible() && w > 0.f && h > 0.f) {
        FillStyle bf{};
        bf.type = FillType::Solid;
        bf.c0 = effBorderCol;
        bf.c1 = effBorderCol;
        emitRoundedBox(coreShd, BlendMode::Normal, pr, world, w, h, st.radius, bf, op, true,
                       st.borderWidths[0], st.borderWidths[1], st.borderWidths[2], st.borderWidths[3], 0.f, kZeroFxp);
    }

    // 5) Overflow clip (akilli scissor + border-radius > 0 ise anti-aliased rounded-rect SDF clip)
    bool pushedClip = false;
    if (st.clipsChildren() && el->worldRect.w > 0.f && el->worldRect.h > 0.f) {
        float halfMin = std::min(el->worldRect.w, el->worldRect.h) * 0.5f;
        float rTL = std::min(st.radius[0], halfMin);
        float rTR = std::min(st.radius[1], halfMin);
        float rBR = std::min(st.radius[2], halfMin);
        float rBL = std::min(st.radius[3], halfMin);
        float maxR = std::max(std::max(rTL, rTR), std::max(rBR, rBL));

        bool needsScissor = false;
        float cx0 = el->worldRect.x, cy0 = el->worldRect.y;
        float cx1 = cx0 + el->worldRect.w, cy1 = cy0 + el->worldRect.h;
        for (const auto& ch : el->children) {
            if (ch->isTextNode() || ch->style.displayNone) continue;
            bool transformed = ch->anim.hasEffective ||
                               std::fabs(ch->style.rotationDeg) > 0.01f ||
                               std::fabs(ch->style.scaleX - 1.f) > 0.001f ||
                               std::fabs(ch->style.scaleY - 1.f) > 0.001f;
            bool outOfBox = ch->worldRect.x < cx0 - 0.5f || ch->worldRect.y < cy0 - 0.5f ||
                            ch->worldRect.x + ch->worldRect.w > cx1 + 0.5f ||
                            ch->worldRect.y + ch->worldRect.h > cy1 + 0.5f;
            bool touchesCorner = maxR > 0.5f && (
                (ch->worldRect.x < cx0 + maxR && ch->worldRect.y < cy0 + maxR) ||
                (ch->worldRect.x + ch->worldRect.w > cx1 - maxR && ch->worldRect.y < cy0 + maxR) ||
                (ch->worldRect.x + ch->worldRect.w > cx1 - maxR && ch->worldRect.y + ch->worldRect.h > cy1 - maxR) ||
                (ch->worldRect.x < cx0 + maxR && ch->worldRect.y + ch->worldRect.h > cy1 - maxR));
            if (transformed || outOfBox || touchesCorner) {
                needsScissor = true;
                break;
            }
        }
        if (needsScissor) {
            ClipRect cr{};
            cr.x = cx0; cr.y = cy0; cr.w = el->worldRect.w; cr.h = el->worldRect.h;
            if (maxR > 0.5f) {
                cr.hasRound = true;
                cr.roundRect[0] = cx0 + el->worldRect.w * 0.5f;
                cr.roundRect[1] = cy0 + el->worldRect.h * 0.5f;
                cr.roundRect[2] = el->worldRect.w * 0.5f;
                cr.roundRect[3] = el->worldRect.h * 0.5f;
                cr.radii[0] = rTL; cr.radii[1] = rTR; cr.radii[2] = rBR; cr.radii[3] = rBL;
            }
            if (!_clipStack.empty()) {
                const auto& p = _clipStack.back();
                float nx0 = std::max(cr.x, p.x), ny0 = std::max(cr.y, p.y);
                float nx1 = std::min(cr.x + cr.w, p.x + p.w), ny1 = std::min(cr.y + cr.h, p.y + p.h);
                cr.x = nx0; cr.y = ny0;
                cr.w = std::max(0.f, nx1 - nx0);
                cr.h = std::max(0.f, ny1 - ny0);
                if (!cr.hasRound && p.hasRound) {
                    cr.hasRound = true;
                    std::memcpy(cr.roundRect, p.roundRect, sizeof(cr.roundRect));
                    std::memcpy(cr.radii, p.radii, sizeof(cr.radii));
                }
            }
            _clipStack.push_back(cr);
            pushedClip = true;
        }
    }

    // 6) MTSDF Text + <input> metin / placeholder / password maskesi / yanip sonen caret
    if (el->tag == "input") {
        if (const MtsdfFont* font = fonts.resolve(st.fontFamily); font && font->isLoaded()) {
            bool isEmpty = el->inputValue.empty();
            std::string display;
            if (isEmpty) {
                display = el->getAttr("placeholder");
            } else if (el->getAttr("type") == "password") {
                display.assign(el->inputValue.size(), '*');
            } else {
                display = el->inputValue;
            }
            if (!display.empty()) {
                // Gecici olarak textContent uzerinden mevcut cache'li renderText'i kullan
                auto* mutEl = const_cast<Element*>(el);
                std::string prev = std::move(mutEl->textContent);
                mutEl->textContent = std::move(display);
                renderText(el, world, isEmpty ? (op * 0.45f) : op, font, coreShd, blend);
                mutEl->textContent = std::move(prev);
            }
            // Odakliysa yanip sonen 2px caret ciz (gercek advance genisligi; MTSDF padding dahil degil)
            if (el->focused && (static_cast<int>(_timeVec[0] * 2.0f) & 1) == 0) {
                float padL = YGNodeLayoutGetPadding(el->yg, YGEdgeLeft) + YGNodeLayoutGetBorder(el->yg, YGEdgeLeft);
                float padT = YGNodeLayoutGetPadding(el->yg, YGEdgeTop) + YGNodeLayoutGetBorder(el->yg, YGEdgeTop);
                float padB = YGNodeLayoutGetPadding(el->yg, YGEdgeBottom) + YGNodeLayoutGetBorder(el->yg, YGEdgeBottom);
                float caretX = padL;
                if (!isEmpty) {
                    std::string meas = (el->getAttr("type") == "password")
                        ? std::string(el->inputValue.size(), '*')
                        : el->inputValue;
                    float tw = 0.f, th = 0.f;
                    font->measureText(meas, st.fontSize, 1e9f, false, tw, th);
                    caretX = padL + tw + 1.f;
                }
                float caretH = std::max(10.f, std::min(h - padT - padB, st.fontSize * 1.15f));
                float caretY = (h - caretH) * 0.5f;
                Color cc = st.color; cc.a *= op;
                float su0 = (pr.ox + UiPieces::kSolidX + 8.f) / pr.texW;
                float sv0 = (pr.oy + UiPieces::kSolidY + 8.f) / pr.texH;
                pushInstance(coreShd, BlendMode::Normal, pr.view, world, caretX, caretY, 2.f, caretH,
                             su0, sv0, su0, sv0, cc, cc, 0.f, 0.5f, 0.f, 0.f, kZeroFxp);
            }
        }
    } else if (!el->textContent.empty()) {
        if (const MtsdfFont* font = fonts.resolve(st.fontFamily); font && font->isLoaded()) {
            renderText(el, world, op, font, coreShd, blend);
        }
    }

    // 7) Cocuklar (z-index varsa kararli siralama, yoksa 0-alloc dogrudan gez)
    bool hasZ = false;
    for (const auto& ch : el->children)
        if (ch->style.zIndex != 0) { hasZ = true; break; }

    if (hasZ && el->children.size() > 1) {
        std::vector<const Element*> order;
        order.reserve(el->children.size());
        for (const auto& ch : el->children) order.push_back(ch.get());
        std::stable_sort(order.begin(), order.end(),
                         [](const Element* a, const Element* b) { return a->style.zIndex < b->style.zIndex; });
        for (const Element* ch : order)
            renderElement(ch, op, fonts, pr, textures, models);
    } else {
        for (const auto& ch : el->children)
            renderElement(ch.get(), op, fonts, pr, textures, models);
    }

    if (pushedClip)
        _clipStack.pop_back();
}

void Renderer::renderText(const Element* el, const Mat4& world, float opacity, const MtsdfFont* font, const UiShader* shd, BlendMode blend) {
    const auto& st = el->style;
    float fs = st.fontSize;
    float padL = YGNodeLayoutGetPadding(el->yg, YGEdgeLeft) + YGNodeLayoutGetBorder(el->yg, YGEdgeLeft);
    float padT = YGNodeLayoutGetPadding(el->yg, YGEdgeTop) + YGNodeLayoutGetBorder(el->yg, YGEdgeTop);
    float padR = YGNodeLayoutGetPadding(el->yg, YGEdgeRight) + YGNodeLayoutGetBorder(el->yg, YGEdgeRight);
    float padB = YGNodeLayoutGetPadding(el->yg, YGEdgeBottom) + YGNodeLayoutGetBorder(el->yg, YGEdgeBottom);

    float availW = std::max(0.f, el->layoutWidth() - padL - padR);
    float availH = std::max(0.f, el->layoutHeight() - padT - padB);

    // Zero-alloc glyph layout cache: yalniz metin/font/boyut/hizalama degistiginde yeniden pisirilir.
    auto& tc = el->textCache;
    if (tc.font != font || tc.fontSize != fs ||
        std::fabs(tc.padL - padL) > 0.01f || std::fabs(tc.padT - padT) > 0.01f ||
        std::fabs(tc.availW - availW) > 0.01f || std::fabs(tc.availH - availH) > 0.01f ||
        tc.alignH != st.textAlign || tc.alignV != st.textAlignV ||
        tc.wrap != st.textWrap || tc.text != el->textContent)
    {
        tc.font = font;
        tc.fontSize = fs;
        tc.padL = padL; tc.padT = padT;
        tc.availW = availW; tc.availH = availH;
        tc.alignH = st.textAlign; tc.alignV = st.textAlignV;
        tc.wrap = st.textWrap;
        tc.text = el->textContent;
        tc.glyphs.clear();

        static std::vector<TextLine> lines;
        lines.clear();
        font->layoutLines(el->textContent, fs, availW > 0.f ? availW : 1e9f, st.textWrap, lines);
        if (!lines.empty()) {
            float lineH = font->lineHeight() * fs;
            float totalH = static_cast<float>(lines.size()) * lineH;
            float startY = padT;
            if (st.textAlignV == VAlign::Center) startY += (availH - totalH) * 0.5f;
            else if (st.textAlignV == VAlign::Bottom) startY += (availH - totalH);

            tc.glyphs.reserve(el->textContent.size());
            for (size_t li = 0; li < lines.size(); li++) {
                const auto& ln = lines[li];
                float penX = padL;
                if (st.textAlign == TextAlign::Center) penX += (availW - ln.width) * 0.5f;
                else if (st.textAlign == TextAlign::Right) penX += (availW - ln.width);
                float penY = startY + static_cast<float>(li) * lineH;

                size_t i = ln.start;
                while (i < ln.end) {
                    uint32_t cp = MtsdfFont::nextUtf8(el->textContent, i);
                    const GlyphInfo* g = font->findGlyph(cp);
                    if (!g) continue;
                    if (g->hasQuad) {
                        tc.glyphs.push_back({
                            penX + g->planeL * fs,
                            penY + g->planeT * fs,
                            (g->planeR - g->planeL) * fs,
                            (g->planeB - g->planeT) * fs,
                            g->u0, g->v0, g->u1, g->v1,
                            g->page
                        });
                    }
                    penX += g->advance * fs;
                }
            }
        }
    }

    if (tc.glyphs.empty()) return;

    std::string prevLabel;
    if (_captureBatchStats) {
        prevLabel = _debugElLabel;
        _debugElLabel += ":text(" + st.fontFamily + ")";
    }

    auto emitCached = [&](float offX, float offY, const Color& col, float ux, float uy) {
        for (const auto& cg : tc.glyphs) {
            pushInstance(shd, blend, font->gpuView(cg.page),
                         world, cg.x + offX, cg.y + offY, cg.w, cg.h,
                         cg.u0, cg.v0, cg.u1, cg.v1,
                         col, col, ux, uy, 0.f, 0.f, kZeroFxp);
        }
    };

    // game_rd TextSprite.cs / LayoutBox.Text.cs paritesi: Shadow -> Outline -> Fill (ayni font atlasi, 0 ekstra draw call)
    float scale = font->glyphPx() > 0 ? (fs / static_cast<float>(font->glyphPx())) : 1.f;
    float sdfSpread = std::max(2.0f * font->pxRange(), 1.f);
    bool hasStroke = st.textStrokeWidth > 0.f && st.textStrokeColor.visible();
    // 0.18f alt siniri: kucuk fontta buyuk stroke verilse bile MTSDF glyph quad kenarinda kare artefakt olusmaz
    float cOut = hasStroke ? std::clamp(0.5f - st.textStrokeWidth / std::max(scale * sdfSpread, 1e-4f), 0.18f, 0.49f) : 0.f;

    // 1) Shadow (gercek SDF px birimi: pxPerUnit = scale * sdfSpread;
    //    blurNorm <= cShadow - 0.02f garantisi -> d=0 quad kenarinda smoothstep her zaman 0, kare artefakt olmaz)
    if (st.textShadowColor.visible()) {
        Color sc = st.textShadowColor;
        sc.a *= opacity;
        if (st.textShadowBlur > 0.f)
            sc.a /= (1.0f + 0.06f * st.textShadowBlur); // Chrome Gaussian blur tepe yumusama yaklasimi
        float cShadow = hasStroke ? (0.5f + cOut) * 0.5f : 0.5f;
        float maxBlur = std::min(0.45f, std::max(0.01f, cShadow - 0.02f));
        float pxPerUnit = std::max(scale * sdfSpread, 1e-4f);
        float blurNorm = st.textShadowBlur > 0.f
            ? std::clamp((st.textShadowBlur * 0.75f) / pxPerUnit, 0.02f, maxBlur)
            : 0.02f;
        emitCached(st.textShadowOffsetX, st.textShadowOffsetY, sc, blurNorm, -cShadow);
    }

    // 2) Outline (-webkit-text-stroke + paint-order: stroke fill paritesi; USER.y = -cOut -> gercek SDF .a kanali)
    if (hasStroke) {
        Color oc = st.textStrokeColor; oc.a *= opacity;
        emitCached(0.f, 0.f, oc, 0.f, -cOut);
    }

    // 3) Fill (background-clip: text ise st.background gradient'i, degilse st.color)
    if (st.backgroundClipText && st.background.visible()) {
        const auto& bg = st.background;
        const bool isH = (bg.type == FillType::LinearHorizontal);
        const bool isV = (bg.type == FillType::LinearVertical);
        const float gradUw = isH ? 2.f : 0.f;

        float minX = tc.glyphs[0].x, maxX = tc.glyphs[0].x + tc.glyphs[0].w;
        float minY = tc.glyphs[0].y, maxY = tc.glyphs[0].y + tc.glyphs[0].h;
        for (const auto& cg : tc.glyphs) {
            minX = std::min(minX, cg.x); maxX = std::max(maxX, cg.x + cg.w);
            minY = std::min(minY, cg.y); maxY = std::max(maxY, cg.y + cg.h);
        }
        float spanX = std::max(maxX - minX, 1e-3f);
        float spanY = std::max(maxY - minY, 1e-3f);

        auto gradAt = [&](float t) -> Color {
            t = std::clamp(t, 0.f, 1.f);
            Color c = bg.c0;
            if (isH || isV) {
                if (bg.stopCount >= 2) {
                    if (t <= bg.stops[0].pos) c = bg.stops[0].color;
                    else {
                        for (uint8_t i = 0; i + 1 < bg.stopCount; i++) {
                            float p0 = bg.stops[i].pos, p1 = bg.stops[i + 1].pos;
                            if (t <= p1 || i + 2 == bg.stopCount) {
                                float u = (p1 > p0 + 1e-5f) ? std::clamp((t - p0) / (p1 - p0), 0.f, 1.f) : 1.f;
                                c = lerpColor(bg.stops[i].color, bg.stops[i + 1].color, u);
                                break;
                            }
                        }
                    }
                } else {
                    c = lerpColor(bg.c0, bg.c1, t);
                }
            }
            c.a *= opacity;
            return c;
        };

        for (const auto& cg : tc.glyphs) {
            float t0 = isH ? ((cg.x - minX) / spanX) : ((cg.y - minY) / spanY);
            float t1 = isH ? ((cg.x + cg.w - minX) / spanX) : ((cg.y + cg.h - minY) / spanY);
            Color gc0 = gradAt(t0), gc1 = gradAt(t1);
            pushInstance(shd, blend, font->gpuView(cg.page),
                         world, cg.x, cg.y, cg.w, cg.h,
                         cg.u0, cg.v0, cg.u1, cg.v1,
                         gc0, gc1, 0.f, 0.5f, 0.f, gradUw, kZeroFxp);
        }
    } else if (st.color.visible()) {
        Color col = st.color; col.a *= opacity;
        emitCached(0.f, 0.f, col, 0.f, 0.5f);
    }
    if (_captureBatchStats) _debugElLabel = std::move(prevLabel);
}

void Renderer::endFrame() { flush(); }

void Renderer::flush() {
    _lastInstanceCount = static_cast<int>(_instances.size());
    _lastDrawCalls = 0;
    if (_captureBatchStats) {
        size_t cnt = std::min(_lastBatchStats.size(), _batches.size());
        for (size_t i = 0; i < cnt; i++)
            _lastBatchStats[i].instances = _batches[i].instanceCount;
    }
    if (_instances.empty() || _batches.empty()) return;

    sg_range rng{_instances.data(), _instances.size() * sizeof(Instance)};
    sg_update_buffer(_instBuf, &rng);

    Mat4 vp = Mat4::orthoTopLeft(_vpW, _vpH);
    VsUniforms vu{};
    std::memcpy(vu.viewProj, vp.m, sizeof(vu.viewProj));
    sg_range vur{&vu, sizeof(vu)};

    FsUniforms fu{};
    std::memcpy(fu.time, _timeVec, sizeof(fu.time));
    sg_range fur{&fu, sizeof(fu)};

    int fullW = static_cast<int>(_vpW * _dpi);
    int fullH = static_cast<int>(_vpH * _dpi);

    sg_pipeline activePip = {SG_INVALID_ID};
    bool activeRoundClip = false;
    float activeClipRect[4] = {0.f, 0.f, 0.f, 0.f};
    float activeClipRadii[4] = {0.f, 0.f, 0.f, 0.f};

    for (const auto& b : _batches) {
        if (b.instanceCount <= 0) continue;

        sg_pipeline pip = getPipeline(b.shader, b.blend);
        if (pip.id == SG_INVALID_ID) continue;

        bool pipChanged = (pip.id != activePip.id);
        bool clipChanged = (b.hasRoundClip != activeRoundClip) ||
                           (b.hasRoundClip && (std::memcmp(b.clipRect, activeClipRect, sizeof(activeClipRect)) != 0 ||
                                               std::memcmp(b.clipRadii, activeClipRadii, sizeof(activeClipRadii)) != 0));
        if (pipChanged) {
            sg_apply_pipeline(pip);
            sg_apply_uniforms(0, &vur);
            activePip = pip;
        }
        if (pipChanged || clipChanged) {
            if (b.hasRoundClip) {
                std::memcpy(fu.clipRect, b.clipRect, sizeof(fu.clipRect));
                std::memcpy(fu.clipRadii, b.clipRadii, sizeof(fu.clipRadii));
            } else {
                std::memset(fu.clipRect, 0, sizeof(fu.clipRect));
                std::memset(fu.clipRadii, 0, sizeof(fu.clipRadii));
            }
            sg_apply_uniforms(1, &fur);
            activeRoundClip = b.hasRoundClip;
            std::memcpy(activeClipRect, fu.clipRect, sizeof(activeClipRect));
            std::memcpy(activeClipRadii, fu.clipRadii, sizeof(activeClipRadii));
        }

        if (b.hasScissor) sg_apply_scissor_rect(b.sx, b.sy, b.sw, b.sh, true);
        else sg_apply_scissor_rect(0, 0, fullW, fullH, true);

        sg_bindings bind{};
        bind.vertex_buffers[0] = _quadVbuf;
        bind.vertex_buffers[1] = _instBuf;
        bind.vertex_buffer_offsets[1] = b.firstInstance * static_cast<int>(sizeof(Instance));
        bind.index_buffer = _quadIbuf;
        bind.views[0] = b.view;
        bind.samplers[0] = _smp;
        sg_apply_bindings(&bind);
        sg_draw(0, 6, b.instanceCount);
        _lastDrawCalls++;
    }
    sg_apply_scissor_rect(0, 0, fullW, fullH, true);
}

} // namespace dc
