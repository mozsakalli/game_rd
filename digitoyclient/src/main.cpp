#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#ifndef SOKOL_GLCORE
#define SOKOL_GLCORE
#endif
#elif defined(__APPLE__)
#ifndef SOKOL_METAL
#define SOKOL_METAL
#endif
#else
#ifndef SOKOL_GLES3
#define SOKOL_GLES3
#endif
#endif

#include "sokol_gfx.h"
#if !defined(__ANDROID__)
#include "sokol_app.h"
#include "sokol_glue.h"
#endif
#include "sokol_log.h"
#include "sokol_time.h"

#include <yoga/Yoga.h>
#include "msdfgen.h"

#include "quickjs.h"
#include "stb_image.h"
#include "dom/CssEngine.h"
#include "dom/HtmlParser.h"
#include "dom/Node.h"
#include "js/AudioBindings.h"
#include "js/DomBindings.h"
#include "js/JsRuntime.h"
#include "js/NetBindings.h"
#include "pak/PakArchive.h"
#include "pak/PakBuilder.h"
#include "platform/de_device_key.h"
#include "platform/de_fs.h"
#include "platform/de_music.h"
#include "platform/de_net.h"
#include "render/ModelRenderer.h"
#include "render/MtsdfFont.h"
#include "render/Renderer.h"
#include "render/TextureCache.h"
#include "render/UiPieces.h"
#include "style/AnimEngine.h"

#if defined(__ANDROID__)
#include <jni.h>
#include <android/asset_manager.h>
#include <android/asset_manager_jni.h>
#include <android/log.h>
#endif

namespace fs = std::filesystem;

namespace {

dc::JsRuntime g_js;
dc::ParsedDocument g_doc;
dc::CssEngine g_css;
dc::FontTable g_fonts;
dc::TextureCache g_textures;
dc::ModelRenderer g_models;
dc::Renderer g_renderer;
dc::PakArchive g_pak;
std::unordered_map<std::string, std::unique_ptr<dc::PakArchive>> g_modulePaks;
#if defined(__ANDROID__)
AAsset* g_androidPakAsset = nullptr;
#endif

uint64_t g_startTicks = 0;
uint64_t g_lastTicks = 0;
uint32_t g_frameIdx = 0;
sg_pass_action g_passAction{};
std::string g_entryPath;
std::string g_dataRoot;
std::string g_windowTitle = "DigitoyClient";
int g_windowW = 1280;
int g_windowH = 720;
fs::path g_baseDir;
fs::path g_currentPage;
std::vector<fs::path> g_history;
std::string g_pendingNavUrl;
bool g_pendingNavBack = false;
bool g_watchEnabled = false;
uint64_t g_lastWatchCheckTicks = 0;
uint64_t g_lastWatchSig = 0;
uint64_t g_lastCssWatchSig = 0;

// Dev --watch hot-reload: .html/.js/.fx dosya mtime toplami (<0.05ms, tam reload tetikler)
uint64_t computeWatchSignature(const fs::path& dir) {
    if (dir.empty() || !fs::exists(dir)) return 0;
    uint64_t h = 1469598103934665603ULL;
    std::error_code ec;
    for (const auto& e : fs::recursive_directory_iterator(dir, ec)) {
        if (!e.is_regular_file(ec)) continue;
        std::string ext = e.path().extension().string();
        if (ext != ".html" && ext != ".htm" && ext != ".js" && ext != ".mjs" && ext != ".fx")
            continue;
        auto ft = e.last_write_time(ec).time_since_epoch().count();
        h ^= static_cast<uint64_t>(ft);
        h *= 1099511628211ULL;
    }
    return h;
}

// Dev --watch CSS hot-swap: tum <link> stylesheet'lerin (../common/ dahil) mtime toplami
uint64_t computeCssWatchSignature() {
    if (g_baseDir.empty()) return 0;
    uint64_t h = 1469598103934665603ULL;
    std::error_code ec;
    for (const auto& href : g_doc.stylesheetHrefs) {
        fs::path cp = (g_baseDir / href).lexically_normal();
        if (!fs::is_regular_file(cp, ec)) continue;
        auto ft = fs::last_write_time(cp, ec).time_since_epoch().count();
        h ^= static_cast<uint64_t>(ft);
        h *= 1099511628211ULL;
    }
    return h;
}

dc::Element* g_hovered = nullptr;
dc::Element* g_pressed = nullptr;
dc::Element* g_focusedInput = nullptr;
bool g_styleDirty = true;

bool isElementInTree(dc::Element* root, dc::Element* target);
JSValue jsDigitoyInflateRaw(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv);

#if defined(__ANDROID__)
JavaVM* g_androidVm = nullptr;
jclass g_mainActCls = nullptr;
jmethodID g_jmShowKb = nullptr;
jmethodID g_jmHideKb = nullptr;
jmethodID g_jmCopyText = nullptr;
jmethodID g_jmReadClip = nullptr;

void androidShowKeyboard(const std::string& val, const std::string& ph, const std::string& type,
                         const std::string& enterHint, const std::string& submitLabel, int maxLen) {
    if (!g_androidVm || !g_mainActCls || !g_jmShowKb) return;
    JNIEnv* env = nullptr;
    if (g_androidVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) return;
    jstring jVal = env->NewStringUTF(val.c_str());
    jstring jPh  = env->NewStringUTF(ph.c_str());
    jstring jTp  = env->NewStringUTF(type.c_str());
    jstring jEh  = env->NewStringUTF(enterHint.c_str());
    jstring jLbl = env->NewStringUTF(submitLabel.c_str());
    env->CallStaticVoidMethod(g_mainActCls, g_jmShowKb, jVal, jPh, jTp, jEh, jLbl, static_cast<jint>(maxLen));
    env->DeleteLocalRef(jVal); env->DeleteLocalRef(jPh); env->DeleteLocalRef(jTp);
    env->DeleteLocalRef(jEh);  env->DeleteLocalRef(jLbl);
    if (env->ExceptionCheck()) env->ExceptionClear();
}

void androidHideKeyboard() {
    if (!g_androidVm || !g_mainActCls || !g_jmHideKb) return;
    JNIEnv* env = nullptr;
    if (g_androidVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) return;
    env->CallStaticVoidMethod(g_mainActCls, g_jmHideKb);
    if (env->ExceptionCheck()) env->ExceptionClear();
}

void androidCopyText(const std::string& text) {
    if (!g_androidVm || !g_mainActCls || !g_jmCopyText) return;
    JNIEnv* env = nullptr;
    if (g_androidVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) return;
    jstring jText = env->NewStringUTF(text.c_str());
    env->CallStaticVoidMethod(g_mainActCls, g_jmCopyText, jText);
    env->DeleteLocalRef(jText);
    if (env->ExceptionCheck()) env->ExceptionClear();
}

std::string androidReadClipboardText() {
    if (!g_androidVm || !g_mainActCls || !g_jmReadClip) return {};
    JNIEnv* env = nullptr;
    if (g_androidVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) return {};
    auto jRes = static_cast<jstring>(env->CallStaticObjectMethod(g_mainActCls, g_jmReadClip));
    if (env->ExceptionCheck()) { env->ExceptionClear(); return {}; }
    if (!jRes) return {};
    const char* utf = env->GetStringUTFChars(jRes, nullptr);
    std::string out = utf ? utf : "";
    if (utf) env->ReleaseStringUTFChars(jRes, utf);
    env->DeleteLocalRef(jRes);
    return out;
}
#endif

void blurInput() {
    if (!g_focusedInput) return;
    dc::Element* prev = g_focusedInput;
    g_focusedInput = nullptr;
    if (isElementInTree(g_doc.root.get(), prev)) {
        prev->focused = false;
        prev->markStyleDirty(false);
        g_styleDirty = true;
        if (g_js.ctx()) dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), prev, "blur");
    }
#if defined(__ANDROID__)
    androidHideKeyboard();
#endif
}

void focusInput(dc::Element* el) {
    if (!el || el->tag != "input") { blurInput(); return; }
    if (g_focusedInput == el) return;
    blurInput();
    g_focusedInput = el;
    el->focused = true;
    el->markStyleDirty(false);
    g_styleDirty = true;
    if (g_js.ctx()) dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), el, "focus");
#if defined(__ANDROID__)
    std::string type = el->getAttr("type");
    if (type.empty()) type = "text";
    std::string eh = el->getAttr("enterkeyhint");
    if (eh.empty()) eh = "done";
    std::string lbl = el->getAttr("data-submit-label");
    if (lbl.empty()) lbl = el->getAttr("data-done-label");
    if (lbl.empty()) lbl = (eh == "send") ? "Send" : (eh == "search" ? "Search" : "OK");
    int maxLen = 0;
    std::string ml = el->getAttr("maxlength");
    if (!ml.empty()) maxLen = std::atoi(ml.c_str());
    androidShowKeyboard(el->inputValue, el->getAttr("placeholder"), type, eh, lbl, maxLen);
#endif
}

