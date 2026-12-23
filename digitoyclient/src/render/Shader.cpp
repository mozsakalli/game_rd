#include "render/Shader.h"
#include "render/UiPieces.h"
#include "pak/PakArchive.h"

#include <algorithm>
#include <cctype>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <sstream>

namespace fs = std::filesystem;

namespace dc {

namespace {

struct VsUniforms {
    float viewProj[16];
};

struct FsUniforms {
    float time[4];      // x=sn, y=dt, z=sn, w=frame
    float clipRect[4];  // cx, cy, halfW, halfH (halfW<=0 -> rounded clip kapali)
    float clipRadii[4]; // rTL, rTR, rBR, rBL
};

std::string toLower(std::string s) {
    for (char& c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

} // namespace

ShaderLibrary::~ShaderLibrary() { shutdown(); }

ShaderBackend ShaderLibrary::activeBackend() {
#if defined(SOKOL_METAL) || defined(__APPLE__)
    return ShaderBackend::MetalMsl;
#elif defined(SOKOL_GLES3)
    return ShaderBackend::Gles300;
#else
    return ShaderBackend::GlCore410;
#endif
}

void ShaderLibrary::generateSources(ShaderBackend backend, const std::string& fxBody, std::string& outVs, std::string& outFs, const char* customCoreBody) {
    const bool hasFx = !fxBody.empty();
    const char* coreBody = customCoreBody ? customCoreBody : UiPieces::fragmentBody();

    if (backend == ShaderBackend::MetalMsl) {
        outVs =
            "#include <metal_stdlib>\n"
            "using namespace metal;\n"
            "struct vs_in {\n"
            "  float2 a_corner [[attribute(0)]];\n"
            "  float4 a_m0     [[attribute(1)]];\n"
            "  float4 a_m1     [[attribute(2)]];\n"
            "  float4 a_m2     [[attribute(3)]];\n"
            "  float4 a_m3     [[attribute(4)]];\n"
            "  float4 a_uvrect [[attribute(5)]];\n"
            "  float4 a_c0     [[attribute(6)]];\n"
            "  float4 a_c1     [[attribute(7)]];\n"
            "  float4 a_user      [[attribute(8)]];\n"
            "  float4 a_fxp       [[attribute(9)]];\n"
            "  float4 a_localrect [[attribute(10)]];\n"
            "};\n"
            "struct vs_out {\n"
            "  float4 pos     [[position]];\n"
            "  float2 v_uv    [[user(locn0)]];\n"
            "  float2 v_local [[user(locn1)]];\n"
            "  float4 v_col   [[user(locn2)]];\n"
            "  float4 v_c1    [[user(locn3)]];\n"
            "  float4 v_user  [[user(locn4)]];\n"
            "  float4 v_fxp   [[user(locn5)]];\n"
            "  float2 v_world [[user(locn6)]];\n"
            "};\n"
            "struct vs_uniforms { float4x4 u_viewProj; };\n"
            "vertex vs_out vs_main(vs_in in [[stage_in]], constant vs_uniforms& ub [[buffer(0)]]) {\n"
            "  vs_out out;\n"
            "  float4x4 model = float4x4(in.a_m0, in.a_m1, in.a_m2, in.a_m3);\n"
            "  float4 wp = model * float4(in.a_corner, 0.0, 1.0);\n"
            "  out.pos = ub.u_viewProj * wp;\n"
            "  out.v_world = wp.xy;\n"
            "  out.v_uv = in.a_uvrect.xy + in.a_corner * in.a_uvrect.zw;\n"
            "  out.v_local = in.a_localrect.xy + in.a_corner * in.a_localrect.zw;\n"
            "  float gt = (in.a_user.w > 1.5) ? in.a_corner.x : ((in.a_user.w > 0.5 || in.a_user.w < -0.5) ? 0.0 : in.a_corner.y);\n"
            "  out.v_col = mix(in.a_c0, in.a_c1, gt);\n"
            "  out.v_c1 = in.a_c1;\n"
            "  out.v_user = in.a_user;\n"
            "  out.v_fxp = in.a_fxp;\n"
            "  return out;\n"
            "}\n";

        std::string fs;
        fs += "#include <metal_stdlib>\nusing namespace metal;\n";
        fs += "#define VEC2 float2\n#define VEC3 float3\n#define VEC4 float4\n#define FLOAT float\n#define HFLOAT float\n#define HVEC4 float4\n";
        fs += "#define SAMPLE(t, uv) t.sample(u_smp, uv)\n";
        fs += "#define TEXSIZE(t) float2(t.get_width(), t.get_height())\n";
        fs += "#define FWIDTH(x) fwidth(x)\n#define SATURATE(x) saturate(x)\n";
        fs += "#define DFDX(x) dfdx(x)\n#define DFDY(x) dfdy(x)\n#define ATAN2(y, x) atan2(y, x)\n";
        fs += "#define TEX_PARAM texture2d<float> u_tex, sampler u_smp\n";
        fs += coreBody;
        if (hasFx) {
            fs += "#define fx(a, b) fx_impl(a, b, float4 FXP, float4 TIME)\n";
            fs += fxBody;
            fs += "\n#undef fx\n";
        }
        fs +=
            "struct fs_in {\n"
            "  float2 v_uv    [[user(locn0)]];\n"
            "  float2 v_local [[user(locn1)]];\n"
            "  float4 v_col   [[user(locn2)]];\n"
            "  float4 v_c1    [[user(locn3), flat]];\n"
            "  float4 v_user  [[user(locn4), flat]];\n"
            "  float4 v_fxp   [[user(locn5), flat]];\n"
            "  float2 v_world [[user(locn6)]];\n"
            "};\n"
            "struct fs_uniforms { float4 u_time; float4 u_clipRect; float4 u_clipRadii; };\n"
            "fragment float4 fs_main(fs_in in [[stage_in]],\n"
            "    texture2d<float> u_tex [[texture(0)]], sampler u_smp [[sampler(0)]],\n"
            "    constant fs_uniforms& fu [[buffer(1)]]) {\n"
            "  float4 col = ui_core(in.v_uv, in.v_local, in.v_col, in.v_c1, in.v_user, in.v_fxp, u_tex, u_smp);\n";
        if (hasFx)
            fs += "  if (col.a > 0.001) col = fx_impl(col, in.v_local, in.v_fxp, fu.u_time);\n";
        fs +=
            "  if (fu.u_clipRect.z > 0.0) {\n"
            "    float2 cp = in.v_world - fu.u_clipRect.xy;\n"
            "    float cr = (cp.x > 0.0) ? ((cp.y > 0.0) ? fu.u_clipRadii.z : fu.u_clipRadii.y)\n"
            "                            : ((cp.y > 0.0) ? fu.u_clipRadii.w : fu.u_clipRadii.x);\n"
            "    float2 cq = abs(cp) - (fu.u_clipRect.zw - float2(cr, cr));\n"
            "    float cd = length(max(cq, float2(0.0, 0.0))) + min(max(cq.x, cq.y), 0.0) - cr;\n"
            "    col.a *= 1.0 - smoothstep(-0.5, 0.5, cd);\n"
            "  }\n"
            "  return col;\n}\n";
        outFs = std::move(fs);
        return;
    }

    // GLSL 410 Core (Windows/Linux) veya GLSL 300 ES (Android/WebGL2)
    // Mobilde (Mali/Adreno) fragment mediump FP16 2x hizli; vertex + atlas UV highp kalir.
    const char* vsHdr = (backend == ShaderBackend::Gles300)
        ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
        : "#version 410\n";
    const char* fsHdr = (backend == ShaderBackend::Gles300)
        ? "#version 300 es\nprecision mediump float;\nprecision mediump int;\nprecision mediump sampler2D;\n"
        : "#version 410\n";
    const char* uvPrec = (backend == ShaderBackend::Gles300) ? "highp " : "";

    outVs = std::string(vsHdr) +
        "layout(location=0) in vec2 a_corner;\n"
        "layout(location=1) in vec4 a_m0;\n"
        "layout(location=2) in vec4 a_m1;\n"
        "layout(location=3) in vec4 a_m2;\n"
        "layout(location=4) in vec4 a_m3;\n"
        "layout(location=5) in vec4 a_uvrect;\n"
        "layout(location=6) in vec4 a_c0;\n"
        "layout(location=7) in vec4 a_c1;\n"
        "layout(location=8) in vec4 a_user;\n"
        "layout(location=9) in vec4 a_fxp;\n"
        "layout(location=10) in vec4 a_localrect;\n"
        "uniform mat4 u_viewProj;\n"
        "out " + uvPrec + "vec2 v_uv;\n"
        "out vec2 v_local;\n"
        "out vec4 v_col;\n"
        "flat out vec4 v_c1;\n"
        "flat out vec4 v_user;\n"
        "flat out " + uvPrec + "vec4 v_fxp;\n"
        "out " + uvPrec + "vec2 v_world;\n"
        "void main() {\n"
        "  mat4 model = mat4(a_m0, a_m1, a_m2, a_m3);\n"
        "  vec4 wp = model * vec4(a_corner, 0.0, 1.0);\n"
        "  gl_Position = u_viewProj * wp;\n"
        "  v_world = wp.xy;\n"
        "  v_uv = a_uvrect.xy + a_corner * a_uvrect.zw;\n"
        "  v_local = a_localrect.xy + a_corner * a_localrect.zw;\n"
        "  float gt = (a_user.w > 1.5) ? a_corner.x : ((a_user.w > 0.5 || a_user.w < -0.5) ? 0.0 : a_corner.y);\n"
        "  v_col = mix(a_c0, a_c1, gt);\n"
        "  v_c1 = a_c1;\n"
        "  v_user = a_user;\n"
        "  v_fxp = a_fxp;\n"
        "}\n";

    std::string fs = fsHdr;
    fs += "uniform sampler2D u_tex;\n";
    fs += std::string("uniform ") + uvPrec + "vec4 u_time;\n";
    fs += std::string("uniform ") + uvPrec + "vec4 u_clipRect;\n";
    fs += std::string("uniform ") + uvPrec + "vec4 u_clipRadii;\n";
    fs += std::string("in ") + uvPrec + "vec2 v_uv;\n"
        "in vec2 v_local;\n"
        "in vec4 v_col;\n"
        "flat in vec4 v_c1;\n"
        "flat in vec4 v_user;\n"
        "flat in " + uvPrec + "vec4 v_fxp;\n"
        "in " + uvPrec + "vec2 v_world;\n"
        "out vec4 frag_color;\n"
        "#define VEC2 vec2\n#define VEC3 vec3\n#define VEC4 vec4\n#define FLOAT float\n"
        "#define HFLOAT " + uvPrec + "float\n"
        "#define HVEC4 " + uvPrec + "vec4\n"
        "#define SAMPLE(t, uv) texture(t, uv)\n"
        "#define TEXSIZE(t) vec2(textureSize(t, 0))\n"
        "#define FWIDTH(x) fwidth(x)\n#define SATURATE(x) clamp(x, 0.0, 1.0)\n"
        "#define DFDX(x) dFdx(x)\n#define DFDY(x) dFdy(x)\n#define ATAN2(y, x) atan(y, x)\n"
        "#define TEX_PARAM int _unused_tex\n";
    if (hasFx)
        fs += "#define FXP v_fxp\n#define TIME u_time\n";
    fs += coreBody;
    if (hasFx) {
        // Mobilde TIME.z 32s sonrasi fp16 mediump'de adim atlar -> .fx govdesinde FLOAT highp
        if (backend == ShaderBackend::Gles300)
            fs += "#undef FLOAT\n#define FLOAT highp float\n";
        fs += fxBody;
        fs += "\n";
    }
    fs +=
        "void main() {\n"
        "  vec4 col = ui_core(v_uv, v_local, v_col, v_c1, v_user, v_fxp, 0);\n";
    if (hasFx)
        fs += "  if (col.a > 0.001) col = fx(col, v_local);\n";
    fs +=
        "  if (u_clipRect.z > 0.0) {\n"
        "    " + std::string(uvPrec) + "vec2 cp = v_world - u_clipRect.xy;\n"
        "    " + std::string(uvPrec) + "float cr = (cp.x > 0.0) ? ((cp.y > 0.0) ? u_clipRadii.z : u_clipRadii.y)\n"
        "                                                       : ((cp.y > 0.0) ? u_clipRadii.w : u_clipRadii.x);\n"
        "    " + std::string(uvPrec) + "vec2 cq = abs(cp) - (u_clipRect.zw - vec2(cr, cr));\n"
        "    " + std::string(uvPrec) + "float cd = length(max(cq, vec2(0.0, 0.0))) + min(max(cq.x, cq.y), 0.0) - cr;\n"
        "    col.a *= 1.0 - smoothstep(-0.5, 0.5, cd);\n"
        "  }\n"
        "  frag_color = col;\n}\n";
    outFs = std::move(fs);
}

UiShader ShaderLibrary::compileShader(const std::string& fxBody, const char* customCoreBody) {
    UiShader s{};
    s.hasFx = !fxBody.empty();

    std::string vs, fs;
    generateSources(activeBackend(), fxBody, vs, fs, customCoreBody);

    sg_shader_desc shd{};
    shd.vertex_func.source = vs.c_str();
    shd.fragment_func.source = fs.c_str();
    if (activeBackend() == ShaderBackend::MetalMsl) {
        shd.vertex_func.entry = "vs_main";
        shd.fragment_func.entry = "fs_main";
    }

    shd.uniform_blocks[0].stage = SG_SHADERSTAGE_VERTEX;
    shd.uniform_blocks[0].size = sizeof(VsUniforms);
    shd.uniform_blocks[0].glsl_uniforms[0].type = SG_UNIFORMTYPE_MAT4;
    shd.uniform_blocks[0].glsl_uniforms[0].glsl_name = "u_viewProj";

    shd.uniform_blocks[1].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.uniform_blocks[1].size = sizeof(FsUniforms);
    shd.uniform_blocks[1].glsl_uniforms[0].type = SG_UNIFORMTYPE_FLOAT4;
    shd.uniform_blocks[1].glsl_uniforms[0].glsl_name = "u_time";
    shd.uniform_blocks[1].glsl_uniforms[1].type = SG_UNIFORMTYPE_FLOAT4;
    shd.uniform_blocks[1].glsl_uniforms[1].glsl_name = "u_clipRect";
    shd.uniform_blocks[1].glsl_uniforms[2].type = SG_UNIFORMTYPE_FLOAT4;
    shd.uniform_blocks[1].glsl_uniforms[2].glsl_name = "u_clipRadii";

    shd.views[0].texture.stage = SG_SHADERSTAGE_FRAGMENT;
    shd.samplers[0].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.texture_sampler_pairs[0].stage = SG_SHADERSTAGE_FRAGMENT;
    shd.texture_sampler_pairs[0].view_slot = 0;
    shd.texture_sampler_pairs[0].sampler_slot = 0;
    shd.texture_sampler_pairs[0].glsl_name = "u_tex";

    s.handle = sg_make_shader(&shd);
    if (s.handle.id != SG_INVALID_ID)
        s.id = _nextId++;
    return s;
}

bool ShaderLibrary::init() {
    if (_core.valid()) return true;
    _core = compileShader("");
    return _core.valid();
}

void ShaderLibrary::shutdown() {
    if (_core.valid()) {
        sg_destroy_shader(_core.handle);
        _core = {};
    }
    if (_imageClip.valid()) {
        sg_destroy_shader(_imageClip.handle);
        _imageClip = {};
    }
    if (_shadowCut.valid()) {
        sg_destroy_shader(_shadowCut.handle);
        _shadowCut = {};
    }
    for (auto& kv : _composed) {
        if (kv.second.valid())
            sg_destroy_shader(kv.second.handle);
    }
    _composed.clear();
    _fxBodies.clear();
}

const UiShader* ShaderLibrary::getImageClip() {
    if (!_imageClip.valid())
        _imageClip = compileShader("", UiPieces::imageClipFragmentBody());
    return _imageClip.valid() ? &_imageClip : getCore();
}

const UiShader* ShaderLibrary::getShadowCut() {
    if (!_shadowCut.valid())
        _shadowCut = compileShader("", UiPieces::shadowCutFragmentBody());
    return _shadowCut.valid() ? &_shadowCut : getCore();
}

void ShaderLibrary::registerEffect(const std::string& name, const std::string& fxBody) {
    std::string key = toLower(name);
    _fxBodies[key] = fxBody;
    auto it = _composed.find(key);
    if (it != _composed.end()) {
        if (it->second.valid()) sg_destroy_shader(it->second.handle);
        _composed.erase(it);
    }
}

bool ShaderLibrary::loadEffectsFromDir(const std::string& dirPath) {
    auto files = AssetVfs::instance().listDir(dirPath, ".fx");
    bool any = false;
    for (const auto& fp : files) {
        std::string body = AssetVfs::instance().readText(fp);
        if (body.empty()) continue;
        registerEffect(fs::path(fp).stem().string(), body);
        any = true;
    }
    return any;
}

const UiShader* ShaderLibrary::getCore() {
    if (!_core.valid()) init();
    return _core.valid() ? &_core : nullptr;
}

const UiShader* ShaderLibrary::getComposed(const std::string& effectName) {
    if (effectName.empty()) return getCore();
    std::string key = toLower(effectName);
    auto it = _composed.find(key);
    if (it != _composed.end())
        return it->second.valid() ? &it->second : getCore();

    auto bit = _fxBodies.find(key);
    if (bit == _fxBodies.end())
        return getCore();

    UiShader compiled = compileShader(bit->second);
    if (!compiled.valid()) {
        std::fprintf(stderr, "[shader] Failed to compose effect '%s', falling back to core\n", key.c_str());
        return getCore();
    }
    auto [ins, _] = _composed.emplace(key, compiled);
    return &ins->second;
}

} // namespace dc
