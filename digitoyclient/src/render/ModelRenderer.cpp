#define _CRT_SECURE_NO_WARNINGS
#include "render/ModelRenderer.h"
#include "dom/Node.h"
#include "pak/PakArchive.h"
#include "render/Shader.h"

#define MLOG(...) ((void)0)

#define CGLTF_IMPLEMENTATION
#include "cgltf.h"
#include "stb_image.h"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>

namespace fs = std::filesystem;

namespace dc {

namespace {

struct ModelVsUniforms {
    float mvp[16];
    float model[16];
};

struct ModelFsUniforms {
    float baseColor[4];
    float lightDir[4]; // xyz = normalized dir, w = rim strength
    float camPos[4];
};

void mat4Identity(float m[16]) {
    std::memset(m, 0, 64);
    m[0] = m[5] = m[10] = m[15] = 1.f;
}

void mat4Mul(const float a[16], const float b[16], float out[16]) {
    float r[16];
    for (int c = 0; c < 4; c++) {
        for (int row = 0; row < 4; row++) {
            r[c * 4 + row] =
                a[0 * 4 + row] * b[c * 4 + 0] +
                a[1 * 4 + row] * b[c * 4 + 1] +
                a[2 * 4 + row] * b[c * 4 + 2] +
                a[3 * 4 + row] * b[c * 4 + 3];
        }
    }
    std::memcpy(out, r, 64);
}

void mat4Perspective(float fovDeg, float aspect, float zn, float zf, float out[16]) {
    std::memset(out, 0, 64);
    float f = 1.f / std::tan(fovDeg * 0.5f * 0.0174532925f);
    out[0] = f / std::max(aspect, 0.01f);
    out[5] = f;
    out[10] = (zf + zn) / (zn - zf);
    out[11] = -1.f;
    out[14] = (2.f * zf * zn) / (zn - zf);
}

void mat4LookAt(const float eye[3], const float target[3], const float up[3], float out[16]) {
    float fx = target[0] - eye[0], fy = target[1] - eye[1], fz = target[2] - eye[2];
    float fl = std::sqrt(fx * fx + fy * fy + fz * fz);
    if (fl > 1e-6f) { fx /= fl; fy /= fl; fz /= fl; }
    float sx = fy * up[2] - fz * up[1];
    float sy = fz * up[0] - fx * up[2];
    float sz = fx * up[1] - fy * up[0];
    float sl = std::sqrt(sx * sx + sy * sy + sz * sz);
    if (sl > 1e-6f) { sx /= sl; sy /= sl; sz /= sl; }
    float ux = sy * fz - sz * fy;
    float uy = sz * fx - sx * fz;
    float uz = sx * fy - sy * fx;

    mat4Identity(out);
    out[0] = sx;  out[4] = sy;  out[8]  = sz;
    out[1] = ux;  out[5] = uy;  out[9]  = uz;
    out[2] = -fx; out[6] = -fy; out[10] = -fz;
    out[12] = -(sx * eye[0] + sy * eye[1] + sz * eye[2]);
    out[13] = -(ux * eye[0] + uy * eye[1] + uz * eye[2]);
    out[14] =  (fx * eye[0] + fy * eye[1] + fz * eye[2]);
}

void mat4RotY(float rad, float out[16]) {
    mat4Identity(out);
    float c = std::cos(rad), s = std::sin(rad);
    out[0] = c; out[8] = s;
    out[2] = -s; out[10] = c;
}

void mat4RotX(float rad, float out[16]) {
    mat4Identity(out);
    float c = std::cos(rad), s = std::sin(rad);
    out[5] = c; out[9] = -s;
    out[6] = s; out[10] = c;
}

void mat4ScaleTranslate(float sc, float tx, float ty, float tz, float out[16]) {
    mat4Identity(out);
    out[0] = sc; out[5] = sc; out[10] = sc;
    out[12] = tx; out[13] = ty; out[14] = tz;
}

} // namespace

ModelRenderer::~ModelRenderer() { shutdown(); }

bool ModelRenderer::init() {
    if (_pip.id != SG_INVALID_ID) return true;

    uint32_t whitePx = 0xFFFFFFFFu;
    sg_image_desc wid{};
    wid.width = 1; wid.height = 1;
    wid.pixel_format = SG_PIXELFORMAT_RGBA8;
    wid.data.mip_levels[0].ptr = &whitePx;
    wid.data.mip_levels[0].size = 4;
    _whiteImg = sg_make_image(&wid);
    sg_view_desc wvd{};
    wvd.texture.image = _whiteImg;
    _whiteView = sg_make_view(&wvd);

    sg_sampler_desc sd{};
    sd.min_filter = SG_FILTER_LINEAR;
    sd.mag_filter = SG_FILTER_LINEAR;
    sd.wrap_u = SG_WRAP_REPEAT;
    sd.wrap_v = SG_WRAP_REPEAT;
    _smp = sg_make_sampler(&sd);

    ShaderBackend backend = ShaderLibrary::activeBackend();
    std::string vs, fs;
    if (backend == ShaderBackend::MetalMsl) {
        vs =
            "#include <metal_stdlib>\nusing namespace metal;\n"
            "struct vs_in { float3 pos [[attribute(0)]]; float3 nrm [[attribute(1)]]; float2 uv [[attribute(2)]]; };\n"
            "struct vs_out { float4 pos [[position]]; float3 wnrm; float3 wpos; float2 uv; };\n"
            "struct vs_u { float4x4 u_mvp; float4x4 u_model; };\n"
            "vertex vs_out vs_main(vs_in in [[stage_in]], constant vs_u& u [[buffer(0)]]) {\n"
            "  vs_out o;\n"
            "  o.pos = u.u_mvp * float4(in.pos, 1.0);\n"
            "  o.wpos = (u.u_model * float4(in.pos, 1.0)).xyz;\n"
            "  o.wnrm = normalize((u.u_model * float4(in.nrm, 0.0)).xyz);\n"
            "  o.uv = in.uv;\n"
            "  return o;\n"
            "}\n";
        fs =
            "#include <metal_stdlib>\nusing namespace metal;\n"
            "struct fs_in { float3 wnrm; float3 wpos; float2 uv; };\n"
            "struct fs_u { float4 u_baseColor; float4 u_lightDir; float4 u_camPos; };\n"
            "fragment float4 fs_main(fs_in in [[stage_in]], texture2d<float> u_tex [[texture(0)]], sampler u_smp [[sampler(0)]], constant fs_u& u [[buffer(1)]]) {\n"
            "  float4 base = u_tex.sample(u_smp, in.uv) * u.u_baseColor;\n"
            "  float3 N = normalize(in.wnrm);\n"
            "  float3 L = normalize(u.u_lightDir.xyz);\n"
            "  float3 V = normalize(u.u_camPos.xyz - in.wpos);\n"
            "  float ndl = max(dot(N, L), 0.0);\n"
            "  float hemi = 0.35 + 0.30 * (N.y * 0.5 + 0.5);\n"
            "  float3 H = normalize(L + V);\n"
            "  float spec = pow(max(dot(N, H), 0.0), 28.0) * 0.55;\n"
            "  float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * u.u_lightDir.w;\n"
            "  float3 col = base.rgb * (hemi + ndl * 0.78) + float3(1.0, 0.96, 0.85) * (spec + rim);\n"
            "  return float4(col, base.a);\n"
            "}\n";
    } else {
        const char* hdr = (backend == ShaderBackend::Gles300)
            ? "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\n"
            : "#version 410\n";
        const char* vsHdr = (backend == ShaderBackend::Gles300)
            ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
            : "#version 410\n";
        vs = std::string(vsHdr) +
            "layout(location=0) in vec3 a_pos;\n"
            "layout(location=1) in vec3 a_nrm;\n"
            "layout(location=2) in vec2 a_uv;\n"
            "uniform mat4 u_mvp;\n"
            "uniform mat4 u_model;\n"
            "out vec3 v_wnrm;\n"
            "out vec3 v_wpos;\n"
            "out vec2 v_uv;\n"
            "void main() {\n"
            "  gl_Position = u_mvp * vec4(a_pos, 1.0);\n"
            "  v_wpos = (u_model * vec4(a_pos, 1.0)).xyz;\n"
            "  v_wnrm = normalize((u_model * vec4(a_nrm, 0.0)).xyz);\n"
            "  v_uv = a_uv;\n"
            "}\n";
        fs = std::string(hdr) +
            "uniform sampler2D u_tex;\n"
            "uniform vec4 u_baseColor;\n"
            "uniform vec4 u_lightDir;\n"
            "uniform vec4 u_camPos;\n"
            "in vec3 v_wnrm;\n"
            "in vec3 v_wpos;\n"
            "in vec2 v_uv;\n"
            "out vec4 frag_color;\n"
            "void main() {\n"
            "  vec4 base = texture(u_tex, v_uv) * u_baseColor;\n"
            "  vec3 N = normalize(v_wnrm);\n"
            "  vec3 L = normalize(u_lightDir.xyz);\n"
            "  vec3 V = normalize(u_camPos.xyz - v_wpos);\n"
            "  float ndl = max(dot(N, L), 0.0);\n"
            "  float hemi = 0.35 + 0.30 * (N.y * 0.5 + 0.5);\n"
            "  vec3 H = normalize(L + V);\n"
            "  float spec = pow(max(dot(N, H), 0.0), 28.0) * 0.55;\n"
            "  float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * u_lightDir.w;\n"
            "  vec3 col = base.rgb * (hemi + ndl * 0.78) + vec3(1.0, 0.96, 0.85) * (spec + rim);\n"
            "  frag_color = vec4(col, base.a);\n"
            "}\n";
    }

    sg_shader_desc shd{};
    shd.vertex_func.source = vs.c_str();
    shd.fragment_func.source = fs.c_str();
    if (backend == ShaderBackend::MetalMsl) {
        shd.vertex_func.entry = "vs_main";
        shd.fragment_func.entry = "fs_main";
    }
    shd.uniform_blocks[0].stage = SG_SHADERSTAGE_VERTEX;
    shd.uniform_blocks[0].size = sizeof(ModelVsUniforms);
    shd.uniform_blocks[0].glsl_uniforms[0] = {SG_UNIFORMTYPE_MAT4, 0, "u_mvp"};
    shd.uniform_blocks[0].glsl_uniforms[1] = {SG_UNIFORMTYPE_MAT4, 0, "u_model"};

    shd.uniform_blocks[1].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.uniform_blocks[1].size = sizeof(ModelFsUniforms);
    shd.uniform_blocks[1].glsl_uniforms[0] = {SG_UNIFORMTYPE_FLOAT4, 0, "u_baseColor"};
    shd.uniform_blocks[1].glsl_uniforms[1] = {SG_UNIFORMTYPE_FLOAT4, 0, "u_lightDir"};
    shd.uniform_blocks[1].glsl_uniforms[2] = {SG_UNIFORMTYPE_FLOAT4, 0, "u_camPos"};

    shd.views[0].texture.stage = SG_SHADERSTAGE_FRAGMENT;
    shd.samplers[0].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.texture_sampler_pairs[0].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.texture_sampler_pairs[0].view_slot = 0;
    shd.texture_sampler_pairs[0].sampler_slot = 0;
    shd.texture_sampler_pairs[0].glsl_name = "u_tex";

    _shader = sg_make_shader(&shd);
    MLOG("init shader=%u state=%d", _shader.id, (int)sg_query_shader_state(_shader));
    if (_shader.id == SG_INVALID_ID) return false;

    sg_pipeline_desc pd{};
    pd.shader = _shader;
    pd.index_type = SG_INDEXTYPE_UINT32;
    pd.layout.attrs[0] = {0, offsetof(ModelVertex, px), SG_VERTEXFORMAT_FLOAT3};
    pd.layout.attrs[1] = {0, offsetof(ModelVertex, nx), SG_VERTEXFORMAT_FLOAT3};
    pd.layout.attrs[2] = {0, offsetof(ModelVertex, u),  SG_VERTEXFORMAT_FLOAT2};
    pd.depth.pixel_format = SG_PIXELFORMAT_DEPTH;
    pd.depth.compare = SG_COMPAREFUNC_LESS_EQUAL;
    pd.depth.write_enabled = true;
    pd.cull_mode = SG_CULLMODE_BACK;
    pd.face_winding = SG_FACEWINDING_CCW;
    pd.colors[0].pixel_format = SG_PIXELFORMAT_RGBA8;
    pd.sample_count = 1;
    _pip = sg_make_pipeline(&pd);
    MLOG("init pip=%u state=%d", _pip.id, (int)sg_query_pipeline_state(_pip));
    return _pip.id != SG_INVALID_ID;
}

void ModelRenderer::destroyTarget(OffscreenTarget& t) {
    if (t.texView.id != SG_INVALID_ID) { sg_destroy_view(t.texView); t.texView = {SG_INVALID_ID}; }
    if (t.colorAtt.id != SG_INVALID_ID) { sg_destroy_view(t.colorAtt); t.colorAtt = {SG_INVALID_ID}; }
    if (t.depthAtt.id != SG_INVALID_ID) { sg_destroy_view(t.depthAtt); t.depthAtt = {SG_INVALID_ID}; }
    if (t.colorImg.id != SG_INVALID_ID) { sg_destroy_image(t.colorImg); t.colorImg = {SG_INVALID_ID}; }
    if (t.depthImg.id != SG_INVALID_ID) { sg_destroy_image(t.depthImg); t.depthImg = {SG_INVALID_ID}; }
    t.width = t.height = 0;
}

void ModelRenderer::shutdown() {
    for (auto& kv : _targets) destroyTarget(kv.second);
    _targets.clear();
    _frameResults.clear();
    for (auto& kv : _models) {
        for (auto& m : kv.second.meshes) {
            if (m.vbuf.id != SG_INVALID_ID) sg_destroy_buffer(m.vbuf);
            if (m.ibuf.id != SG_INVALID_ID) sg_destroy_buffer(m.ibuf);
            if (m.texView.id != SG_INVALID_ID) sg_destroy_view(m.texView);
            if (m.texImg.id != SG_INVALID_ID) sg_destroy_image(m.texImg);
        }
    }
    _models.clear();
    if (_pip.id != SG_INVALID_ID) { sg_destroy_pipeline(_pip); _pip = {SG_INVALID_ID}; }
    if (_shader.id != SG_INVALID_ID) { sg_destroy_shader(_shader); _shader = {SG_INVALID_ID}; }
    if (_smp.id != SG_INVALID_ID) { sg_destroy_sampler(_smp); _smp = {SG_INVALID_ID}; }
    if (_whiteView.id != SG_INVALID_ID) { sg_destroy_view(_whiteView); _whiteView = {SG_INVALID_ID}; }
    if (_whiteImg.id != SG_INVALID_ID) { sg_destroy_image(_whiteImg); _whiteImg = {SG_INVALID_ID}; }
}

bool ModelRenderer::testParseGlb(const uint8_t* data, size_t size, int& outVerts, int& outIndices) {
    outVerts = outIndices = 0;
    cgltf_options opts{};
    cgltf_data* g = nullptr;
    if (cgltf_parse(&opts, data, size, &g) != cgltf_result_success) return false;
    bool ok = (cgltf_load_buffers(&opts, g, "") == cgltf_result_success);
    if (ok) {
        for (cgltf_size mi = 0; mi < g->meshes_count; mi++) {
            for (cgltf_size pi = 0; pi < g->meshes[mi].primitives_count; pi++) {
                const auto& pr = g->meshes[mi].primitives[pi];
                for (cgltf_size ai = 0; ai < pr.attributes_count; ai++) {
                    if (pr.attributes[ai].type == cgltf_attribute_type_position)
                        outVerts += static_cast<int>(pr.attributes[ai].data->count);
                }
                if (pr.indices) outIndices += static_cast<int>(pr.indices->count);
            }
        }
    }
    cgltf_free(g);
    return ok && outVerts > 0;
}

const LoadedModel* ModelRenderer::loadModel(const std::string& path) {
    if (path.empty()) return nullptr;
    std::string key = PakArchive::normalizePath(path);
    auto it = _models.find(key);
    if (it != _models.end())
        return it->second.valid() ? &it->second : nullptr;

    LoadedModel lm{};
    std::vector<uint8_t> raw;
    if (AssetVfs::instance().readBytes(path, raw) && !raw.empty()) {
        cgltf_options opts{};
        cgltf_data* g = nullptr;
        if (cgltf_parse(&opts, raw.data(), raw.size(), &g) == cgltf_result_success) {
            if (cgltf_load_buffers(&opts, g, path.c_str()) == cgltf_result_success) {
                float minP[3] = {1e9f, 1e9f, 1e9f}, maxP[3] = {-1e9f, -1e9f, -1e9f};
                for (cgltf_size mi = 0; mi < g->meshes_count; mi++) {
                    const auto& mesh = g->meshes[mi];
                    for (cgltf_size pi = 0; pi < mesh.primitives_count; pi++) {
                        const auto& pr = mesh.primitives[pi];
                        const cgltf_accessor* posAcc = nullptr;
                        const cgltf_accessor* nrmAcc = nullptr;
                        const cgltf_accessor* uvAcc = nullptr;
                        for (cgltf_size ai = 0; ai < pr.attributes_count; ai++) {
                            if (pr.attributes[ai].type == cgltf_attribute_type_position) posAcc = pr.attributes[ai].data;
                            else if (pr.attributes[ai].type == cgltf_attribute_type_normal) nrmAcc = pr.attributes[ai].data;
                            else if (pr.attributes[ai].type == cgltf_attribute_type_texcoord && pr.attributes[ai].index == 0) uvAcc = pr.attributes[ai].data;
                        }
                        if (!posAcc || posAcc->count == 0) continue;

                        std::vector<ModelVertex> verts(posAcc->count);
                        for (cgltf_size vi = 0; vi < posAcc->count; vi++) {
                            float p[3] = {0, 0, 0}, n[3] = {0, 1, 0}, uv[2] = {0, 0};
                            cgltf_accessor_read_float(posAcc, vi, p, 3);
                            if (nrmAcc) cgltf_accessor_read_float(nrmAcc, vi, n, 3);
                            if (uvAcc) cgltf_accessor_read_float(uvAcc, vi, uv, 2);
                            verts[vi] = {p[0], p[1], p[2], n[0], n[1], n[2], uv[0], uv[1]};
                            for (int k = 0; k < 3; k++) {
                                minP[k] = std::min(minP[k], p[k]);
                                maxP[k] = std::max(maxP[k], p[k]);
                            }
                        }

                        std::vector<uint32_t> indices;
                        if (pr.indices) {
                            indices.resize(pr.indices->count);
                            for (cgltf_size ii = 0; ii < pr.indices->count; ii++)
                                indices[ii] = static_cast<uint32_t>(cgltf_accessor_read_index(pr.indices, ii));
                        } else {
                            indices.resize(verts.size());
                            for (size_t ii = 0; ii < verts.size(); ii++) indices[ii] = static_cast<uint32_t>(ii);
                        }

                        ModelMesh mm{};
                        sg_buffer_desc vbd{};
                        vbd.usage.vertex_buffer = true; vbd.usage.immutable = true;
                        vbd.data.ptr = verts.data(); vbd.data.size = verts.size() * sizeof(ModelVertex);
                        mm.vbuf = sg_make_buffer(&vbd);

                        sg_buffer_desc ibd{};
                        ibd.usage.index_buffer = true; ibd.usage.immutable = true;
                        ibd.data.ptr = indices.data(); ibd.data.size = indices.size() * sizeof(uint32_t);
                        mm.ibuf = sg_make_buffer(&ibd);
                        mm.indexCount = static_cast<int>(indices.size());

                        if (pr.material && pr.material->has_pbr_metallic_roughness) {
                            const auto& pbr = pr.material->pbr_metallic_roughness;
                            std::memcpy(mm.baseColor, pbr.base_color_factor, 16);
                            if (pbr.base_color_texture.texture && pbr.base_color_texture.texture->image) {
                                const auto* img = pbr.base_color_texture.texture->image;
                                if (img->buffer_view && img->buffer_view->buffer && img->buffer_view->buffer->data) {
                                    const uint8_t* ptr = static_cast<const uint8_t*>(img->buffer_view->buffer->data) + img->buffer_view->offset;
                                    int tw = 0, th = 0, tc = 0;
                                    unsigned char* px = stbi_load_from_memory(ptr, static_cast<int>(img->buffer_view->size), &tw, &th, &tc, 4);
                                    if (px) {
                                        sg_image_desc tid{};
                                        tid.width = tw; tid.height = th; tid.pixel_format = SG_PIXELFORMAT_RGBA8;
                                        tid.data.mip_levels[0].ptr = px; tid.data.mip_levels[0].size = static_cast<size_t>(tw) * th * 4;
                                        mm.texImg = sg_make_image(&tid);
                                        sg_view_desc tvd{}; tvd.texture.image = mm.texImg;
                                        mm.texView = sg_make_view(&tvd);
                                        stbi_image_free(px);
                                    }
                                }
                            }
                        }
                        lm.meshes.push_back(mm);
                    }
                }
                if (!lm.meshes.empty()) {
                    for (int k = 0; k < 3; k++) lm.center[k] = 0.5f * (minP[k] + maxP[k]);
                    float ext = std::max(maxP[0] - minP[0], std::max(maxP[1] - minP[1], maxP[2] - minP[2]));
                    lm.normScale = ext > 1e-4f ? (1.8f / ext) : 1.f;
                }
            }
            cgltf_free(g);
        }
    }

    auto [ins, _] = _models.emplace(key, std::move(lm));
    MLOG("loadModel path=%s rawBytes=%zu meshes=%zu", path.c_str(), raw.size(), ins->second.meshes.size());
    return ins->second.valid() ? &ins->second : nullptr;
}

ModelRenderer::OffscreenTarget& ModelRenderer::ensureTarget(const Element* el, int w, int h) {
    w = std::clamp(w, 32, 1024);
    h = std::clamp(h, 32, 1024);
    auto& t = _targets[el];
    if (t.width == w && t.height == h && t.colorImg.id != SG_INVALID_ID)
        return t;
    destroyTarget(t);

    sg_image_desc cid{};
    cid.usage.color_attachment = true;
    cid.width = w; cid.height = h;
    cid.pixel_format = SG_PIXELFORMAT_RGBA8;
    cid.sample_count = 1;
    t.colorImg = sg_make_image(&cid);

    sg_image_desc did{};
    did.usage.depth_stencil_attachment = true;
    did.width = w; did.height = h;
    did.pixel_format = SG_PIXELFORMAT_DEPTH;
    did.sample_count = 1;
    t.depthImg = sg_make_image(&did);

    sg_view_desc cvd{}; cvd.color_attachment.image = t.colorImg;
    t.colorAtt = sg_make_view(&cvd);
    sg_view_desc dvd{}; dvd.depth_stencil_attachment.image = t.depthImg;
    t.depthAtt = sg_make_view(&dvd);
    sg_view_desc tvd{}; tvd.texture.image = t.colorImg;
    t.texView = sg_make_view(&tvd);
    t.width = w; t.height = h;
    MLOG("ensureTarget %dx%d color=%d depth=%d", w, h, (int)sg_query_image_state(t.colorImg), (int)sg_query_image_state(t.depthImg));
    return t;
}

void ModelRenderer::renderElementModel(const Element* el, const std::string& baseDir, float dpiScale, float timeSec) {
    if (!el || el->isTextNode() || el->style.displayNone) return;
    if (el->tag == "model-viewer") {
        std::string src = el->getAttr("src");
        float lw = el->layoutWidth(), lh = el->layoutHeight();
        if (!src.empty() && lw > 1.f && lh > 1.f) {
            if (_pip.id == SG_INVALID_ID) init();
            fs::path full = baseDir.empty() ? fs::path(src) : (fs::path(baseDir) / src).lexically_normal();
            if (const LoadedModel* lm = loadModel(full.string())) {
                int pw = static_cast<int>(std::round(lw * dpiScale));
                int ph = static_cast<int>(std::round(lh * dpiScale));
                auto& rt = ensureTarget(el, pw, ph);

                float rotYDeg = 0.f, rotXDeg = 0.f, camDist = 3.5f, fov = 38.f;
                if (el->attrs.count("auto-rotate")) rotYDeg = timeSec * 42.f;
                std::string ry = el->getAttr("rotation-y");
                if (!ry.empty()) rotYDeg += std::strtof(ry.c_str(), nullptr);
                std::string rx = el->getAttr("rotation-x");
                if (!rx.empty()) rotXDeg += std::strtof(rx.c_str(), nullptr);
                std::string cd = el->getAttr("camera-distance");
                if (!cd.empty()) camDist = std::clamp(std::strtof(cd.c_str(), nullptr), 1.2f, 20.f);

                float proj[16], view[16], vp[16], mNorm[16], mRotY[16], mRotX[16], mRot[16], model[16], mvp[16];
                mat4Perspective(fov, static_cast<float>(rt.width) / static_cast<float>(rt.height), 0.1f, 50.f, proj);
                float eye[3] = {0.f, 0.35f, camDist};
                float tgt[3] = {0.f, 0.f, 0.f};
                float up[3]  = {0.f, 1.f, 0.f};
                mat4LookAt(eye, tgt, up, view);
                mat4Mul(proj, view, vp);

                mat4ScaleTranslate(lm->normScale,
                                   -lm->center[0] * lm->normScale,
                                   -lm->center[1] * lm->normScale,
                                   -lm->center[2] * lm->normScale, mNorm);
                mat4RotY(rotYDeg * 0.0174532925f, mRotY);
                mat4RotX(rotXDeg * 0.0174532925f, mRotX);
                mat4Mul(mRotY, mRotX, mRot);
                mat4Mul(mRot, mNorm, model);
                mat4Mul(vp, model, mvp);

                sg_pass pass{};
                pass.action.colors[0].load_action = SG_LOADACTION_CLEAR;
                pass.action.colors[0].clear_value = {0.f, 0.f, 0.f, 0.f};
                pass.action.depth.load_action = SG_LOADACTION_CLEAR;
                pass.action.depth.clear_value = 1.0f;
                pass.attachments.colors[0] = rt.colorAtt;
                pass.attachments.depth_stencil = rt.depthAtt;

                sg_begin_pass(&pass);
                sg_apply_pipeline(_pip);

                ModelVsUniforms vu{};
                std::memcpy(vu.mvp, mvp, 64);
                std::memcpy(vu.model, model, 64);
                sg_apply_uniforms(0, sg_range{&vu, sizeof(vu)});

                for (const auto& mesh : lm->meshes) {
                    ModelFsUniforms fu{};
                    std::memcpy(fu.baseColor, mesh.baseColor, 16);
                    fu.lightDir[0] = 0.55f; fu.lightDir[1] = 0.85f; fu.lightDir[2] = 0.65f; fu.lightDir[3] = 0.42f;
                    fu.camPos[0] = eye[0]; fu.camPos[1] = eye[1]; fu.camPos[2] = eye[2]; fu.camPos[3] = 1.f;
                    sg_apply_uniforms(1, sg_range{&fu, sizeof(fu)});

                    sg_bindings bind{};
                    bind.vertex_buffers[0] = mesh.vbuf;
                    bind.index_buffer = mesh.ibuf;
                    bind.views[0] = (mesh.texView.id != SG_INVALID_ID) ? mesh.texView : _whiteView;
                    bind.samplers[0] = _smp;
                    sg_apply_bindings(&bind);
                    sg_draw(0, mesh.indexCount, 1);
                }

                sg_end_pass();

                bool flipV = (ShaderLibrary::activeBackend() != ShaderBackend::MetalMsl);
                _frameResults[el] = {rt.texView, rt.width, rt.height, flipV};
            }
        }
    }
    for (const auto& ch : el->children)
        renderElementModel(ch.get(), baseDir, dpiScale, timeSec);
}

void ModelRenderer::renderModelsInTree(const Element* root, const std::string& baseDir, float dpiScale, float timeSec) {
    _frameResults.clear();
    if (!root) return;
    renderElementModel(root, baseDir, dpiScale, timeSec);
}

ModelViewResult ModelRenderer::getRenderedView(const Element* el) const {
    auto it = _frameResults.find(el);
    return it != _frameResults.end() ? it->second : ModelViewResult{};
}

} // namespace dc