void appendUtf8Char(std::string& dst, uint32_t cp) {
    if (cp < 0x80) dst.push_back(static_cast<char>(cp));
    else if (cp < 0x800) {
        dst.push_back(static_cast<char>(0xC0 | (cp >> 6)));
        dst.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp < 0x10000) {
        dst.push_back(static_cast<char>(0xE0 | (cp >> 12)));
        dst.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        dst.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else {
        dst.push_back(static_cast<char>(0xF0 | (cp >> 18)));
        dst.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        dst.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        dst.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

void popUtf8Char(std::string& s) {
    while (!s.empty()) {
        unsigned char c = static_cast<unsigned char>(s.back());
        s.pop_back();
        if ((c & 0xC0) != 0x80) break; // UTF-8 continuation byte degilse dur
    }
}

// W3C CSS: :hover / :active yalniz yaprak dugume degil, kok'e kadar tum ata zincirine uygulanir.
void updatePseudoChain(dc::Element* root, dc::Element*& prevLeaf, dc::Element* newLeaf, bool dc::Element::* flag, bool& dirtyFlag) {
    if (prevLeaf == newLeaf) return;
    auto inChain = [](dc::Element* leaf, dc::Element* target) {
        for (auto* p = leaf; p; p = p->parent)
            if (p == target) return true;
        return false;
    };
    auto inTree = [](dc::Element* r, dc::Element* target) {
        if (!r || !target) return false;
        for (auto* p = target; p; p = p->parent)
            if (p == r) return true;
        return false;
    };
    if (prevLeaf && inTree(root, prevLeaf)) {
        for (auto* p = prevLeaf; p; p = p->parent) {
            if (!inChain(newLeaf, p) && (p->*flag)) {
                p->*flag = false;
                p->markStyleDirty(false);
                dirtyFlag = true;
            }
        }
    }
    for (auto* p = newLeaf; p; p = p->parent) {
        if (!(p->*flag)) {
            p->*flag = true;
            p->markStyleDirty(false);
            dirtyFlag = true;
        }
    }
    prevLeaf = newLeaf;
}

// W3C DOM: click olayi pointerdown ve pointerup hedeflerinin en yakin ortak atasinda (LCA) tetiklenir.
dc::Element* lowestCommonAncestor(dc::Element* a, dc::Element* b) {
    if (!a || !b) return nullptr;
    for (auto* pa = a; pa; pa = pa->parent) {
        for (auto* pb = b; pb; pb = pb->parent)
            if (pa == pb) return pa;
    }
    return nullptr;
}
bool g_hasActiveAnims = true;
bool g_scrollSyncNeeded = false;
dc::Element* g_scrollTarget = nullptr;
dc::Element* g_momentumTarget = nullptr;
bool g_scrollDragging = false;
float g_scrollDownX = 0.f, g_scrollDownY = 0.f;
float g_scrollLastX = 0.f, g_scrollLastY = 0.f;
uint64_t g_scrollLastTicks = 0;

// Yukaridan asagiya arama: target silinmis olsa bile asla dereference etmez (0 use-after-free).
bool isElementInTree(dc::Element* root, dc::Element* target) {
    if (!root || !target) return false;
    if (root == target) return true;
    for (const auto& ch : root->children) {
        if (isElementInTree(ch.get(), target)) return true;
    }
    return false;
}

dc::Element* findScrollableAncestor(dc::Element* leaf) {
    for (auto* p = leaf; p; p = p->parent) {
        if (p->maxScrollY() > 0.5f || p->maxScrollX() > 0.5f)
            return p;
    }
    return nullptr;
}
float g_lastLogicalW = -1.f;
float g_lastLogicalH = -1.f;
double g_profJsMs = 0.0, g_profCssMs = 0.0, g_profYogaMs = 0.0, g_profTrMs = 0.0, g_profRenderMs = 0.0;

#if defined(__ANDROID__)
int g_androidW = 1280;
int g_androidH = 720;
float g_androidDpi = 1.f;
AAssetManager* g_androidAssets = nullptr;
std::string g_androidFilesDir;
#endif

// FitProjection: siyah bar olmadan designW x designH garantisi (genis ekranda yatay, 4:3'te dikey genisler).
void computeFitViewport(float rawW, float rawH, float designW, float designH, float& outScale, float& outLogicalW, float& outLogicalH) {
    if (designW > 0.f && designH > 0.f && rawW > 0.f && rawH > 0.f) {
        outScale = std::min(rawW / designW, rawH / designH);
        outLogicalW = rawW / outScale;
        outLogicalH = rawH / outScale;
    } else {
        outScale = 1.f;
        outLogicalW = rawW;
        outLogicalH = rawH;
    }
}

std::string readTextFile(const fs::path& p) {
    return dc::AssetVfs::instance().readText(p.string());
}

#if defined(__ANDROID__)
// APK assets/ altindaki demo dosyalarini internalDataPath/demo altina cikarir (std::ifstream + ES Modules icin).
void extractAndroidAssetSubdir(AAssetManager* mgr, const char* sub, const fs::path& dstRoot) {
    AAssetDir* dir = AAssetManager_openDir(mgr, sub);
    if (!dir) return;
    fs::path outDir = (sub && sub[0]) ? (dstRoot / sub) : dstRoot;
    std::error_code ec;
    fs::create_directories(outDir, ec);
    const char* name = nullptr;
    while ((name = AAssetDir_getNextFileName(dir)) != nullptr) {
        std::string assetPath = (sub && sub[0]) ? (std::string(sub) + "/" + name) : std::string(name);
        AAsset* asset = AAssetManager_open(mgr, assetPath.c_str(), AASSET_MODE_STREAMING);
        if (!asset) continue;
        fs::path dstFile = outDir / name;
        std::ofstream out(dstFile, std::ios::binary);
        if (out) {
            char buf[16384];
            int n = 0;
            while ((n = AAsset_read(asset, buf, sizeof(buf))) > 0)
                out.write(buf, n);
        }
        AAsset_close(asset);
    }
    AAssetDir_close(dir);
}

fs::path prepareAndroidAssets() {
    if (!g_androidAssets || g_androidFilesDir.empty()) return {};
    fs::path appRoot = fs::path(g_androidFilesDir) / "app";
    static const char* kSubdirs[] = { "", "fonts", "effects", "models", "assets", "dist" };
    for (const char* sub : kSubdirs)
        extractAndroidAssetSubdir(g_androidAssets, sub, appRoot);
    return appRoot;
}
#endif

void prepareMeasureTree(dc::Element* el) {
    if (!el) return;
    float iw = 0.f, ih = 0.f;
    if (el->tag == "img") {
        std::string src = el->getAttr("src");
        if (!src.empty()) {
            fs::path full = (g_baseDir / src).lexically_normal();
            el->resolvedSrc = full.string();
            if (const auto* tex = g_textures.load(el->resolvedSrc)) {
                iw = static_cast<float>(tex->width);
                ih = static_cast<float>(tex->height);
            }
        }
    }
    el->setMeasureContext(g_fonts.resolve(el->style.fontFamily), iw, ih);
    for (auto& ch : el->children)
        prepareMeasureTree(ch.get());
}

bool syncMeasureFonts(dc::Element* el) {
    if (!el || el->isTextNode()) return false;
    bool changed = false;
    if (el->tag == "img") {
        std::string src = el->getAttr("src");
        std::string nextResolved = src.empty() ? std::string{} : (g_baseDir / src).lexically_normal().string();
        if (nextResolved != el->resolvedSrc) {
            el->resolvedSrc = std::move(nextResolved);
            float iw = 0.f, ih = 0.f;
            if (!el->resolvedSrc.empty()) {
                if (const auto* tex = g_textures.load(el->resolvedSrc)) {
                    iw = static_cast<float>(tex->width);
                    ih = static_cast<float>(tex->height);
                }
            }
            el->setMeasureContext(el->measureFont(), iw, ih);
            changed = true;
        }
    }
    if (!el->textContent.empty()) {
        auto* resolved = g_fonts.resolve(el->style.fontFamily);
        if (resolved != el->measureFont()) {
            el->setMeasureContext(resolved, el->intrinsicW, el->intrinsicH);
            changed = true;
        }
    }
    for (auto& ch : el->children)
        if (syncMeasureFonts(ch.get())) changed = true;
    return changed;
}

bool loadHtmlDocument(const fs::path& htmlPath) {
    std::string html = readTextFile(htmlPath);
    if (html.empty()) {
        std::fprintf(stderr, "[doc] Cannot read HTML: %s\n", htmlPath.string().c_str());
        return false;
    }
    g_baseDir = htmlPath.parent_path();
    g_textures.setBaseDir(g_baseDir.string());
    dc::AudioBindings::setBaseDir(g_js.ctx(), g_baseDir.string());
    g_doc = dc::HtmlParser::parse(html);
    g_css.clear();

    for (const auto& href : g_doc.stylesheetHrefs) {
        fs::path cp = (g_baseDir / href).lexically_normal();
        std::string css = readTextFile(cp);
        if (!css.empty()) g_css.addStylesheet(css, cp.parent_path().string());
        else std::fprintf(stderr, "[css] Stylesheet not found: %s\n", cp.string().c_str());
    }
    for (const auto& inl : g_doc.inlineStyles)
        g_css.addStylesheet(inl, g_baseDir.string());

    // Unified Paged Atlas:
    // - .pak modunda atlases/ui.datl zaten onInit'te yuklendi.
    // - Dev (klasor) modunda .cache/ui.datl (hash-cache'li: font + sprite + UiPieces) otomatik yuklenir ->
    //   Windows dev ile Android .pak %100 ayni GPU atlas ve draw call profiliyle calisir!
    bool unifiedLoaded = !g_textures.atlasPages().empty();
    if (!g_pak.isOpen() && !unifiedLoaded) {
        std::string devAtlasPath;
        if (dc::PakBuilder::ensureDevAtlas(htmlPath.string(), devAtlasPath))
            unifiedLoaded = g_textures.loadUnifiedAtlasFromVfs(devAtlasPath, g_fonts);
    }

    if (!unifiedLoaded && !g_css.fontFaces().empty()) {
        std::vector<std::pair<std::string, std::string>> famPaths;
        famPaths.reserve(g_css.fontFaces().size());
        fs::path cacheBase;
        for (const auto& ff : g_css.fontFaces()) {
            fs::path base = ff.baseDir.empty() ? g_baseDir : fs::path(ff.baseDir);
            fs::path fp = (base / ff.srcUrl).lexically_normal();
            if (cacheBase.empty()) cacheBase = fp.parent_path();
            famPaths.push_back({ff.family, fp.string()});
        }
        std::string cacheFile = (!g_pak.isOpen() && !cacheBase.empty())
            ? (cacheBase / ".fonts_shared.sfnt").string()
            : std::string();
        if (!g_fonts.loadSharedFonts(famPaths, cacheFile, 40, 5.0f)) {
            for (const auto& kv : famPaths)
                g_fonts.loadFont(kv.first, kv.second, 40, 5.0f);
        }
    }
    g_fonts.uploadAllToGpu();

    // CSS @filter <name> url("<path>"); tanimlarini yukle (pak modunda filters/<name>.fx)
    for (const auto& flt : g_css.filters()) {
        std::string body;
        if (g_pak.isOpen())
            body = dc::AssetVfs::instance().readText("filters/" + flt.name + ".fx");
        if (body.empty()) {
            fs::path base = flt.baseDir.empty() ? g_baseDir : fs::path(flt.baseDir);
            fs::path fp = (base / flt.srcUrl).lexically_normal();
            body = readTextFile(fp);
        }
        if (!body.empty())
            g_renderer.shaders().registerEffect(flt.name, body);
        else
            std::fprintf(stderr, "[filter] Cannot load @filter '%s' from %s\n", flt.name.c_str(), flt.srcUrl.c_str());
    }

    g_css.applyTree(g_doc.root.get());
    prepareMeasureTree(g_doc.root.get());
    dc::DomBindings::setRoot(g_js.ctx(), g_doc.root.get(), g_fonts.defaultFont(), &g_fonts);
    g_styleDirty = true;

    for (const auto& sc : g_doc.scripts) {
        if (!sc.src.empty()) {
            fs::path sp = (g_baseDir / sc.src).lexically_normal();
            if (sc.isModule) g_js.evalModuleFile(sp.string());
            else g_js.evalFile(sp.string());
        } else if (!sc.inlineCode.empty()) {
            g_js.evalScript(sc.inlineCode, "<inline-script>");
        }
    }

    return true;
}

void reloadStylesheetsInPlace() {
    if (!g_doc.root) return;
    g_css.clear();
    for (const auto& href : g_doc.stylesheetHrefs) {
        fs::path cp = (g_baseDir / href).lexically_normal();
        std::string css = readTextFile(cp);
        if (!css.empty()) g_css.addStylesheet(css, cp.parent_path().string());
    }
    for (const auto& inl : g_doc.inlineStyles)
        g_css.addStylesheet(inl, g_baseDir.string());
    g_css.applyTree(g_doc.root.get());
    if (syncMeasureFonts(g_doc.root.get()))
        g_doc.root->applyAutoMinSizes();
    g_styleDirty = true;
}

// Penceresiz dogrulama: Yoga + msdfgen + QuickJS + HtmlParser + CssEngine + HitTest
int runSelfTest() {
    int passed = 0, failed = 0;
    auto check = [&](const char* name, bool ok) {
        if (ok) { passed++; std::printf("  PASS  %s\n", name); }
        else { failed++; std::fprintf(stderr, "  FAIL  %s\n", name); }
    };

    // 1) C++ Yoga: native column-gap + flex-grow + max-width
    YGNodeRef root = YGNodeNew();
    YGNodeStyleSetWidth(root, 400.0f);
    YGNodeStyleSetHeight(root, 100.0f);
    YGNodeStyleSetFlexDirection(root, YGFlexDirectionRow);
    YGNodeStyleSetGap(root, YGGutterColumn, 20.0f);
    YGNodeRef c1 = YGNodeNew();
    YGNodeStyleSetFlexGrow(c1, 1.0f); YGNodeStyleSetFlexBasis(c1, 0.0f); YGNodeStyleSetMaxWidth(c1, 100.0f);
    YGNodeRef c2 = YGNodeNew();
    YGNodeStyleSetFlexGrow(c2, 1.0f); YGNodeStyleSetFlexBasis(c2, 0.0f);
    YGNodeInsertChild(root, c1, 0); YGNodeInsertChild(root, c2, 1);
    YGNodeCalculateLayout(root, YGUndefined, YGUndefined, YGDirectionLTR);
    check("Yoga.NativeGapAndGrowMaxWidth",
          std::fabs(YGNodeLayoutGetWidth(c1) - 100.0f) < 0.1f &&
          std::fabs(YGNodeLayoutGetWidth(c2) - 280.0f) < 0.1f &&
          std::fabs(YGNodeLayoutGetLeft(c2) - 120.0f) < 0.1f);
    YGNodeFreeRecursive(root);

    // 2) msdfgen MTSDF
    msdfgen::Shape shape;
    msdfgen::Contour& contour = shape.addContour();
    contour.addEdge(msdfgen::EdgeHolder(msdfgen::Point2(0, 0), msdfgen::Point2(0, 10)));
    contour.addEdge(msdfgen::EdgeHolder(msdfgen::Point2(0, 10), msdfgen::Point2(10, 10)));
    contour.addEdge(msdfgen::EdgeHolder(msdfgen::Point2(10, 10), msdfgen::Point2(10, 0)));
    contour.addEdge(msdfgen::EdgeHolder(msdfgen::Point2(10, 0), msdfgen::Point2(0, 0)));
    shape.normalize();
    msdfgen::edgeColoringSimple(shape, 3.0);
    msdfgen::Bitmap<float, 4> mtsdf(16, 16);
    msdfgen::generateMTSDF(mtsdf, shape, msdfgen::Projection(msdfgen::Vector2(1.0, 1.0), msdfgen::Vector2(3.0, 3.0)), 4.0);
    check("Msdfgen.GenerateMTSDF", mtsdf(8, 8)[3] > 0.5f && mtsdf(0, 0)[3] < 0.5f);

    // 3) QuickJS-ng async chain
    dc::JsRuntime js;
    bool okInit = js.init();
    bool okEval = okInit && js.evalScript(R"JS(
        globalThis.__ok = false;
        const buf = new Uint8Array([10, 20, 30]);
        Promise.resolve(buf[0] + buf[1] + buf[2]).then(v => {
            setTimeout(() => requestAnimationFrame(ts => { if (v === 60 && ts >= 30) globalThis.__ok = true; }), 25);
        });
    )JS", "<selftest>");
    js.tick(10.0); js.tick(30.0); js.tick(60.0);
    check("QuickJS.ES2023TypedArrayPromiseTimerRaf",
          okEval && js.evalScript("if (!globalThis.__ok) throw new Error('fail');", "<assert>"));

    // 4) HtmlParser + CssEngine + Yoga layout + translate(-50%,-50%) + hitTest
    auto doc = dc::HtmlParser::parse(R"HTML(
        <!DOCTYPE html>
        <html>
        <head>
          <link rel="stylesheet" href="./styles.css" />
          <style>
            * { box-sizing: border-box; }
            :root { --accent: #34e065; }
            #wrap { display: flex; flex-direction: row; width: 400px; height: 200px; padding: 20px; gap: 10px; }
            .a { width: 100px; height: 50%; background: var(--accent); }
            .b { flex: 1; height: 100%; }
            .badge { position: absolute; left: 50%; top: 50%; width: 60px; height: 40px; transform: translate(-50%, -50%); }
          </style>
        </head>
        <body>
          <div id="wrap">
            <div id="a" class="a"></div>
            <div id="b" class="b"></div>
            <div id="badge" class="badge"></div>
          </div>
        </body>
        </html>
    )HTML");
    dc::CssEngine css;
    for (const auto& s : doc.inlineStyles) css.addStylesheet(s);
    css.applyTree(doc.root.get());
    YGNodeCalculateLayout(doc.root->yg, 400.f, 200.f, YGDirectionLTR);
    doc.root->computeWorldRects(0.f, 0.f);

    auto* a = doc.root->findById("a");
    auto* b = doc.root->findById("b");
    auto* badge = doc.root->findById("badge");
    auto* hit = doc.root->hitTest(200.f, 100.f);
    check("DomCssYoga.ParseLayoutTranslateHitTest",
          doc.stylesheetHrefs.size() == 1 &&
          a && std::fabs(a->worldRect.w - 100.f) < 0.1f && std::fabs(a->worldRect.h - 80.f) < 0.1f &&
          b && std::fabs(b->worldRect.w - 250.f) < 0.1f &&
          badge && std::fabs(badge->worldRect.x - 170.f) < 0.1f && std::fabs(badge->worldRect.y - 80.f) < 0.1f &&
          hit == badge);

    // 5) W3C Flexbox §4.5: min-width: auto (overflow:visible daralmayi icerik kadar tutar; min-width:0 serbest birakir)
    auto minDoc = dc::HtmlParser::parse(R"HTML(
        <style>
          * { box-sizing: border-box; }
          #stage { display: flex; width: 300px; height: 200px; justify-content: center; }
          #card { display: flex; flex-direction: column; width: 560px; padding: 0 32px; }
          #inner { width: 420px; height: 20px; }
        </style>
        <div id="stage"><div id="card"><div id="inner"></div></div></div>
    )HTML");
    dc::CssEngine minCss;
    for (const auto& s : minDoc.inlineStyles) minCss.addStylesheet(s);
    minCss.applyTree(minDoc.root.get());
    YGNodeCalculateLayout(minDoc.root->yg, 300.f, 200.f, YGDirectionLTR);
    minDoc.root->computeWorldRects(0.f, 0.f);
    auto* card = minDoc.root->findById("card");
    check("W3C.FlexItemAutoMinWidth", card && std::fabs(card->worldRect.w - 484.f) < 0.1f);

    // 6) Cross-platform Shader DSL (GLSL 410 + GLES 300 + Metal MSL) + .fx compose
    const std::string sampleFx = "VEC4 fx(VEC4 c, VEC2 uv) { return VEC4(c.rgb * (0.5 + 0.5 * sin(TIME.x) * FXP.x), c.a); }";
    std::string vsGl, fsGl, vsEs, fsEs, vsMsl, fsMsl;
    dc::ShaderLibrary::generateSources(dc::ShaderBackend::GlCore410, sampleFx, vsGl, fsGl);
    dc::ShaderLibrary::generateSources(dc::ShaderBackend::Gles300, sampleFx, vsEs, fsEs);
    dc::ShaderLibrary::generateSources(dc::ShaderBackend::MetalMsl, sampleFx, vsMsl, fsMsl);
    check("Shader.CrossPlatformGl410Gles300MetalMslFx",
          vsGl.find("#version 410") != std::string::npos && fsGl.find("fx(col, v_local)") != std::string::npos &&
          vsEs.find("#version 300 es") != std::string::npos && fsEs.find("precision mediump float") != std::string::npos &&
          fsEs.find("flat in vec4 v_user") != std::string::npos &&
          vsMsl.find("#include <metal_stdlib>") != std::string::npos && fsMsl.find("fx_impl(col, in.v_local, in.v_fxp, fu.u_time)") != std::string::npos);

    // 7) Adaptif FitProjection (meta design-size + iPhone wide / iPad 4:3) + env(safe-area-inset-*)
    auto fitDoc = dc::HtmlParser::parse(R"HTML(
        <head><meta name="design-size" content="1280x720" /></head>
        <body><div id="safe" style="padding-top: env(safe-area-inset-top, 0px); padding-left: env(safe-area-inset-left, 0px);"></div></body>
    )HTML");
    float sWide = 0, wWide = 0, hWide = 0;
    computeFitViewport(2532.f, 1170.f, fitDoc.designWidth, fitDoc.designHeight, sWide, wWide, hWide);
    float sPad = 0, wPad = 0, hPad = 0;
    computeFitViewport(1024.f, 768.f, fitDoc.designWidth, fitDoc.designHeight, sPad, wPad, hPad);
    dc::CssEngine safeCss;
    safeCss.setSafeAreaInsets(44.f, 0.f, 34.f, 16.f);
    safeCss.applyTree(fitDoc.root.get());
    YGNodeCalculateLayout(fitDoc.root->yg, wWide, hWide, YGDirectionLTR);
    auto* safeEl = fitDoc.root->findById("safe");
    check("Adaptive.FitProjectionAndSafeAreaEnv",
          std::fabs(fitDoc.designWidth - 1280.f) < 0.1f && std::fabs(fitDoc.designHeight - 720.f) < 0.1f &&
          std::fabs(hWide - 720.f) < 0.1f && wWide > 1550.f &&
          std::fabs(wPad - 1280.f) < 0.1f && std::fabs(hPad - 960.f) < 0.1f &&
          safeEl && std::fabs(YGNodeLayoutGetPadding(safeEl->yg, YGEdgeTop) - 44.f) < 0.1f &&
          std::fabs(YGNodeLayoutGetPadding(safeEl->yg, YGEdgeLeft) - 16.f) < 0.1f);

    // 8) Standart JS DOM API + localStorage + fetch/WebSocket yuzeyi + ES Module import
    {
        dc::JsRuntime domJs;
        domJs.init();
        fs::path tmpDir = fs::temp_directory_path() / "dc_faz3_selftest";
        fs::create_directories(tmpDir);
        dc::NetBindings::install(domJs.ctx(), tmpDir.string());

        auto d = dc::HtmlParser::parse("<div id=\"box\"><span id=\"lbl\">init</span></div>");
        bool dirty = false;
        dc::DomBindings::install(domJs.ctx(), {d.root.get(), nullptr, [&]() { dirty = true; }});

        bool domOk = domJs.evalScript(R"JS(
            const lbl = document.getElementById('lbl');
            lbl.textContent = 'updated';
            lbl.classList.add('hi');
            lbl.style.width = '120px';
            const btn = document.createElement('button');
            btn.id = 'dyn';
            globalThis.__clicked = 0;
            btn.addEventListener('click', (e) => { globalThis.__clicked += Math.round(e.clientX); });
            document.getElementById('box').appendChild(btn);

            localStorage.setItem('coins', '15000');
            if (localStorage.getItem('coins') !== '15000') throw new Error('ls mismatch');
            localStorage.removeItem('coins');
            if (localStorage.getItem('coins') !== null) throw new Error('ls remove failed');

            if (typeof fetch !== 'function' || typeof WebSocket !== 'function' || WebSocket.OPEN !== 1)
                throw new Error('net api missing');
        )JS", "<dom-test>");

        auto* dyn = d.root->findById("dyn");
        dc::DomBindings::dispatchPointerEvent(domJs.ctx(), dyn, "click", 42.f, 10.f);
        bool clickOk = domJs.evalScript("if (globalThis.__clicked !== 42) throw new Error('click failed');", "<click-assert>");
        auto* lbl = d.root->findById("lbl");

        check("Dom.JsCreateMutateStyleClassAndClickEvent",
              domOk && clickOk && dirty && lbl && lbl->textContent == "updated" && lbl->hasClass("hi") &&
              lbl->getInlineStyleProp("width") == "120px" && dyn != nullptr);

        // ES Module import testi
        fs::path modA = tmpDir / "math_mod.js";
        fs::path modB = tmpDir / "entry_mod.js";
        {
            std::ofstream fa(modA); fa << "export function add(a, b) { return a + b; }\n";
            std::ofstream fb(modB); fb << "import { add } from './math_mod.js'; globalThis.__modSum = add(19, 23);\n";
        }
        bool modOk = domJs.evalModuleFile(modB.string()) &&
                     domJs.evalScript("if (globalThis.__modSum !== 42) throw new Error('mod fail');", "<mod-assert>");
        check("Js.EsModuleImport", modOk);

        dc::DomBindings::shutdown(domJs.ctx());
        dc::NetBindings::shutdown(domJs.ctx());
        std::error_code ec;
        fs::remove_all(tmpDir, ec);
    }

    // 9) CSS @keyframes (none vs both), transition, rotate, text-shadow, z-index hit-test, @font-face
    {
        auto animDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              @font-face { font-family: "bold"; src: url("./fonts/bold.ttf"); }
              @keyframes popIn {
                0% { opacity: 0; transform: scale(0.5) rotate(-10deg); }
                100% { opacity: 1; transform: scale(1) rotate(0deg); }
              }
              #parent { width: 200px; height: 200px; }
              #back { position: absolute; left: 0; top: 0; width: 100px; height: 100px; z-index: 10; animation: popIn 200ms linear 300ms both; }
              #front { position: absolute; left: 0; top: 0; width: 100px; height: 100px; z-index: 1; animation: popIn 200ms linear 300ms; text-shadow: 0 3px 6px rgba(0,0,0,0.6); }
            </style>
            <div id="parent"><div id="back"></div><div id="front"></div></div>
        )HTML");
        dc::CssEngine aCss;
        for (const auto& s : animDoc.inlineStyles) aCss.addStylesheet(s);
        aCss.applyTree(animDoc.root.get());
        dc::AnimEngine::stepTree(animDoc.root.get(), aCss, 0.f);
        auto* back = animDoc.root->findById("back");
        auto* front = animDoc.root->findById("front");

        // Delay sirasinda: both -> opacity=0, scale=0.5, rot=-10; none -> opacity=1, scale=1, rot=0
        bool delayOk = back && front &&
                       std::fabs(back->anim.effOpacity - 0.f) < 0.01f &&
                       std::fabs(back->anim.effScaleX - 0.5f) < 0.01f &&
                       std::fabs(back->anim.effRotDeg - (-10.f)) < 0.1f &&
                       std::fabs(front->anim.effOpacity - 1.f) < 0.01f;

        // Animasyon bitince: back (z-index:10) front (z-index:1) ustunde hit-test kazanir
        for (int k = 0; k < 25; k++) dc::AnimEngine::stepTree(animDoc.root.get(), aCss, 0.03f);
        YGNodeCalculateLayout(animDoc.root->yg, 200.f, 200.f, YGDirectionLTR);
        animDoc.root->computeWorldRects(0.f, 0.f);
        auto* zHit = animDoc.root->hitTest(50.f, 50.f);

        check("Anim.KeyframesFillModeRotateZIndexFontFace",
              delayOk && zHit == back &&
              aCss.fontFaces().size() == 1 && aCss.fontFaces()[0].family == "bold" &&
              front->style.textShadowColor.visible());
    }

    // 10) Hiyerarsik Mat4 miras (parent scale 0.5 + rotate 90deg -> child) + statik node 0 yeniden hesaplama + ters matris hitTest
    {
        auto hDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              #p { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; transform: scale(0.5) rotate(90deg); }
              #c { position: absolute; left: 0px; top: 0px; width: 40px; height: 20px; }
            </style>
            <div id="p"><div id="c"></div></div>
        )HTML");
        dc::CssEngine hCss;
        for (const auto& s : hDoc.inlineStyles) hCss.addStylesheet(s);
        hCss.applyTree(hDoc.root.get());
        YGNodeCalculateLayout(hDoc.root->yg, 400.f, 400.f, YGDirectionLTR);
        hDoc.root->syncTransformFromLayout();

        auto* p = hDoc.root->findById("p");
        auto* c = hDoc.root->findById("c");
        int v1 = c->worldVersion();
        // Statik ikinci sync: matris hic yeniden carpilmamali (_worldVersion ayni kalmali)
        hDoc.root->syncTransformFromLayout();
        int v2 = c->worldVersion();

        // Parent merkezi (150, 150); child merkezi lokal (20, 10) -> pivot'tan (-30, -40) -> *0.5 = (-15, -20) -> rot90 = (20, -15) -> dunya (170, 135)
        float wx = 0.f, wy = 0.f;
        c->getWorldMatrix().transformPoint2D(20.f, 10.f, wx, wy);
        auto* hit = hDoc.root->hitTest(170.f, 135.f);

        check("Transform.HierarchicalMat4LazyCacheAndHitTest",
              p && c && v1 == v2 &&
              std::fabs(wx - 170.f) < 0.2f && std::fabs(wy - 135.f) < 0.2f &&
              hit == c);
    }

    // 11) CubicBezierCache LUT dedup + O(1) overshoot (cubic-bezier(0.34, 1.56, 0.64, 1))
    {
        uint16_t id1 = dc::CubicBezierCache::intern(0.34f, 1.56f, 0.64f, 1.0f);
        uint16_t id2 = dc::CubicBezierCache::intern(0.34f, 1.56f, 0.64f, 1.0f);
        float y0 = dc::CubicBezierCache::eval(id1, 0.f);
        float yMid = dc::CubicBezierCache::eval(id1, 0.65f);
        float y1 = dc::CubicBezierCache::eval(id1, 1.f);
        check("Anim.CubicBezierLutCacheAndOvershoot",
              id1 == id2 && std::fabs(y0) < 0.001f && yMid > 1.02f && std::fabs(y1 - 1.f) < 0.001f);
    }

    // 12) Compound class selector (.item-card.vip) + incremental applyDirtyTree
    {
        auto cDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              .card { background: #111111; }
              .card.vip { background: #ffaa00; }
            </style>
            <div id="c1" class="card"></div>
            <div id="c2" class="card vip"></div>
        )HTML");
        dc::CssEngine cCss;
        for (const auto& s : cDoc.inlineStyles) cCss.addStylesheet(s);
        cCss.applyDirtyTree(cDoc.root.get());
        auto* c1 = cDoc.root->findById("c1");
        auto* c2 = cDoc.root->findById("c2");
        bool secondDirty = cCss.applyDirtyTree(cDoc.root.get());
        check("Css.CompoundClassAndIncrementalDirty",
              c1 && c2 && !secondDirty &&
              c1->style.background.c0.r < 0.1f && c2->style.background.c0.r > 0.95f && c2->style.background.c0.g > 0.6f);
    }

    // 14) Dinamik cocuk ekleme -> ebeveyn flex:1 slotunun min-width: auto tabani guncellenmeli (dar tas regresyonu)
    {
        auto sDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              * { box-sizing: border-box; }
              #row { display: flex; flex-direction: row; width: 200px; height: 60px; }
              .slot { display: flex; flex: 1; height: 60px; }
              .tile { width: 46px; height: 60px; }
            </style>
            <div id="row">
              <div id="s0" class="slot"><div class="tile"></div></div>
              <div id="s1" class="slot"></div>
              <div id="s2" class="slot"><div class="tile"></div></div>
              <div id="s3" class="slot"><div class="tile"></div></div>
              <div id="s4" class="slot"><div class="tile"></div></div>
            </div>
        )HTML");
        dc::CssEngine sCss;
        for (const auto& s : sDoc.inlineStyles) sCss.addStylesheet(s);
        sCss.applyTree(sDoc.root.get());
        YGNodeCalculateLayout(sDoc.root->yg, 200.f, 60.f, YGDirectionLTR);

        auto* s1 = sDoc.root->findById("s1");
        auto newTile = std::make_unique<dc::Element>("div");
        newTile->setClasses("tile");
        auto* rawTile = s1->appendChild(std::move(newTile));
        rawTile->markStyleDirty(true);
        sCss.applyDirtyTree(sDoc.root.get());
        YGNodeCalculateLayout(sDoc.root->yg, 200.f, 60.f, YGDirectionLTR);
        sDoc.root->syncTransformFromLayout(false, true);

        check("W3C.DynamicChildUpdatesAncestorAutoMinWidth",
              rawTile && std::fabs(rawTile->layoutWidth() - 46.f) < 0.2f);
    }

    // 15) Kenar basina border-top/right/bottom/left + box-shadow inset + ShadowCut/ImageClip DSL uretimi
    {
        auto bDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              #b { border-top: 2px solid #ffffff; border-bottom: 4px solid #ffffff; box-shadow: 0 4px 10px rgba(0,0,0,0.5), inset 0 2px 8px rgba(0,0,0,0.4); }
            </style>
            <div id="b"></div>
        )HTML");
        dc::CssEngine bCss;
        for (const auto& s : bDoc.inlineStyles) bCss.addStylesheet(s);
        bCss.applyTree(bDoc.root.get());
        auto* b = bDoc.root->findById("b");
        std::string vsIc, fsIc, vsSc, fsSc;
        dc::ShaderLibrary::generateSources(dc::ShaderBackend::Gles300, "", vsIc, fsIc, dc::UiPieces::imageClipFragmentBody());
        dc::ShaderLibrary::generateSources(dc::ShaderBackend::Gles300, "", vsSc, fsSc, dc::UiPieces::shadowCutFragmentBody());
        check("Css.PerSideBorderInsetShadowAndUiPiecesVariants",
              b && std::fabs(b->style.borderWidths[0] - 2.f) < 0.01f &&
              std::fabs(b->style.borderWidths[1]) < 0.01f &&
              std::fabs(b->style.borderWidths[2] - 4.f) < 0.01f &&
              b->style.shadowColor.visible() && b->style.innerShadowColor.visible() &&
              std::fabs(b->style.innerShadowBlur - 8.f) < 0.01f &&
              fsIc.find("4096.0") != std::string::npos && fsSc.find("1.0 - cov") != std::string::npos);
    }

    // 16) W3C :active/:hover ata zinciri + click en yakin ortak ata (LCA)
    {
        auto pDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              .card { width: 100px; height: 60px; }
              .card:active { transform: scale(0.95); }
            </style>
            <div id="card" class="card"><span id="t1">A</span><span id="t2">B</span></div>
        )HTML");
        dc::CssEngine pCss;
        for (const auto& s : pDoc.inlineStyles) pCss.addStylesheet(s);
        pCss.applyTree(pDoc.root.get());
        auto* card = pDoc.root->findById("card");
        auto* t1 = pDoc.root->findById("t1");
        auto* t2 = pDoc.root->findById("t2");
        dc::Element* pressed = nullptr;
        bool dirty = false;
        updatePseudoChain(pDoc.root.get(), pressed, t1, &dc::Element::active, dirty);
        pCss.applyDirtyTree(pDoc.root.get());
        bool activeScaled = card && card->active && std::fabs(card->style.scaleX - 0.95f) < 0.01f;
        dc::Element* lca = lowestCommonAncestor(t1, t2);
        updatePseudoChain(pDoc.root.get(), pressed, nullptr, &dc::Element::active, dirty);
        pCss.applyDirtyTree(pDoc.root.get());
        bool releasedOk = card && !card->active && std::fabs(card->style.scaleX - 1.0f) < 0.01f;
        check("Dom.HoverActiveAncestorChainAndClickLca", activeScaled && lca == card && releasedOk);
    }

    // 17) Standart W3C Scroll: overflow-y: auto, scrollHeight, scrollTop clamp, 0-relayout offset & hitTest
    {
        auto scDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              * { box-sizing: border-box; }
              #list { display: flex; flex-direction: column; width: 200px; height: 100px; overflow-y: auto; }
              .row { width: 200px; height: 60px; flex-shrink: 0; }
            </style>
            <div id="list">
              <div id="r0" class="row"></div>
              <div id="r1" class="row"></div>
              <div id="r2" class="row"></div>
              <div id="r3" class="row"></div>
            </div>
        )HTML");
        dc::CssEngine scCss;
        for (const auto& s : scDoc.inlineStyles) scCss.addStylesheet(s);
        scCss.applyTree(scDoc.root.get());
        YGNodeCalculateLayout(scDoc.root->yg, 200.f, 100.f, YGDirectionLTR);
        scDoc.root->syncTransformFromLayout(false, true);

        auto* list = scDoc.root->findById("list");
        auto* r2 = scDoc.root->findById("r2");
        bool contentOk = list && std::fabs(list->contentH - 240.f) < 0.2f && std::fabs(list->maxScrollY() - 140.f) < 0.2f;
        list->setScroll(0.f, 120.f); // r2 (y=120..180) artik gorunur alanin en ustunde (y=0..60)
        scDoc.root->syncTransformFromLayout(false, false);
        auto* hitAfter = scDoc.root->hitTest(50.f, 20.f);
        list->setScroll(0.f, 999.f); // 140'a clamp edilmeli
        bool clampOk = std::fabs(list->scrollY - 140.f) < 0.2f;
        check("Scroll.OverflowAutoOffsetClampAndHitTest", contentOk && hitAfter == r2 && clampOk);
    }

    // 18) Pismis MTSDF font (.dmtf) kaydet / yukle round-trip
    {
        fs::path ttf = "tests/fixtures/test.ttf";
        if (fs::exists(ttf)) {
            dc::MtsdfFont f1, f2;
            fs::path tmp = fs::temp_directory_path() / "dc_test_primary.dmtf";
            bool ok = f1.loadFromTtf(ttf.string(), 32, 4.0f) &&
                      f1.saveBaked(tmp.string()) &&
                      f2.loadBaked(tmp.string()) &&
                      f1.atlasW() == f2.atlasW() && f1.atlasH() == f2.atlasH() &&
                      f1.piecesX() == f2.piecesX() && f1.piecesY() == f2.piecesY() &&
                      f2.findGlyph('A') != nullptr;
            std::error_code ec;
            fs::remove(tmp, ec);
            check("Font.DmtfBakedRoundTrip", ok);
        }
    }

    // 19) .pak (DPK1) tree-shaking + font .dmtf + AssetVfs mount okuma testi (kendi kendine yeten fixture)
    {
        fs::path ttf = "tests/fixtures/test.ttf";
        if (fs::exists(ttf)) {
            fs::path tmpProj = fs::temp_directory_path() / "dc_pak_selftest_proj";
            std::error_code ec;
            fs::remove_all(tmpProj, ec);
            fs::create_directories(tmpProj / "fonts", ec);
            fs::create_directories(tmpProj / "filters", ec);
            fs::copy_file(ttf, tmpProj / "fonts" / "test.ttf", fs::copy_options::overwrite_existing, ec);
            { std::ofstream f(tmpProj / "filters" / "shine.fx"); f << "VEC4 fx(VEC4 c, VEC2 uv) { return c; }\n"; }
            { std::ofstream f(tmpProj / "filters" / "unused.fx"); f << "VEC4 fx(VEC4 c, VEC2 uv) { return c; }\n"; }
            { std::ofstream f(tmpProj / "web_shim.js"); f << "console.log('web');\n"; }
            { std::ofstream f(tmpProj / "page2.html"); f << "<div>P2</div>\n"; }
            {
                std::ofstream f(tmpProj / "index.html");
                f << "<style>@font-face{font-family:p;src:url('./fonts/test.ttf');}"
                  << "@filter shine url('./filters/shine.fx');"
                  << "@filter unused url('./filters/unused.fx');"
                  << ".b{filter:shine(4, 0.2, 0.8, 0.35);}</style>"
                  << "<a href='./page2.html'>go</a><script src='./web_shim.js' data-target='web'></script>";
            }
            fs::path tmpPak = fs::temp_directory_path() / "dc_selftest.pak";
            auto rep = dc::PakBuilder::build((tmpProj / "index.html").string(), tmpPak.string());
            dc::PakArchive arc;
            bool opened = rep.ok && arc.openFromFile(tmpPak.string());
            bool hasPages = opened && arc.exists("index.html") && arc.exists("page2.html");
            bool hasBakedFont = opened && rep.fontCount == 1 && arc.exists("atlases/ui.datl") && !arc.exists("fonts/test.ttf");
            bool fxShaken = opened && arc.exists("filters/shine.fx") && !arc.exists("filters/unused.fx");
            bool webOnlyExcluded = opened && !arc.exists("web_shim.js");
            arc.close();
            fs::remove(tmpPak, ec);
            fs::remove_all(tmpProj, ec);
            check("Pak.TreeShakePackAndMountRead", opened && hasPages && hasBakedFont && fxShaken && webOnlyExcluded);
        }
    }

    // 20) Standart HTMLAudioElement / new Audio() API testi
    {
        dc::JsRuntime aJs;
        aJs.init();
        dc::AudioBindings::install(aJs.ctx(), "");
        bool ok = aJs.evalScript(R"JS(
            const a = new Audio();
            a.volume = 0.65;
            a.loop = true;
            a.currentTime = 12.5;
            if (Math.abs(a.volume - 0.65) > 0.01) throw new Error('vol');
            if (!a.loop) throw new Error('loop');
            if (Math.abs(a.currentTime - 12.5) > 0.01) throw new Error('seek');
            if (!a.paused) throw new Error('paused');
        )JS", "<audio-selftest>");
        dc::AudioBindings::shutdown(aJs.ctx());
        check("Audio.NewAudioApiPropertiesAndPendingSeek", ok);
    }

    // 21) .pak Sprite Atlas (DATL) otomatik paketleme + UV cozumu testi
    {
        fs::path tmpDir = fs::temp_directory_path() / "dc_atlas_selftest";
        std::error_code ec;
        fs::remove_all(tmpDir, ec);
        fs::create_directories(tmpDir, ec);
        // 1x1 gecerli 2 minimal PNG (kirmizi ve yesil)
        static const uint8_t kTinyPng[] = {
            0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A, 0x00,0x00,0x00,0x0D,0x49,0x48,0x44,0x52,
            0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x01, 0x08,0x02,0x00,0x00,0x00,0x90,0x77,0x53,
            0xDE,0x00,0x00,0x00,0x0C,0x49,0x44,0x41, 0x54,0x08,0xD7,0x63,0xF8,0xCF,0xC0,0x00,
            0x00,0x03,0x01,0x01,0x00,0x18,0xDD,0x8D, 0xB0,0x00,0x00,0x00,0x00,0x49,0x45,0x4E,
            0x44,0xAE,0x42,0x60,0x82
        };
        {
            std::ofstream f1(tmpDir / "a.png", std::ios::binary); f1.write(reinterpret_cast<const char*>(kTinyPng), sizeof(kTinyPng));
            std::ofstream f2(tmpDir / "b.png", std::ios::binary); f2.write(reinterpret_cast<const char*>(kTinyPng), sizeof(kTinyPng));
            std::ofstream f3(tmpDir / "unused.png", std::ios::binary); f3.write(reinterpret_cast<const char*>(kTinyPng), sizeof(kTinyPng));
            std::ofstream fh(tmpDir / "index.html"); fh << "<div><img src=\"./a.png\" /><img src=\"./b.png\" /></div>";
        }
        fs::path outPak = tmpDir / "test.pak";
        auto rep = dc::PakBuilder::build((tmpDir / "index.html").string(), outPak.string());
        dc::PakArchive arc;
        bool opened = rep.ok && rep.imageCount == 2 && arc.openFromFile(outPak.string());
        bool hasDatl = opened && arc.exists("atlases/ui.datl") && !arc.exists("a.png") && !arc.exists("unused.png");
        arc.close();
        fs::remove_all(tmpDir, ec);
        check("Pak.SpriteAtlasPackAndTreeShake", hasDatl);
    }

    // 22) Coklu .pak Mount (remote offer/minigame) + Dinamik ES Module import("/offer/offer.js")
    {
        fs::path tmpDir = fs::temp_directory_path() / "dc_multipak_selftest";
        std::error_code ec;
        fs::remove_all(tmpDir, ec);
        fs::create_directories(tmpDir, ec);
        {
            std::ofstream fh(tmpDir / "offer.html");
            fh << "<script type=\"module\" src=\"./offer.js\"></script>";
            std::ofstream fj(tmpDir / "offer.js");
            fj << "import { BONUS } from './helper.js'; export const OFFER_VAL = BONUS + 100;\n";
            std::ofstream fp(tmpDir / "helper.js");
            fp << "export const BONUS = 777;\n";
        }
        fs::path modPakPath = tmpDir / "offer.pak";
        auto rep = dc::PakBuilder::build((tmpDir / "offer.html").string(), modPakPath.string());
        dc::PakArchive modArc;
        bool ok = false;
        if (rep.ok && modArc.openFromFile(modPakPath.string())) {
            dc::AssetVfs::instance().mountPak(&modArc, "offer");
            dc::JsRuntime mJs;
            mJs.init();
            bool evalOk = mJs.evalScript(
                "globalThis.__dynVal = 0; import('/offer/offer.js').then(m => { globalThis.__dynVal = m.OFFER_VAL; });",
                "<dyn-import>");
            mJs.drainJobs();
            ok = evalOk && mJs.evalScript("if (globalThis.__dynVal !== 877) throw new Error('dyn fail');", "<dyn-assert>");
            dc::AssetVfs::instance().unmountPak("offer");
            modArc.close();
        }
        fs::remove_all(tmpDir, ec);
        check("Pak.MultiPakMountAndDynamicImport", ok);
    }

    // 22b) --module paketi: disariya (../) sızma yok, font pisirmez, kendi sprite'larini ui.datl'a koyar
    {
        fs::path tmpRoot = fs::temp_directory_path() / "dc_mod_boundary_selftest";
        fs::path modDir = tmpRoot / "offer";
        std::error_code ec;
        fs::remove_all(tmpRoot, ec);
        fs::create_directories(modDir, ec);
        static const uint8_t kTinyPng[] = {
            0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A, 0x00,0x00,0x00,0x0D,0x49,0x48,0x44,0x52,
            0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x01, 0x08,0x02,0x00,0x00,0x00,0x90,0x77,0x53,
            0xDE,0x00,0x00,0x00,0x0C,0x49,0x44,0x41, 0x54,0x08,0xD7,0x63,0xF8,0xCF,0xC0,0x00,
            0x00,0x03,0x01,0x01,0x00,0x18,0xDD,0x8D, 0xB0,0x00,0x00,0x00,0x00,0x49,0x45,0x4E,
            0x44,0xAE,0x42,0x60,0x82
        };
        {
            std::ofstream fOut(tmpRoot / "host_secret.png", std::ios::binary);
            fOut.write(reinterpret_cast<const char*>(kTinyPng), sizeof(kTinyPng));
            std::ofstream fIn(modDir / "banner.png", std::ios::binary);
            fIn.write(reinterpret_cast<const char*>(kTinyPng), sizeof(kTinyPng));
            std::ofstream fh(modDir / "index.html");
            fh << "<div><img src=\"./banner.png\" /><img src=\"../host_secret.png\" /></div>";
        }
        fs::path modPak = tmpRoot / "offer.pak";
        auto rep = dc::PakBuilder::build((modDir / "index.html").string(), modPak.string(), true);
        dc::PakArchive arc;
        bool ok = rep.ok && rep.fontCount == 0 && rep.imageCount == 1 && arc.openFromFile(modPak.string()) &&
                  arc.exists("atlases/ui.datl") && !arc.exists("host_secret.png") && !arc.exists("../host_secret.png");
        arc.close();
        fs::remove_all(tmpRoot, ec);
        check("Pak.ModuleBoundaryNoFontLeak", ok);
    }

    // 23) Standart <input> value / placeholder / type="password" / focus / oninput / onchange testi
    {
        dc::JsRuntime iJs;
        iJs.init();
        auto iDoc = dc::HtmlParser::parse("<input id=\"msg\" type=\"password\" placeholder=\"PIN\" enterkeyhint=\"send\" data-submit-label=\"Gonder\" />");
        dc::Element* focusedEl = nullptr;
        dc::DomBindings::install(iJs.ctx(), {
            iDoc.root.get(), nullptr, []() {},
            [&](dc::Element* el) { focusedEl = el; },
            [&]() { focusedEl = nullptr; }
        });
        bool ok = iJs.evalScript(R"JS(
            const el = document.getElementById('msg');
            let inputFired = 0, changeFired = 0;
            el.oninput = () => { inputFired++; };
            el.onchange = () => { changeFired++; };
            el.focus();
            el.value = '1234';
            if (el.value !== '1234' || el.type !== 'password' || el.placeholder !== 'PIN') throw new Error('props');
            globalThis.__inEl = el;
            globalThis.__getCounts = () => [inputFired, changeFired];
        )JS", "<input-selftest>");
        auto* msg = iDoc.root->findById("msg");
        dc::DomBindings::dispatchSimpleEvent(iJs.ctx(), msg, "input");
        dc::DomBindings::dispatchSimpleEvent(iJs.ctx(), msg, "change");
        bool evOk = iJs.evalScript("const c = __getCounts(); if (c[0] !== 1 || c[1] !== 1) throw new Error('ev');", "<input-ev>");
        dc::DomBindings::shutdown(iJs.ctx());
        check("Dom.InputFocusTypingPasswordAndEvents", ok && evOk && focusedEl == msg);
    }

    // 24) CSS transition renk (background/border/shadow) + translate interpolasyonu testi
    {
        auto tDoc = dc::HtmlParser::parse(R"HTML(
            <style>
              .s { background: #000000; border: 2px solid #000000; transition: all 200ms linear; }
              .s.on { background: #ffffff; border: 2px solid #ffffff; transform: translate(0, -10px); }
            </style>
            <div id="s" class="s"></div>
        )HTML");
        dc::CssEngine tCss;
        for (const auto& s : tDoc.inlineStyles) tCss.addStylesheet(s);
        tCss.applyTree(tDoc.root.get());
        auto* s = tDoc.root->findById("s");
        dc::AnimEngine::stepTree(tDoc.root.get(), tCss, 0.016f);
        s->addClass("on");
        s->markStyleDirty(false);
        tCss.applyDirtyTree(tDoc.root.get());
        // 100ms (200ms'nin yarisi -> 0.5 ara deger)
        dc::AnimEngine::stepTree(tDoc.root.get(), tCss, 0.05f);
        dc::AnimEngine::stepTree(tDoc.root.get(), tCss, 0.05f);
        bool midOk = s && s->anim.hasColorTransition &&
                     std::fabs(s->anim.effBg0.r - 0.5f) < 0.05f &&
                     std::fabs(s->anim.effBorder.r - 0.5f) < 0.05f &&
                     std::fabs(s->anim.effTranslateY.value - (-5.f)) < 0.5f;
        check("Anim.ColorAndTranslateTransition", midOk);
    }

    // 25) 3D .glb (glTF 2.0) cgltf parse + .pak <model-viewer> tree-shaking testi
    {
        fs::path glb = "tests/fixtures/test.glb";
        if (fs::exists(glb)) {
            std::vector<uint8_t> raw;
            bool readOk = dc::AssetVfs::instance().readBytes(glb.string(), raw);
            int verts = 0, idxs = 0;
            bool parseOk = readOk && dc::ModelRenderer::testParseGlb(raw.data(), raw.size(), verts, idxs);

            fs::path tmpProj = fs::temp_directory_path() / "dc_model_selftest_proj";
            std::error_code ec;
            fs::remove_all(tmpProj, ec);
            fs::create_directories(tmpProj / "models", ec);
            fs::copy_file(glb, tmpProj / "models" / "test.glb", fs::copy_options::overwrite_existing, ec);
            { std::ofstream f(tmpProj / "index.html"); f << "<model-viewer src='./models/test.glb'></model-viewer>"; }
            fs::path tmpPak = fs::temp_directory_path() / "dc_model_selftest.pak";
            auto rep = dc::PakBuilder::build((tmpProj / "index.html").string(), tmpPak.string());
            dc::PakArchive arc;
            bool pakOk = rep.ok && arc.openFromFile(tmpPak.string()) && arc.exists("models/test.glb");
            arc.close();
            fs::remove(tmpPak, ec);
            fs::remove_all(tmpProj, ec);
            check("Model.GlbParseAndPakTreeShake", parseOk && verts > 0 && idxs > 0 && pakOk);
        }
    }

    // 26) core.upm PersistentDeviceKey.DeriveKey + MD5 bit-esitlik testi (hesap kaybi sifir garantisi)
    {
        std::string dk = dc::derivePersistentDeviceKey("widevine_0123456789abcdef");
        std::string md5 = dc::md5HexUpper("digitoy_test");
        check("Security.DeviceKeyExactCoreUpmParity",
              dk == "23D567D5-B88A-813F-6DB7-111BDFF0EFFB" &&
              md5 == "F6314775322CEB4F7FCC29AC27440A4F");
    }

    // 27) Native digitoy.inflateRaw (raw deflate) testi
    {
        dc::JsRuntime zJs;
        zJs.init();
        JSContext* zCtx = zJs.ctx();
        JSValue g = JS_GetGlobalObject(zCtx);
        JSValue dt = JS_NewObject(zCtx);
        JS_SetPropertyStr(zCtx, dt, "inflateRaw", JS_NewCFunction(zCtx, jsDigitoyInflateRaw, "inflateRaw", 2));
        JS_SetPropertyStr(zCtx, g, "digitoy", dt);
        JS_FreeValue(zCtx, g);
        // raw deflate("hello digitoy")
        bool ok = zJs.evalScript(
            "const z = new Uint8Array([0xcb,0x48,0xcd,0xc9,0xc9,0x57,0x48,0xc9,0x4c,0xcf,0x2c,0xc9,0xaf,0x04,0x00]);"
            "const out = digitoy.inflateRaw(z, 13);"
            "globalThis.__zOk = (out && out.length === 13 && String.fromCharCode(...out) === 'hello digitoy');",
            "<inflate-test>");
        JSValue g2 = JS_GetGlobalObject(zCtx);
        JSValue v = JS_GetPropertyStr(zCtx, g2, "__zOk");
        bool zOk = ok && JS_ToBool(zCtx, v) == 1;
        JS_FreeValue(zCtx, v);
        JS_FreeValue(zCtx, g2);
        zJs.shutdown();
        check("Runtime.InflateRawZlibNoHeader", zOk);
    }

    // 28) Crash-Safety stres testi: DOM cycle korumasi, re-entrant timer/clearInterval, click icinde DOM sokme, 300x churn
    {
        auto sDoc = dc::HtmlParser::parse("<div id='box'><button id='btn'>Go</button></div>");
        dc::JsRuntime sJs;
        sJs.init();
        dc::DomBindings::install(sJs.ctx(), {sDoc.root.get(), nullptr, []() {}});
        bool ok = sJs.evalScript(R"JS(
            const box = document.getElementById('box');
            const btn = document.getElementById('btn');
            // 1) DOM cycle denemesi (atasini cocuga ekleme -> sessiz reddedilmeli, crash/stack overflow yok)
            btn.appendChild(box);
            btn.insertBefore(box, null);
            // 2) Re-entrant timer: 0ms setTimeout yeni 0ms setTimeout ekler + interval kendini iptal eder
            globalThis.__tCount = 0;
            const iv = setInterval(() => { globalThis.__tCount++; clearInterval(iv); }, 5);
            setTimeout(() => {
                globalThis.__tCount += 10;
                setTimeout(() => { globalThis.__tCount += 100; }, 0);
            }, 0);
            // 3) Click icinde tiklanan elemani ve atasini DOM'dan sok
            globalThis.__clicked = 0;
            btn.addEventListener('click', () => { globalThis.__clicked++; btn.remove(); box.remove(); });
            // 4) 300x hizli create/append/style/remove churn
            for (let i = 0; i < 300; i++) {
                const d = document.createElement('div');
                d.className = 'tmp';
                d.textContent = 'n' + i;
                d.style.opacity = '0.5';
                document.body.appendChild(d);
                d.remove();
            }
        )JS", "<safety-selftest>");
        sJs.tick(10.0); // ilk 0ms timeout + interval (icerde eklenen 0ms bir sonraki tick'e kalmali)
        sJs.tick(20.0); // 2. 0ms timeout
        auto* btn = sDoc.root->findById("btn");
        if (btn) dc::DomBindings::dispatchPointerEvent(sJs.ctx(), btn, "click", 10.f, 10.f);
        JSValue g = JS_GetGlobalObject(sJs.ctx());
        JSValue vt = JS_GetPropertyStr(sJs.ctx(), g, "__tCount");
        JSValue vc = JS_GetPropertyStr(sJs.ctx(), g, "__clicked");
        int32_t tCount = 0, clicked = 0;
        JS_ToInt32(sJs.ctx(), &tCount, vt);
        JS_ToInt32(sJs.ctx(), &clicked, vc);
        JS_FreeValue(sJs.ctx(), vt);
        JS_FreeValue(sJs.ctx(), vc);
        JS_FreeValue(sJs.ctx(), g);
        dc::DomBindings::shutdown(sJs.ctx());
        sJs.shutdown();
        check("Safety.DomCycleTimerReentrantAndClickRemove", ok && tCount == 111 && clicked == 1 && sDoc.root->findById("box") == nullptr);
    }

    // 30) W3C Event kimligi: ard arda pointermove / scroll dispatch'leri benzersiz Event nesnesi uretmeli
    // (Preact eventProxy event ustune __d damgasi yazdigi icin singleton reuse 2. mount'ta olaylari yutardi)
    {
        auto eDoc = dc::HtmlParser::parse("<div id='a'></div>");
        dc::JsRuntime eJs;
        eJs.init();
        dc::DomBindings::install(eJs.ctx(), {eDoc.root.get(), nullptr, []() {}});
        bool ok = eJs.evalScript(R"JS(
            const a = document.getElementById('a');
            globalThis.__evOk = true;
            globalThis.__evCount = 0;
            let prevMove = null, prevScroll = null;
            a.addEventListener('pointermove', (e) => {
                if (e.__stamp !== undefined || e === prevMove || typeof e.stopPropagation !== 'function') globalThis.__evOk = false;
                e.__stamp = ++globalThis.__evCount;
                prevMove = e;
            });
            a.addEventListener('scroll', (e) => {
                if (e.__stamp !== undefined || e === prevScroll || typeof e.stopPropagation !== 'function') globalThis.__evOk = false;
                e.__stamp = ++globalThis.__evCount;
                prevScroll = e;
            });
        )JS", "<ev-identity-test>");
        auto* a = eDoc.root->findById("a");
        if (a) {
            dc::DomBindings::dispatchPointerEvent(eJs.ctx(), a, "pointermove", 10.f, 20.f);
            dc::DomBindings::dispatchPointerEvent(eJs.ctx(), a, "pointermove", 30.f, 40.f);
            dc::DomBindings::dispatchScrollEvent(eJs.ctx(), a);
            dc::DomBindings::dispatchScrollEvent(eJs.ctx(), a);
        }
        JSValue g = JS_GetGlobalObject(eJs.ctx());
        JSValue vok = JS_GetPropertyStr(eJs.ctx(), g, "__evOk");
        JSValue vcnt = JS_GetPropertyStr(eJs.ctx(), g, "__evCount");
        bool evOk = JS_ToBool(eJs.ctx(), vok) != 0;
        int32_t evCnt = 0;
        JS_ToInt32(eJs.ctx(), &evCnt, vcnt);
        JS_FreeValue(eJs.ctx(), vok);
        JS_FreeValue(eJs.ctx(), vcnt);
        JS_FreeValue(eJs.ctx(), g);
        dc::DomBindings::shutdown(eJs.ctx());
        eJs.shutdown();
        check("Dom.EventIdentityUniquePerDispatch", ok && evOk && evCnt == 4);
    }

    std::printf("[digitoyclient selftest] %d PASS, %d FAIL\n", passed, failed);
    return failed == 0 ? 0 : 1;
}

JSValue jsDcStats(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    JSValue o = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, o, "drawCalls", JS_NewInt32(ctx, g_renderer.lastDrawCalls()));
    JS_SetPropertyStr(ctx, o, "instances", JS_NewInt32(ctx, g_renderer.lastInstanceCount()));
    JS_SetPropertyStr(ctx, o, "jsMs", JS_NewFloat64(ctx, g_profJsMs));
    JS_SetPropertyStr(ctx, o, "cssMs", JS_NewFloat64(ctx, g_profCssMs));
    JS_SetPropertyStr(ctx, o, "yogaMs", JS_NewFloat64(ctx, g_profYogaMs));
    JS_SetPropertyStr(ctx, o, "trMs", JS_NewFloat64(ctx, g_profTrMs));
    JS_SetPropertyStr(ctx, o, "renderMs", JS_NewFloat64(ctx, g_profRenderMs));
    return o;
}

JSValue jsLocGetHref(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    return JS_NewString(ctx, g_currentPage.string().c_str());
}

JSValue jsLocSetHref(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc >= 1) {
        const char* s = JS_ToCString(ctx, argv[0]);
        if (s) {
            g_pendingNavUrl = s;
            g_pendingNavBack = false;
            JS_FreeCString(ctx, s);
        }
    }
    return JS_UNDEFINED;
}

JSValue jsLocReload(JSContext*, JSValueConst, int, JSValueConst*) {
    if (!g_currentPage.empty()) {
        g_pendingNavUrl = g_currentPage.filename().string();
        g_pendingNavBack = false;
    }
    return JS_UNDEFINED;
}

JSValue jsHistoryBack(JSContext*, JSValueConst, int, JSValueConst*) {
    if (!g_history.empty()) {
        g_pendingNavBack = true;
        g_pendingNavUrl.clear();
    }
    return JS_UNDEFINED;
}

JSValue jsHistoryLength(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    return JS_NewInt32(ctx, static_cast<int>(g_history.size()) + 1);
}

static std::string sanitizeCacheToken(const std::string& s) {
    std::string out;
    out.reserve(s.size());
    for (char c : s) {
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.')
            out.push_back(c);
        else
            out.push_back('_');
    }
    return out;
}

static bool mountModulePakArchive(const std::string& normPrefix, std::unique_ptr<dc::PakArchive> arc) {
    if (!arc || !arc->isOpen()) return false;
    g_textures.unloadModule(normPrefix);
    dc::PakArchive* raw = arc.get();
    g_modulePaks[normPrefix] = std::move(arc);
    dc::AssetVfs::instance().mountPak(raw, normPrefix);
    // Modülün kendi unified sprite atlası varsa GPU'ya yükle (0 font, sadece modül sprite'ları + UiPieces)
    std::string modAtlas = normPrefix + "/atlases/ui.datl";
    if (dc::AssetVfs::instance().exists(modAtlas))
        g_textures.loadModuleAtlasFromVfs(normPrefix, modAtlas);
    return true;
}

JSValue jsDigitoyMountPakFile(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_NewBool(ctx, 0);
    const char* path = JS_ToCString(ctx, argv[0]);
    const char* pfx = JS_ToCString(ctx, argv[1]);
    bool ok = false;
    if (path && pfx) {
        std::string norm = dc::PakArchive::normalizePath(pfx);
        fs::path fp(path);
        if (!fp.is_absolute() && !g_baseDir.empty())
            fp = (g_baseDir / fp).lexically_normal();
        auto arc = std::make_unique<dc::PakArchive>();
        if (arc->openFromFile(fp.string()))
            ok = mountModulePakArchive(norm, std::move(arc));
    }
    if (path) JS_FreeCString(ctx, path);
    if (pfx) JS_FreeCString(ctx, pfx);
    return JS_NewBool(ctx, ok ? 1 : 0);
}

JSValue jsDigitoyMountCachedPak(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_NewBool(ctx, 0);
    const char* pfx = JS_ToCString(ctx, argv[0]);
    const char* ver = JS_ToCString(ctx, argv[1]);
    bool ok = false;
    if (pfx && ver && ver[0]) {
        std::string norm = dc::PakArchive::normalizePath(pfx);
        std::string safePfx = sanitizeCacheToken(norm);
        std::string safeVer = sanitizeCacheToken(ver);
        fs::path cacheFile = fs::path(g_dataRoot) / "pak_cache" / (safePfx + "-" + safeVer + ".pak");
        std::error_code ec;
        if (fs::exists(cacheFile, ec)) {
            auto arc = std::make_unique<dc::PakArchive>();
            if (arc->openFromFile(cacheFile.string()))
                ok = mountModulePakArchive(norm, std::move(arc));
        }
    }
    if (pfx) JS_FreeCString(ctx, pfx);
    if (ver) JS_FreeCString(ctx, ver);
    return JS_NewBool(ctx, ok ? 1 : 0);
}

JSValue jsDigitoyMountPakBytes(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_NewBool(ctx, 0);
    const char* pfx = JS_ToCString(ctx, argv[0]);
    const char* ver = (argc >= 3 && !JS_IsUndefined(argv[2]) && !JS_IsNull(argv[2])) ? JS_ToCString(ctx, argv[2]) : nullptr;
    size_t len = 0;
    size_t byteOff = 0, byteLen = 0, bpe = 0;
    JSValue ab = JS_GetTypedArrayBuffer(ctx, argv[1], &byteOff, &byteLen, &bpe);
    uint8_t* ptr = JS_IsException(ab) ? nullptr : JS_GetArrayBuffer(ctx, &len, ab);
    bool ok = false;
    if (pfx && ptr && byteOff + byteLen <= len && byteLen > 0) {
        std::string norm = dc::PakArchive::normalizePath(pfx);
        fs::path cacheDir = fs::path(g_dataRoot) / "pak_cache";
        std::error_code ec;
        fs::create_directories(cacheDir, ec);
        std::string safePfx = sanitizeCacheToken(norm);
        std::string fname = (ver && ver[0]) ? (safePfx + "-" + sanitizeCacheToken(ver) + ".pak") : (safePfx + ".pak");
        fs::path cacheFile = cacheDir / fname;
        fs::path tmpFile = cacheDir / (fname + ".tmp");
        bool wrote = false;
        {
            std::ofstream out(tmpFile, std::ios::binary | std::ios::trunc);
            if (out) {
                out.write(reinterpret_cast<const char*>(ptr + byteOff), static_cast<std::streamsize>(byteLen));
                wrote = out.good();
            }
        }
        if (wrote) {
            auto arc = std::make_unique<dc::PakArchive>();
            if (arc->openFromFile(tmpFile.string())) {
                arc->close();
                fs::remove(cacheFile, ec);
                fs::rename(tmpFile, cacheFile, ec);
                // Ayni prefix'in eski surum cache dosyalarini temizle
                if (ver && ver[0]) {
                    std::string oldPrefix = safePfx + "-";
                    for (const auto& ent : fs::directory_iterator(cacheDir, ec)) {
                        std::string en = ent.path().filename().string();
                        if (en != fname && en.rfind(oldPrefix, 0) == 0 && ent.path().extension() == ".pak")
                            fs::remove(ent.path(), ec);
                    }
                }
                if (arc->openFromFile(cacheFile.string()))
                    ok = mountModulePakArchive(norm, std::move(arc));
            } else {
                fs::remove(tmpFile, ec);
            }
        }
    }
    if (!JS_IsException(ab)) JS_FreeValue(ctx, ab);
    if (pfx) JS_FreeCString(ctx, pfx);
    if (ver) JS_FreeCString(ctx, ver);
    return JS_NewBool(ctx, ok ? 1 : 0);
}

JSValue jsDigitoyUnmountPak(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 1) return JS_UNDEFINED;
    const char* pfx = JS_ToCString(ctx, argv[0]);
    if (pfx) {
        std::string norm = dc::PakArchive::normalizePath(pfx);
        dc::AssetVfs::instance().unmountPak(norm);
        g_textures.unloadModule(norm);
        g_modulePaks.erase(norm);
        JS_FreeCString(ctx, pfx);
    }
    return JS_UNDEFINED;
}

std::string getDeviceLanguageTag() {
#if defined(_WIN32)
    wchar_t wloc[LOCALE_NAME_MAX_LENGTH] = {};
    if (GetUserDefaultLocaleName(wloc, LOCALE_NAME_MAX_LENGTH) > 0) {
        std::string out;
        for (int i = 0; wloc[i] != 0; i++)
            out.push_back(wloc[i] < 128 ? static_cast<char>(wloc[i]) : '-');
        if (!out.empty()) return out;
    }
    return "en-US";
#elif defined(__ANDROID__)
    if (g_androidVm) {
        JNIEnv* env = nullptr;
        bool attached = false;
        if (g_androidVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) {
            if (g_androidVm->AttachCurrentThread(&env, nullptr) == JNI_OK) attached = true;
        }
        std::string out = "en-US";
        if (env) {
            jclass locCls = env->FindClass("java/util/Locale");
            if (locCls) {
                jmethodID getDef = env->GetStaticMethodID(locCls, "getDefault", "()Ljava/util/Locale;");
                jmethodID toTag = env->GetMethodID(locCls, "toLanguageTag", "()Ljava/lang/String;");
                if (getDef && toTag) {
                    jobject locObj = env->CallStaticObjectMethod(locCls, getDef);
                    if (locObj) {
                        jstring tag = static_cast<jstring>(env->CallObjectMethod(locObj, toTag));
                        if (tag) {
                            const char* utf = env->GetStringUTFChars(tag, nullptr);
                            if (utf && utf[0]) out = utf;
                            if (utf) env->ReleaseStringUTFChars(tag, utf);
                            env->DeleteLocalRef(tag);
                        }
                        env->DeleteLocalRef(locObj);
                    }
                }
                env->DeleteLocalRef(locCls);
            }
            if (env->ExceptionCheck()) env->ExceptionClear();
        }
        if (attached) g_androidVm->DetachCurrentThread();
        return out;
    }
    return "en-US";
#else
    const char* lang = std::getenv("LANG");
    if (lang && lang[0]) {
        std::string s(lang);
        size_t dot = s.find('.');
        if (dot != std::string::npos) s.resize(dot);
        for (char& c : s) if (c == '_') c = '-';
        if (!s.empty()) return s;
    }
    return "en-US";
#endif
}

JSValue jsDigitoyGetDeviceInfo(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    auto info = dc::getDeviceKeyInfo(g_dataRoot);
    JSValue o = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, o, "deviceKey", JS_NewString(ctx, info.deviceKey.c_str()));
    JS_SetPropertyStr(ctx, o, "method", JS_NewString(ctx, info.method.c_str()));
    JS_SetPropertyStr(ctx, o, "legacyDeviceKey", JS_NewString(ctx, info.legacyDeviceKey.c_str()));
#if defined(__ANDROID__)
    const char* plat = "Android";
#elif defined(__APPLE__)
#if defined(TARGET_OS_IPHONE) && TARGET_OS_IPHONE
    const char* plat = "Ios";
#else
    const char* plat = "Macos";
#endif
#elif defined(_WIN32)
    const char* plat = "Windows";
#else
    const char* plat = "Linux";
#endif
    JS_SetPropertyStr(ctx, o, "platform", JS_NewString(ctx, plat));
    return o;
}

JSValue jsDigitoySetFrameStatsEnabled(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    bool on = (argc >= 1) ? (JS_ToBool(ctx, argv[0]) > 0) : false;
    g_renderer.setCaptureBatchStats(on);
    return JS_UNDEFINED;
}

JSValue jsDigitoyGetFrameStats(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    JSValue o = JS_NewObject(ctx);
#if defined(__ANDROID__)
    const char* plat = "Android";
#elif defined(_WIN32)
    const char* plat = "Windows";
#elif defined(__APPLE__)
    const char* plat = "Apple";
#else
    const char* plat = "Linux";
#endif
    JS_SetPropertyStr(ctx, o, "platform", JS_NewString(ctx, plat));
    JS_SetPropertyStr(ctx, o, "drawCalls", JS_NewInt32(ctx, g_renderer.lastDrawCalls()));
    JS_SetPropertyStr(ctx, o, "instances", JS_NewInt32(ctx, g_renderer.lastInstanceCount()));
    JS_SetPropertyStr(ctx, o, "jsMs", JS_NewFloat64(ctx, g_profJsMs));
    JS_SetPropertyStr(ctx, o, "cssMs", JS_NewFloat64(ctx, g_profCssMs));
    JS_SetPropertyStr(ctx, o, "yogaMs", JS_NewFloat64(ctx, g_profYogaMs));
    JS_SetPropertyStr(ctx, o, "trMs", JS_NewFloat64(ctx, g_profTrMs));
    JS_SetPropertyStr(ctx, o, "renderMs", JS_NewFloat64(ctx, g_profRenderMs));
    JS_SetPropertyStr(ctx, o, "totalMs", JS_NewFloat64(ctx, g_profJsMs + g_profCssMs + g_profYogaMs + g_profTrMs + g_profRenderMs));
    JS_SetPropertyStr(ctx, o, "logicalW", JS_NewFloat64(ctx, g_lastLogicalW));
    JS_SetPropertyStr(ctx, o, "logicalH", JS_NewFloat64(ctx, g_lastLogicalH));

    JSValue arr = JS_NewArray(ctx);
    const auto& bs = g_renderer.lastBatchStats();
    for (size_t i = 0; i < bs.size(); i++) {
        JSValue b = JS_NewObject(ctx);
        JS_SetPropertyStr(ctx, b, "i", JS_NewInt32(ctx, bs[i].index));
        JS_SetPropertyStr(ctx, b, "count", JS_NewInt32(ctx, bs[i].instances));
        JS_SetPropertyStr(ctx, b, "reason", JS_NewString(ctx, bs[i].reason ? bs[i].reason : ""));
        JS_SetPropertyStr(ctx, b, "label", JS_NewString(ctx, bs[i].label.c_str()));
        if (bs[i].scissor) JS_SetPropertyStr(ctx, b, "scissor", JS_NewBool(ctx, 1));
        if (bs[i].roundClip) JS_SetPropertyStr(ctx, b, "roundClip", JS_NewBool(ctx, 1));
        if (bs[i].hasFx) JS_SetPropertyStr(ctx, b, "fx", JS_NewBool(ctx, 1));
        JS_SetPropertyUint32(ctx, arr, static_cast<uint32_t>(i), b);
    }
    JS_SetPropertyStr(ctx, o, "batches", arr);
    return o;
}

// Standart Web API: navigator.clipboard.writeText(text) -> Promise<void>
JSValue jsClipboardWriteText(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    JSValue funcs[2];
    JSValue promise = JS_NewPromiseCapability(ctx, funcs);
    if (JS_IsException(promise)) return promise;

    bool ok = false;
    if (argc >= 1) {
        const char* s = JS_ToCString(ctx, argv[0]);
        if (s) {
#if defined(_WIN32)
            int wlen = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
            if (wlen > 0 && OpenClipboard(nullptr)) {
                EmptyClipboard();
                HGLOBAL hMem = GlobalAlloc(GMEM_MOVEABLE, static_cast<size_t>(wlen) * sizeof(wchar_t));
                if (hMem) {
                    wchar_t* dst = static_cast<wchar_t*>(GlobalLock(hMem));
                    if (dst) {
                        MultiByteToWideChar(CP_UTF8, 0, s, -1, dst, wlen);
                        GlobalUnlock(hMem);
                        ok = (SetClipboardData(CF_UNICODETEXT, hMem) != nullptr);
                    }
                    if (!ok) GlobalFree(hMem);
                }
                CloseClipboard();
            }
#elif defined(__ANDROID__)
            androidCopyText(s);
            ok = true;
#endif
            JS_FreeCString(ctx, s);
        }
    }
    JSValue arg = ok ? JS_UNDEFINED : JS_NewString(ctx, "Clipboard write failed");
    JSValue r = JS_Call(ctx, ok ? funcs[0] : funcs[1], JS_UNDEFINED, 1, &arg);
    JS_FreeValue(ctx, r);
    JS_FreeValue(ctx, arg);
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return promise;
}

// Standart Web API: navigator.clipboard.readText() -> Promise<string>
JSValue jsClipboardReadText(JSContext* ctx, JSValueConst, int, JSValueConst*) {
    JSValue funcs[2];
    JSValue promise = JS_NewPromiseCapability(ctx, funcs);
    if (JS_IsException(promise)) return promise;

    std::string out;
#if defined(_WIN32)
    if (OpenClipboard(nullptr)) {
        HANDLE hData = GetClipboardData(CF_UNICODETEXT);
        if (hData) {
            const wchar_t* ws = static_cast<const wchar_t*>(GlobalLock(hData));
            if (ws) {
                int ulen = WideCharToMultiByte(CP_UTF8, 0, ws, -1, nullptr, 0, nullptr, nullptr);
                if (ulen > 1) {
                    out.resize(static_cast<size_t>(ulen - 1));
                    WideCharToMultiByte(CP_UTF8, 0, ws, -1, out.data(), ulen, nullptr, nullptr);
                }
                GlobalUnlock(hData);
            }
        }
        CloseClipboard();
    }
#elif defined(__ANDROID__)
    out = androidReadClipboardText();
#endif
    JSValue arg = JS_NewStringLen(ctx, out.data(), out.size());
    JSValue r = JS_Call(ctx, funcs[0], JS_UNDEFINED, 1, &arg);
    JS_FreeValue(ctx, r);
    JS_FreeValue(ctx, arg);
    JS_FreeValue(ctx, funcs[0]);
    JS_FreeValue(ctx, funcs[1]);
    return promise;
}

void dispatchAppLifecycle(bool resumed) {
    JSContext* ctx = g_js.ctx();
    if (!ctx) return;
    JSValue g = JS_GetGlobalObject(ctx);
    JSValue dt = JS_GetPropertyStr(ctx, g, "digitoy");
    if (JS_IsObject(dt)) {
        JSValue fn = JS_GetPropertyStr(ctx, dt, resumed ? "onResume" : "onPause");
        if (JS_IsFunction(ctx, fn)) {
            JSValue r = JS_Call(ctx, fn, dt, 0, nullptr);
            JS_FreeValue(ctx, r);
        }
        JS_FreeValue(ctx, fn);
    }
    JS_FreeValue(ctx, dt);
    JS_FreeValue(ctx, g);
}

// ZOBJ (raw deflate) paketlerini acmak icin native stb_image inflate koprusu (0 ek bagimlilik)
JSValue jsDigitoyInflateRaw(JSContext* ctx, JSValueConst, int argc, JSValueConst* argv) {
    if (argc < 2) return JS_NULL;
    int32_t rawLen = 0;
    if (JS_ToInt32(ctx, &rawLen, argv[1]) != 0 || rawLen <= 0 || rawLen > 32 * 1024 * 1024)
        return JS_NULL;
    size_t len = 0, byteOff = 0, byteLen = 0, bpe = 0;
    JSValue ab = JS_GetTypedArrayBuffer(ctx, argv[0], &byteOff, &byteLen, &bpe);
    const uint8_t* ptr = nullptr;
    bool freeAb = false;
    if (!JS_IsException(ab)) {
        freeAb = true;
        ptr = JS_GetArrayBuffer(ctx, &len, ab);
        if (ptr && byteOff + byteLen <= len) ptr += byteOff;
        else ptr = nullptr;
    } else {
        JSValue exc = JS_GetException(ctx);
        JS_FreeValue(ctx, exc);
        ptr = JS_GetArrayBuffer(ctx, &byteLen, argv[0]);
    }
    if (!ptr || byteLen == 0) {
        if (freeAb) JS_FreeValue(ctx, ab);
        return JS_NULL;
    }
    std::vector<uint8_t> out(static_cast<size_t>(rawLen));
    int n = stbi_zlib_decode_noheader_buffer(
        reinterpret_cast<char*>(out.data()), rawLen,
        reinterpret_cast<const char*>(ptr), static_cast<int>(byteLen));
    if (freeAb) JS_FreeValue(ctx, ab);
    if (n != rawLen) return JS_NULL;
    return JS_NewUint8ArrayCopy(ctx, out.data(), static_cast<size_t>(n));
}

void setupJsContextForPage() {
    g_js.init();
    JSContext* ctx = g_js.ctx();
    JSValue g = JS_GetGlobalObject(ctx);
    JS_SetPropertyStr(ctx, g, "__dcStats", JS_NewCFunction(ctx, jsDcStats, "__dcStats", 0));

    // Standart window.location (href get/set, assign, replace, reload)
    JSValue loc = JS_NewObject(ctx);
    JSAtom hrefAtom = JS_NewAtom(ctx, "href");
    JS_DefinePropertyGetSet(ctx, loc, hrefAtom,
                            JS_NewCFunction(ctx, jsLocGetHref, "get href", 0),
                            JS_NewCFunction(ctx, jsLocSetHref, "set href", 1),
                            JS_PROP_CONFIGURABLE | JS_PROP_ENUMERABLE);
    JS_FreeAtom(ctx, hrefAtom);
    JS_SetPropertyStr(ctx, loc, "assign", JS_NewCFunction(ctx, jsLocSetHref, "assign", 1));
    JS_SetPropertyStr(ctx, loc, "replace", JS_NewCFunction(ctx, jsLocSetHref, "replace", 1));
    JS_SetPropertyStr(ctx, loc, "reload", JS_NewCFunction(ctx, jsLocReload, "reload", 0));
    JS_SetPropertyStr(ctx, g, "location", loc);

    // Standart window.history (back, length)
    JSValue hist = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, hist, "back", JS_NewCFunction(ctx, jsHistoryBack, "back", 0));
    JSAtom lenAtom = JS_NewAtom(ctx, "length");
    JS_DefinePropertyGetSet(ctx, hist, lenAtom,
                            JS_NewCFunction(ctx, jsHistoryLength, "get length", 0),
                            JS_UNDEFINED, JS_PROP_CONFIGURABLE | JS_PROP_ENUMERABLE);
    JS_FreeAtom(ctx, lenAtom);
    JS_SetPropertyStr(ctx, g, "history", hist);

    // Remote / yerel modul mount API: digitoy.mountPak(urlOrPath, prefix, version?) & unmountPak(prefix)
    JSValue dt = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, dt, "__mountPakFile", JS_NewCFunction(ctx, jsDigitoyMountPakFile, "__mountPakFile", 2));
    JS_SetPropertyStr(ctx, dt, "__mountCachedPak", JS_NewCFunction(ctx, jsDigitoyMountCachedPak, "__mountCachedPak", 2));
    JS_SetPropertyStr(ctx, dt, "__mountPakBytes", JS_NewCFunction(ctx, jsDigitoyMountPakBytes, "__mountPakBytes", 3));
    JS_SetPropertyStr(ctx, dt, "unmountPak", JS_NewCFunction(ctx, jsDigitoyUnmountPak, "unmountPak", 1));
    JS_SetPropertyStr(ctx, dt, "getDeviceInfo", JS_NewCFunction(ctx, jsDigitoyGetDeviceInfo, "getDeviceInfo", 0));
    JS_SetPropertyStr(ctx, dt, "inflateRaw", JS_NewCFunction(ctx, jsDigitoyInflateRaw, "inflateRaw", 2));
    JS_SetPropertyStr(ctx, dt, "setFrameStatsEnabled", JS_NewCFunction(ctx, jsDigitoySetFrameStatsEnabled, "setFrameStatsEnabled", 1));
    JS_SetPropertyStr(ctx, dt, "getFrameStats", JS_NewCFunction(ctx, jsDigitoyGetFrameStats, "getFrameStats", 0));
    JS_SetPropertyStr(ctx, g, "digitoy", dt);

    // Standart Web navigator.language / navigator.languages / navigator.clipboard
    std::string langTag = getDeviceLanguageTag();
    JSValue nav = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, nav, "language", JS_NewString(ctx, langTag.c_str()));
    JSValue langs = JS_NewArray(ctx);
    JS_SetPropertyUint32(ctx, langs, 0, JS_NewString(ctx, langTag.c_str()));
    JS_SetPropertyStr(ctx, nav, "languages", langs);
    JSValue clip = JS_NewObject(ctx);
    JS_SetPropertyStr(ctx, clip, "writeText", JS_NewCFunction(ctx, jsClipboardWriteText, "writeText", 1));
    JS_SetPropertyStr(ctx, clip, "readText", JS_NewCFunction(ctx, jsClipboardReadText, "readText", 0));
    JS_SetPropertyStr(ctx, nav, "clipboard", clip);
    JS_SetPropertyStr(ctx, g, "navigator", nav);

    JS_FreeValue(ctx, g);
    dc::NetBindings::install(ctx, g_dataRoot);
    dc::AudioBindings::install(ctx, g_baseDir.string());
    dc::DomBindings::install(ctx, {
        nullptr, nullptr,
        []() { g_styleDirty = true; },
        [](dc::Element* el) { focusInput(el); },
        []() { blurInput(); }
    });
    g_js.evalScript(
        "globalThis.__winListeners = {};"
        "globalThis.addEventListener = function(t, fn) { (globalThis.__winListeners[t] ||= []).push(fn); };"
        "globalThis.removeEventListener = function(t, fn) { const a = globalThis.__winListeners[t]; if (!a) return; const i = a.indexOf(fn); if (i >= 0) a.splice(i, 1); };"
        "globalThis.__dispatchWindowEvent = function(t) { const ev = { type: t }; const on = globalThis['on' + t]; if (typeof on === 'function') on(ev); const a = globalThis.__winListeners[t]; if (a) for (const fn of a.slice()) fn(ev); };"
        "globalThis.digitoy.mountPak = async function(urlOrPath, prefix, version) {"
        "  if (version && globalThis.digitoy.__mountCachedPak(prefix, String(version))) return true;"
        "  if (typeof urlOrPath === 'string' && (urlOrPath.startsWith('http://') || urlOrPath.startsWith('https://'))) {"
        "    const res = await fetch(urlOrPath);"
        "    if (!res.ok) throw new Error('mountPak HTTP ' + res.status);"
        "    const buf = await res.arrayBuffer();"
        "    if (!globalThis.digitoy.__mountPakBytes(prefix, new Uint8Array(buf), version ? String(version) : '')) throw new Error('mountPak invalid pak');"
        "    return true;"
        "  }"
        "  if (!globalThis.digitoy.__mountPakFile(urlOrPath, prefix)) throw new Error('mountPak open failed');"
        "  return true;"
        "};",
        "<digitoy-mountpak>");
}

void navigateToPath(const fs::path& targetPath, bool pushHistory) {
    fs::path resolved = targetPath.lexically_normal();
    if (!dc::AssetVfs::instance().exists(resolved.string())) {
        std::fprintf(stderr, "[nav] Page not found: %s\n", resolved.string().c_str());
        return;
    }
    if (pushHistory && !g_currentPage.empty() && g_currentPage != resolved)
        g_history.push_back(g_currentPage);

    // Eski sayfa durumunu temizle (pointer/scroll/JS/DOM)
    g_hovered = nullptr;
    g_pressed = nullptr;
    blurInput();
    g_scrollTarget = nullptr;
    g_momentumTarget = nullptr;
    g_scrollDragging = false;
    g_scrollSyncNeeded = false;
    g_lastLogicalW = -1.f;
    g_lastLogicalH = -1.f;
    g_hasActiveAnims = true;

    if (g_js.ctx()) {
        dc::AudioBindings::shutdown(g_js.ctx());
        dc::DomBindings::shutdown(g_js.ctx());
        dc::NetBindings::shutdown(g_js.ctx());
        g_js.shutdown();
    }
    g_doc.root.reset();

    setupJsContextForPage();
    g_currentPage = resolved;
    if (resolved.extension() == ".html" || resolved.extension() == ".htm") {
        loadHtmlDocument(resolved);
    } else {
        g_js.evalFile(resolved.string());
    }
}

void onInit() {
    stm_setup();
    g_startTicks = stm_now();

    sg_desc desc{};
#if defined(__ANDROID__)
    desc.environment.defaults.color_format = SG_PIXELFORMAT_RGBA8;
    desc.environment.defaults.depth_format = SG_PIXELFORMAT_NONE;
    desc.environment.defaults.sample_count = 1;
#else
    desc.environment = sglue_environment();
#endif
    desc.logger.func = slog_func;
    sg_setup(&desc);

    g_passAction.colors[0].load_action = SG_LOADACTION_CLEAR;
    g_passAction.colors[0].clear_value = { 0.08f, 0.01f, 0.13f, 1.0f };

    g_renderer.init();
#if defined(__ANDROID__)
    g_dataRoot = g_androidFilesDir.empty() ? std::string("/data/local/tmp") : g_androidFilesDir;
    fs::path entry;
    // Oncelik: APK assets/game.pak varsa sifir-kopya mmap ile dogrudan ac!
    if (g_androidAssets) {
        g_androidPakAsset = AAssetManager_open(g_androidAssets, "game.pak", AASSET_MODE_BUFFER);
        if (g_androidPakAsset) {
            const auto* buf = static_cast<const uint8_t*>(AAsset_getBuffer(g_androidPakAsset));
            off_t len = AAsset_getLength(g_androidPakAsset);
            if (buf && len > 0 && g_pak.openFromMemory(buf, static_cast<size_t>(len))) {
                dc::AssetVfs::instance().mountPak(&g_pak);
                entry = g_pak.entryPage().empty() ? fs::path("index.html") : fs::path(g_pak.entryPage());
            }
        }
    }
    if (entry.empty()) {
        fs::path appRoot = prepareAndroidAssets();
        entry = appRoot / "index.html";
    }
#else
    g_dataRoot = fs::current_path().string();
    fs::path entry;
    if (!g_entryPath.empty() && fs::path(g_entryPath).extension() == ".pak") {
        if (g_pak.openFromFile(g_entryPath)) {
            dc::AssetVfs::instance().mountPak(&g_pak);
            entry = g_pak.entryPage().empty() ? fs::path("index.html") : fs::path(g_pak.entryPage());
        } else {
            std::fprintf(stderr, "[pak] Cannot open pak: %s\n", g_entryPath.c_str());
        }
    } else {
        entry = fs::path(g_entryPath);
    }
#endif
    if (g_pak.isOpen()) {
        if (!g_textures.loadUnifiedAtlasFromVfs("atlases/ui.datl", g_fonts))
            g_textures.loadAtlasFromVfs("atlases/sprites.datl");
    }
    navigateToPath(entry, false);
#if !defined(__ANDROID__)
    if (!g_pak.isOpen()) {
        g_lastWatchSig = computeWatchSignature(g_baseDir);
        g_lastCssWatchSig = computeCssWatchSignature();
        g_lastWatchCheckTicks = stm_now();
    }
#endif
}

void onFrame() {
#if !defined(__ANDROID__)
    // Dev --watch hot-reload: her 250ms'de kontrol et (CSS -> oturum kopmadan hot-swap; JS/HTML -> reload)
    if (g_watchEnabled && !g_pak.isOpen() && !g_baseDir.empty()) {
        uint64_t nowW = stm_now();
        if (stm_ms(stm_diff(nowW, g_lastWatchCheckTicks)) >= 250.0) {
            g_lastWatchCheckTicks = nowW;
            uint64_t sig = computeWatchSignature(g_baseDir);
            if (sig != g_lastWatchSig) {
                g_lastWatchSig = sig;
                g_lastCssWatchSig = computeCssWatchSignature();
                std::printf("[watch] File changed -> hot-reloading %s\n", g_currentPage.filename().string().c_str());
                navigateToPath(g_currentPage, false);
            } else {
                uint64_t cssSig = computeCssWatchSignature();
                if (cssSig != g_lastCssWatchSig) {
                    g_lastCssWatchSig = cssSig;
                    std::printf("[watch] CSS changed -> live hot-swap\n");
                    reloadStylesheetsInPlace();
                }
            }
        }
    }
#endif

    // Ertelenmis sayfa gecisi (window.location.href / history.back / <a href>)
    if (g_pendingNavBack) {
        g_pendingNavBack = false;
        if (!g_history.empty()) {
            fs::path prev = g_history.back();
            g_history.pop_back();
            navigateToPath(prev, false);
        }
    } else if (!g_pendingNavUrl.empty()) {
        std::string url = std::move(g_pendingNavUrl);
        g_pendingNavUrl.clear();
        fs::path next = fs::path(url);
        if (next.is_relative()) next = g_baseDir / next;
        navigateToPath(next, true);
    }

    uint64_t nowTicks = stm_now();
    double nowMs = stm_ms(stm_diff(nowTicks, g_startTicks));
    float dtSec = g_lastTicks ? static_cast<float>(stm_sec(stm_diff(nowTicks, g_lastTicks))) : (1.f / 60.f);
    g_lastTicks = nowTicks;
    g_frameIdx++;

    uint64_t t0 = stm_now();
    dc::NetBindings::pump(g_js.ctx());
    dc::AudioBindings::pump(g_js.ctx());
    g_js.drainJobs();
    g_js.tick(nowMs);
    uint64_t t1 = stm_now();

#if defined(__ANDROID__)
    float dpi = g_androidDpi > 0.f ? g_androidDpi : 1.f;
    float vpW = static_cast<float>(g_androidW) / dpi;
    float vpH = static_cast<float>(g_androidH) / dpi;
#else
    float dpi = sapp_dpi_scale();
    float vpW = sapp_widthf() / dpi;
    float vpH = sapp_heightf() / dpi;
#endif
    float fitScale = 1.f, logicalW = vpW, logicalH = vpH;
    computeFitViewport(vpW, vpH, g_doc.designWidth, g_doc.designHeight, fitScale, logicalW, logicalH);

    bool didLayout = false;
    bool animRan = false;
    uint64_t t2 = t1, t3 = t1, t3b = t1;
    if (g_doc.root) {
        bool viewportChanged = std::fabs(logicalW - g_lastLogicalW) > 0.01f ||
                               std::fabs(logicalH - g_lastLogicalH) > 0.01f;
        bool needsAnim = false;
        if (g_styleDirty) {
            g_css.applyDirtyTree(g_doc.root.get(), &needsAnim);
            if (syncMeasureFonts(g_doc.root.get()))
                g_doc.root->applyAutoMinSizes();
            g_styleDirty = false;
            if (needsAnim) g_hasActiveAnims = true;
        }
        t2 = stm_now();

        if (viewportChanged || YGNodeIsDirty(g_doc.root->yg)) {
            if (viewportChanged) {
                YGNodeStyleSetWidth(g_doc.root->yg, logicalW);
                YGNodeStyleSetHeight(g_doc.root->yg, logicalH);
            }
            YGNodeCalculateLayout(g_doc.root->yg, logicalW, logicalH, YGDirectionLTR);
            g_lastLogicalW = logicalW;
            g_lastLogicalH = logicalH;
            didLayout = true;
            if (viewportChanged && g_js.ctx()) {
                JSContext* jctx = g_js.ctx();
                JSValue g = JS_GetGlobalObject(jctx);
                JS_SetPropertyStr(jctx, g, "innerWidth", JS_NewFloat64(jctx, logicalW));
                JS_SetPropertyStr(jctx, g, "innerHeight", JS_NewFloat64(jctx, logicalH));
                JSValue fn = JS_GetPropertyStr(jctx, g, "__dispatchWindowEvent");
                if (JS_IsFunction(jctx, fn)) {
                    JSValue arg = JS_NewString(jctx, "resize");
                    JSValue r = JS_Call(jctx, fn, g, 1, &arg);
                    JS_FreeValue(jctx, r);
                    JS_FreeValue(jctx, arg);
                }
                JS_FreeValue(jctx, fn);
                JS_FreeValue(jctx, g);
            }
        }
        t3 = stm_now();

        if (g_hasActiveAnims) {
            g_hasActiveAnims = dc::AnimEngine::stepTree(g_doc.root.get(), g_css, dtSec);
            animRan = true;
        }
        // Native 60 FPS scroll momentum (C++ surtunmeli atalet — 0 JS, 0 Yoga!)
        if (g_momentumTarget && !g_scrollDragging) {
            if (!isElementInTree(g_doc.root.get(), g_momentumTarget)) {
                g_momentumTarget = nullptr;
            } else {
                float dt = std::min(dtSec, 0.05f);
                float decay = std::exp(-6.5f * dt);
                g_momentumTarget->scrollVelX *= decay;
                g_momentumTarget->scrollVelY *= decay;
                if (std::fabs(g_momentumTarget->scrollVelX) < 12.f && std::fabs(g_momentumTarget->scrollVelY) < 12.f) {
                    g_momentumTarget->scrollVelX = g_momentumTarget->scrollVelY = 0.f;
                    g_momentumTarget = nullptr;
                } else {
                    float nx = g_momentumTarget->scrollX + g_momentumTarget->scrollVelX * dt;
                    float ny = g_momentumTarget->scrollY + g_momentumTarget->scrollVelY * dt;
                    if (g_momentumTarget->setScroll(nx, ny)) {
                        g_scrollSyncNeeded = true;
                        dc::DomBindings::dispatchScrollEvent(g_js.ctx(), g_momentumTarget);
                    } else {
                        g_momentumTarget->scrollVelX = g_momentumTarget->scrollVelY = 0.f;
                        g_momentumTarget = nullptr;
                    }
                }
            }
        }
        if (didLayout || animRan || g_scrollSyncNeeded || g_doc.root->scrollDirty || g_doc.root->transformDirty) {
            // didLayout + !animRan -> yalniz Yoga hasNewLayout, scrollDirty veya transformDirty alt agaclari taranir!
            g_doc.root->syncTransformFromLayout(false, animRan);
            g_scrollSyncNeeded = false;
        }
        t3b = stm_now();
    }

    // 3D <model-viewer> elemanlarini ana 2D pass oncesinde offscreen RGBA8+DEPTH ile ciz (2D sahneye 0 maliyet!)
    g_models.renderModelsInTree(g_doc.root.get(), g_baseDir.string(), dpi * fitScale, static_cast<float>(nowMs * 0.001));

    sg_pass pass{};
    pass.action = g_passAction;
#if defined(__ANDROID__)
    pass.swapchain.width = g_androidW;
    pass.swapchain.height = g_androidH;
    pass.swapchain.sample_count = 1;
    pass.swapchain.color_format = SG_PIXELFORMAT_RGBA8;
    pass.swapchain.depth_format = SG_PIXELFORMAT_NONE;
    pass.swapchain.gl.framebuffer = 0;
#else
    pass.swapchain = sglue_swapchain();
#endif
    sg_begin_pass(&pass);

    g_renderer.beginFrame(logicalW, logicalH, dpi * fitScale, static_cast<float>(nowMs * 0.001), dtSec, g_frameIdx);
    g_renderer.renderTree(g_doc.root.get(), g_fonts, g_textures, &g_models);
    g_renderer.endFrame();

    sg_end_pass();
    sg_commit();
    uint64_t t4 = stm_now();

    g_profJsMs = g_profJsMs * 0.85 + stm_ms(stm_diff(t1, t0)) * 0.15;
    g_profCssMs = g_profCssMs * 0.85 + stm_ms(stm_diff(t2, t1)) * 0.15;
    g_profYogaMs = g_profYogaMs * 0.85 + stm_ms(stm_diff(t3, t2)) * 0.15;
    g_profTrMs = g_profTrMs * 0.85 + stm_ms(stm_diff(t3b, t3)) * 0.15;
    g_profRenderMs = g_profRenderMs * 0.85 + stm_ms(stm_diff(t4, t3b)) * 0.15;
}

// action: 0=down, 1=move, 2=up, 3=cancel (physX/physY = framebuffer fiziksel piksel koordinati)
void dispatchPointerRaw(int action, float physX, float physY) {
    if (!g_doc.root) return;
    if (g_hovered && !isElementInTree(g_doc.root.get(), g_hovered)) g_hovered = nullptr;
    if (g_pressed && !isElementInTree(g_doc.root.get(), g_pressed)) g_pressed = nullptr;

#if defined(__ANDROID__)
    float dpi = g_androidDpi > 0.f ? g_androidDpi : 1.f;
    float vpW = static_cast<float>(g_androidW) / dpi;
    float vpH = static_cast<float>(g_androidH) / dpi;
#else
    float dpi = sapp_dpi_scale();
    float vpW = sapp_widthf() / dpi;
    float vpH = sapp_heightf() / dpi;
#endif
    float fitScale = 1.f, logicalW = vpW, logicalH = vpH;
    computeFitViewport(vpW, vpH, g_doc.designWidth, g_doc.designHeight, fitScale, logicalW, logicalH);

    float inv = 1.f / (dpi * fitScale);
    float px = physX * inv;
    float py = physY * inv;

    if (action == 0) {
        dc::Element* h = g_doc.root->hitTest(px, py);
        g_scrollTarget = findScrollableAncestor(h);
        g_scrollDragging = false;
        g_scrollDownX = g_scrollLastX = px;
        g_scrollDownY = g_scrollLastY = py;
        g_scrollLastTicks = stm_now();
        if (g_scrollTarget) {
            g_scrollTarget->scrollVelX = g_scrollTarget->scrollVelY = 0.f;
            if (g_momentumTarget == g_scrollTarget) g_momentumTarget = nullptr;
        }
        updatePseudoChain(g_doc.root.get(), g_pressed, h, &dc::Element::active, g_styleDirty);
        if (h)
            dc::DomBindings::dispatchPointerEvent(g_js.ctx(), h, "pointerdown", px, py);
    } else if (action == 1) {
        if (g_scrollTarget && (g_pressed || g_scrollDragging) && isElementInTree(g_doc.root.get(), g_scrollTarget)) {
            if (!g_scrollDragging) {
                bool canX = g_scrollTarget->maxScrollX() > 0.5f && std::fabs(px - g_scrollDownX) > 6.f;
                bool canY = g_scrollTarget->maxScrollY() > 0.5f && std::fabs(py - g_scrollDownY) > 6.f;
                if (canX || canY) {
                    g_scrollDragging = true;
                    updatePseudoChain(g_doc.root.get(), g_pressed, nullptr, &dc::Element::active, g_styleDirty);
                }
            }
            if (g_scrollDragging) {
                uint64_t nowT = stm_now();
                float dt = std::max(0.004f, static_cast<float>(stm_sec(stm_diff(nowT, g_scrollLastTicks))));
                float dx = px - g_scrollLastX;
                float dy = py - g_scrollLastY;
                g_scrollLastX = px; g_scrollLastY = py; g_scrollLastTicks = nowT;
                if (g_scrollTarget->setScroll(g_scrollTarget->scrollX - dx, g_scrollTarget->scrollY - dy)) {
                    g_scrollSyncNeeded = true;
                    dc::DomBindings::dispatchScrollEvent(g_js.ctx(), g_scrollTarget);
                }
                g_scrollTarget->scrollVelX = g_scrollTarget->scrollVelX * 0.4f + (-dx / dt) * 0.6f;
                g_scrollTarget->scrollVelY = g_scrollTarget->scrollVelY * 0.4f + (-dy / dt) * 0.6f;
                return;
            }
        }
        dc::Element* h = g_doc.root->hitTest(px, py);
        updatePseudoChain(g_doc.root.get(), g_hovered, h, &dc::Element::hovered, g_styleDirty);
        if (g_pressed)
            dc::DomBindings::dispatchPointerEvent(g_js.ctx(), g_pressed, "pointermove", px, py);
        else if (h)
            dc::DomBindings::dispatchPointerEvent(g_js.ctx(), h, "pointermove", px, py);
    } else {
        bool wasScrollDrag = g_scrollDragging;
        if (wasScrollDrag && g_scrollTarget && isElementInTree(g_doc.root.get(), g_scrollTarget)) {
            g_momentumTarget = g_scrollTarget;
        }
        g_scrollDragging = false;
        g_scrollTarget = nullptr;

        bool fireClick = (action == 2) && !wasScrollDrag;
        dc::Element* upHit = g_doc.root->hitTest(px, py);
        dc::Element* upTarget = g_pressed ? g_pressed : upHit;
        if (upTarget)
            dc::DomBindings::dispatchPointerEvent(g_js.ctx(), upTarget, action == 3 ? "pointercancel" : "pointerup", px, py);
        dc::Element* prevPressed = g_pressed;
        updatePseudoChain(g_doc.root.get(), g_pressed, nullptr, &dc::Element::active, g_styleDirty);
        if (fireClick && prevPressed && upHit) {
            if (dc::Element* clicked = lowestCommonAncestor(prevPressed, upHit)) {
                if (clicked->tag == "input") focusInput(clicked);
                else if (g_focusedInput) blurInput();
                dc::DomBindings::dispatchPointerEvent(g_js.ctx(), clicked, "click", px, py);
                // Standart <a href="..."> tiklama gecisi (JS zaten baska bir gecis istemediyse)
                if (g_pendingNavUrl.empty() && !g_pendingNavBack) {
                    for (auto* a = clicked; a; a = a->parent) {
                        if (a->tag == "a") {
                            std::string href = a->getAttr("href");
                            if (!href.empty() && href[0] != '#') {
                                g_pendingNavUrl = href;
                                break;
                            }
                        }
                    }
                }
            }
        }
    }
}

void dispatchScrollWheel(float physX, float physY, float wheelX, float wheelY) {
    if (!g_doc.root) return;
#if defined(__ANDROID__)
    float dpi = g_androidDpi > 0.f ? g_androidDpi : 1.f;
    float vpW = static_cast<float>(g_androidW) / dpi;
    float vpH = static_cast<float>(g_androidH) / dpi;
#else
    float dpi = sapp_dpi_scale();
    float vpW = sapp_widthf() / dpi;
    float vpH = sapp_heightf() / dpi;
#endif
    float fitScale = 1.f, logicalW = vpW, logicalH = vpH;
    computeFitViewport(vpW, vpH, g_doc.designWidth, g_doc.designHeight, fitScale, logicalW, logicalH);
    float inv = 1.f / (dpi * fitScale);
    dc::Element* h = g_doc.root->hitTest(physX * inv, physY * inv);
    if (dc::Element* sc = findScrollableAncestor(h)) {
        if (sc->setScroll(sc->scrollX - wheelX * 48.f, sc->scrollY - wheelY * 48.f)) {
            g_scrollSyncNeeded = true;
            dc::DomBindings::dispatchScrollEvent(g_js.ctx(), sc);
        }
    }
}

#if !defined(__ANDROID__)
void onEvent(const sapp_event* ev) {
    if (ev->type == SAPP_EVENTTYPE_CHAR && g_focusedInput && isElementInTree(g_doc.root.get(), g_focusedInput)) {
        uint32_t cp = ev->char_code;
        if (cp >= 32 && cp != 127) {
            std::string ml = g_focusedInput->getAttr("maxlength");
            int maxLen = ml.empty() ? 0 : std::atoi(ml.c_str());
            bool allowNum = (g_focusedInput->getAttr("type") != "number") || (cp >= '0' && cp <= '9') || cp == '.' || cp == '-';
            if (allowNum && (maxLen <= 0 || static_cast<int>(g_focusedInput->inputValue.size()) < maxLen)) {
                appendUtf8Char(g_focusedInput->inputValue, cp);
                dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), g_focusedInput, "input");
            }
        }
        return;
    }
    if (ev->type == SAPP_EVENTTYPE_KEY_DOWN) {
        if (g_focusedInput && isElementInTree(g_doc.root.get(), g_focusedInput)) {
            if (ev->key_code == SAPP_KEYCODE_BACKSPACE) {
                if (!g_focusedInput->inputValue.empty()) {
                    popUtf8Char(g_focusedInput->inputValue);
                    dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), g_focusedInput, "input");
                }
                return;
            }
            if (ev->key_code == SAPP_KEYCODE_ENTER || ev->key_code == SAPP_KEYCODE_KP_ENTER) {
                dc::Element* el = g_focusedInput;
                dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), el, "change");
                blurInput();
                return;
            }
            if (ev->key_code == SAPP_KEYCODE_ESCAPE) {
                blurInput();
                return;
            }
        } else if (ev->key_code == SAPP_KEYCODE_ESCAPE) {
            sapp_request_quit();
            return;
        }
    }
    if (ev->type == SAPP_EVENTTYPE_RESUMED) {
        dispatchAppLifecycle(true);
        return;
    }
    if (ev->type == SAPP_EVENTTYPE_SUSPENDED) {
        dispatchAppLifecycle(false);
        return;
    }
    if (ev->type == SAPP_EVENTTYPE_MOUSE_SCROLL) {
        dispatchScrollWheel(ev->mouse_x, ev->mouse_y, ev->scroll_x, ev->scroll_y);
        return;
    }
    if (ev->type == SAPP_EVENTTYPE_MOUSE_MOVE) {
        dispatchPointerRaw(1, ev->mouse_x, ev->mouse_y);
    } else if (ev->type == SAPP_EVENTTYPE_MOUSE_DOWN && ev->mouse_button == SAPP_MOUSEBUTTON_LEFT) {
        dispatchPointerRaw(0, ev->mouse_x, ev->mouse_y);
    } else if (ev->type == SAPP_EVENTTYPE_MOUSE_UP && ev->mouse_button == SAPP_MOUSEBUTTON_LEFT) {
        dispatchPointerRaw(2, ev->mouse_x, ev->mouse_y);
    } else if (ev->num_touches > 0) {
        if (ev->type == SAPP_EVENTTYPE_TOUCHES_BEGAN) dispatchPointerRaw(0, ev->touches[0].pos_x, ev->touches[0].pos_y);
        else if (ev->type == SAPP_EVENTTYPE_TOUCHES_MOVED) dispatchPointerRaw(1, ev->touches[0].pos_x, ev->touches[0].pos_y);
        else if (ev->type == SAPP_EVENTTYPE_TOUCHES_ENDED) dispatchPointerRaw(2, ev->touches[0].pos_x, ev->touches[0].pos_y);
        else if (ev->type == SAPP_EVENTTYPE_TOUCHES_CANCELLED) dispatchPointerRaw(3, ev->touches[0].pos_x, ev->touches[0].pos_y);
    }
}
#endif

void onCleanup() {
    dc::AudioBindings::shutdown(g_js.ctx());
    dc::DomBindings::shutdown(g_js.ctx());
    dc::NetBindings::shutdown(g_js.ctx());
    de_music_shutdown();
    g_doc.root.reset();
    g_fonts.shutdown();
    g_textures.shutdown();
    g_models.shutdown();
    g_renderer.shutdown();
    g_js.shutdown();
    sg_shutdown();
}

} // namespace

#if defined(__ANDROID__)
extern "C" {

JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* vm, void*) {
    g_androidVm = vm;
    JNIEnv* env = nullptr;
    if (vm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK)
        return JNI_ERR;
    if (jclass c = env->FindClass("com/digitoy/host/Net")) {
        de_android_net_bind(vm, env, c);
        env->DeleteLocalRef(c);
    } else env->ExceptionClear();
    if (jclass c = env->FindClass("com/digitoy/host/Prefs")) {
        de_android_prefs_bind(vm, env, c);
        env->DeleteLocalRef(c);
    } else env->ExceptionClear();
    if (jclass c = env->FindClass("com/digitoy/host/Music")) {
        de_android_music_bind(vm, env, c);
        env->DeleteLocalRef(c);
    } else env->ExceptionClear();
    if (jclass c = env->FindClass("com/digitoy/client/MainActivity")) {
        g_mainActCls = static_cast<jclass>(env->NewGlobalRef(c));
        g_jmShowKb = env->GetStaticMethodID(c, "showKeyboard",
            "(Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;I)V");
        g_jmHideKb = env->GetStaticMethodID(c, "hideKeyboard", "()V");
        g_jmCopyText = env->GetStaticMethodID(c, "copyText", "(Ljava/lang/String;)V");
        g_jmReadClip = env->GetStaticMethodID(c, "readClipboardText", "()Ljava/lang/String;");
        env->DeleteLocalRef(c);
        if (env->ExceptionCheck()) { env->ExceptionClear(); g_jmShowKb = nullptr; g_jmHideKb = nullptr; g_jmCopyText = nullptr; g_jmReadClip = nullptr; }
    } else env->ExceptionClear();
    return JNI_VERSION_1_6;
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeInputChanged(JNIEnv* env, jclass, jstring jText) {
    if (!g_focusedInput || !isElementInTree(g_doc.root.get(), g_focusedInput)) return;
    const char* s = jText ? env->GetStringUTFChars(jText, nullptr) : "";
    if (s) {
        g_focusedInput->inputValue = s;
        if (jText) env->ReleaseStringUTFChars(jText, s);
        if (g_js.ctx()) dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), g_focusedInput, "input");
    }
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeInputSubmit(JNIEnv* env, jclass, jstring jText) {
    if (!g_focusedInput || !isElementInTree(g_doc.root.get(), g_focusedInput)) return;
    const char* s = jText ? env->GetStringUTFChars(jText, nullptr) : "";
    if (s) {
        g_focusedInput->inputValue = s;
        if (jText) env->ReleaseStringUTFChars(jText, s);
    }
    dc::Element* el = g_focusedInput;
    if (g_js.ctx()) {
        dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), el, "input");
        dc::DomBindings::dispatchSimpleEvent(g_js.ctx(), el, "change");
    }
    blurInput();
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeInputDismiss(JNIEnv*, jclass) {
    blurInput();
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeInit(
    JNIEnv* env, jclass, jobject appCtx, jobject assetMgr, jstring filesDir, jint w, jint h, jfloat density)
{
    dc::setAndroidDeviceKeyContext(g_androidVm, env, appCtx);
    g_androidAssets = AAssetManager_fromJava(env, assetMgr);
    if (filesDir) {
        const char* s = env->GetStringUTFChars(filesDir, nullptr);
        if (s) {
            g_androidFilesDir = s;
            env->ReleaseStringUTFChars(filesDir, s);
        }
    }
    g_androidW = w > 0 ? w : 1280;
    g_androidH = h > 0 ? h : 720;
    g_androidDpi = density > 0.f ? density : 1.f;
    onInit();
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeResize(JNIEnv*, jclass, jint w, jint h) {
    g_androidW = w > 0 ? w : 1;
    g_androidH = h > 0 ? h : 1;
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeFrame(JNIEnv*, jclass) {
    onFrame();
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeTouch(JNIEnv*, jclass, jint action, jfloat x, jfloat y) {
    dispatchPointerRaw(action, x, y);
}

JNIEXPORT void JNICALL Java_com_digitoy_client_MainActivity_nativeLifecycle(JNIEnv*, jclass, jboolean resumed) {
    dispatchAppLifecycle(resumed != JNI_FALSE);
}

} // extern "C"
#else
// Minimal digitoy.json okuyucu (harici JSON kutuphanesi gerektirmez).
struct DigitoyProjectConfig {
    std::string name;
    std::string entry;
    int width = 0;
    int height = 0;
};

static std::string extractJsonString(const std::string& json, const char* key) {
    std::string pat = std::string("\"") + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return {};
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return {};
    pos = json.find('"', pos + 1);
    if (pos == std::string::npos) return {};
    size_t end = json.find('"', pos + 1);
    if (end == std::string::npos) return {};
    return json.substr(pos + 1, end - pos - 1);
}

static int extractJsonInt(const std::string& json, const char* key) {
    std::string pat = std::string("\"") + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return 0;
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return 0;
    pos++;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) pos++;
    return std::atoi(json.c_str() + pos);
}

static bool loadDigitoyJson(const fs::path& jsonPath, DigitoyProjectConfig& out) {
    std::ifstream f(jsonPath);
    if (!f) return false;
    std::ostringstream ss;
    ss << f.rdbuf();
    std::string s = ss.str();
    out.name = extractJsonString(s, "name");
    out.entry = extractJsonString(s, "entry");
    out.width = extractJsonInt(s, "width");
    out.height = extractJsonInt(s, "height");
    return true;
}

static fs::path resolveEntryTarget(const fs::path& rawTarget, DigitoyProjectConfig* outCfg = nullptr) {
    fs::path p = rawTarget.empty() ? fs::current_path() : rawTarget;
    if (fs::is_directory(p)) {
        fs::path cfgPath = p / "digitoy.json";
        if (fs::exists(cfgPath)) {
            DigitoyProjectConfig cfg;
            if (loadDigitoyJson(cfgPath, cfg)) {
                if (outCfg) *outCfg = cfg;
                return (p / (cfg.entry.empty() ? std::string("index.html") : cfg.entry)).lexically_normal();
            }
        }
        fs::path idx = p / "index.html";
        if (fs::exists(idx)) return idx.lexically_normal();
        return {};
    }
    if (p.filename() == "digitoy.json" && fs::exists(p)) {
        DigitoyProjectConfig cfg;
        if (loadDigitoyJson(p, cfg)) {
            if (outCfg) *outCfg = cfg;
            return (p.parent_path() / (cfg.entry.empty() ? std::string("index.html") : cfg.entry)).lexically_normal();
        }
    }
    return fs::exists(p) ? p.lexically_normal() : fs::path{};
}

static void printUsage() {
    std::printf(
        "DigitoyClient — standalone HTML/CSS/JS+TS native runtime & packager\n"
        "Usage:\n"
        "  digitoyclient <projectDir | digitoy.json | entry.html | game.pak> [options]\n"
        "  digitoyclient --pack <projectDir | digitoy.json | entry.html> <out.pak>\n"
        "  digitoyclient --bake-font <in.ttf> <out.dmtf>\n"
        "  digitoyclient --selftest\n"
        "Options:\n"
        "  --watch          Hot-reload on .html/.css/.js/.fx changes\n"
        "  --width <px>     Override window width\n"
        "  --height <px>    Override window height\n"
        "  --title <text>   Override window title\n"
        "  --help, -h       Show this help\n");
}

#if defined(_WIN32)
static LONG WINAPI onUnhandledCrash(EXCEPTION_POINTERS* ep) {
    DWORD code = ep && ep->ExceptionRecord ? ep->ExceptionRecord->ExceptionCode : 0;
    void* addr = ep && ep->ExceptionRecord ? ep->ExceptionRecord->ExceptionAddress : nullptr;
    std::fprintf(stderr, "\n[CRASH] Unhandled SEH exception 0x%08lX at %p\n",
                 static_cast<unsigned long>(code), addr);
    std::fflush(stderr);
    std::ofstream f("crash.log", std::ios::app);
    if (f) {
        f << "[CRASH] code=0x" << std::hex << code << " addr=" << addr << "\n";
    }
    return EXCEPTION_EXECUTE_HANDLER;
}
#endif

int main(int argc, char* argv[]) {
#if defined(_WIN32)
    SetUnhandledExceptionFilter(onUnhandledCrash);
#endif
    bool titleOverridden = false, sizeOverridden = false;
    for (int i = 1; i < argc; i++) {
        if (std::strcmp(argv[i], "--help") == 0 || std::strcmp(argv[i], "-h") == 0) {
            printUsage();
            return 0;
        }
        if (std::strcmp(argv[i], "--selftest") == 0)
            return runSelfTest();
        if (std::strcmp(argv[i], "--bake-font") == 0 && i + 2 < argc) {
            dc::MtsdfFont f;
            if (!f.loadFromTtf(argv[i + 1], 48, 6.0f)) {
                std::fprintf(stderr, "[bake-font] Cannot load TTF: %s\n", argv[i + 1]);
                return 1;
            }
            if (!f.saveBaked(argv[i + 2])) {
                std::fprintf(stderr, "[bake-font] Cannot save DMTF: %s\n", argv[i + 2]);
                return 1;
            }
            std::printf("[bake-font] OK %s -> %s (%dx%d)\n", argv[i + 1], argv[i + 2], f.atlasW(), f.atlasH());
            return 0;
        }
        if (std::strcmp(argv[i], "--pack") == 0 && i + 2 < argc) {
            bool modMode = false;
            int argIdx = i + 1;
            if (std::strcmp(argv[argIdx], "--module") == 0 && i + 3 < argc) {
                modMode = true;
                argIdx++;
            }
            fs::path entry = resolveEntryTarget(argv[argIdx]);
            if (entry.empty() && fs::exists(argv[argIdx]) && fs::is_regular_file(argv[argIdx]))
                entry = fs::path(argv[argIdx]);
            if (entry.empty()) {
                std::fprintf(stderr, "[pack] Cannot resolve entry from: %s\n", argv[argIdx]);
                return 1;
            }
            const char* outPath = argv[argIdx + 1];
            auto rep = dc::PakBuilder::build(entry.string(), outPath, modMode);
            if (!rep.ok) {
                std::fprintf(stderr, "[pack] FAIL: %s\n", rep.error.c_str());
                return 1;
            }
            std::printf("[pack%s] OK -> %s (%d files, %d fonts, %d fx, %d imgs, %.1f KB)\n",
                        modMode ? ":module" : "", outPath, rep.fileCount, rep.fontCount, rep.fxCount, rep.imageCount,
                        static_cast<double>(rep.totalBytes) / 1024.0);
            for (const auto& p : rep.packedPaths)
                std::printf("  + %s\n", p.c_str());
            return 0;
        }
        if (std::strcmp(argv[i], "--watch") == 0) { g_watchEnabled = true; continue; }
        if (std::strcmp(argv[i], "--width") == 0 && i + 1 < argc) { g_windowW = std::atoi(argv[++i]); sizeOverridden = true; continue; }
        if (std::strcmp(argv[i], "--height") == 0 && i + 1 < argc) { g_windowH = std::atoi(argv[++i]); sizeOverridden = true; continue; }
        if (std::strcmp(argv[i], "--title") == 0 && i + 1 < argc) { g_windowTitle = argv[++i]; titleOverridden = true; continue; }
        g_entryPath = argv[i];
    }

    DigitoyProjectConfig cfg;
    fs::path resolved = resolveEntryTarget(g_entryPath, &cfg);
    if (resolved.empty()) {
        if (!g_entryPath.empty())
            std::fprintf(stderr, "[digitoyclient] Target not found: %s\n\n", g_entryPath.c_str());
        printUsage();
        return 1;
    }
    g_entryPath = resolved.string();
    if (!titleOverridden && !cfg.name.empty()) g_windowTitle = cfg.name;
    if (!sizeOverridden) {
        if (cfg.width > 0) g_windowW = cfg.width;
        if (cfg.height > 0) g_windowH = cfg.height;
    }

    sapp_desc desc{};
    desc.init_cb = onInit;
    desc.frame_cb = onFrame;
    desc.event_cb = onEvent;
    desc.cleanup_cb = onCleanup;
    desc.width = g_windowW;
    desc.height = g_windowH;
    desc.window_title = g_windowTitle.c_str();
    desc.high_dpi = true;
    desc.logger.func = slog_func;
    sapp_run(&desc);
    return 0;
}
#endif
