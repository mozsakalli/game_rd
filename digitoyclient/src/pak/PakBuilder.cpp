#include "pak/PakBuilder.h"
#include "pak/PakArchive.h"
#include "dom/CssEngine.h"
#include "dom/HtmlParser.h"
#include "render/AtlasPacker.h"
#include "render/MtsdfFont.h"
#include "stb_image.h"
#define STB_IMAGE_WRITE_IMPLEMENTATION
#include "stb_image_write.h"

#include <algorithm>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <queue>
#include <set>
#include <sstream>
#include <unordered_map>

namespace fs = std::filesystem;

namespace dc {

namespace {

std::string toLowerStr(std::string s) {
    for (char& c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

std::string readFileText(const fs::path& p) {
    std::ifstream f(p, std::ios::binary);
    if (!f) return {};
    std::ostringstream ss;
    ss << f.rdbuf();
    return ss.str();
}

bool readFileBytes(const fs::path& p, std::vector<uint8_t>& out) {
    std::ifstream f(p, std::ios::binary | std::ios::ate);
    if (!f) return false;
    std::streamsize sz = f.tellg();
    if (sz < 0) return false;
    f.seekg(0, std::ios::beg);
    out.resize(static_cast<size_t>(sz));
    return sz == 0 || static_cast<bool>(f.read(reinterpret_cast<char*>(out.data()), sz));
}

// Metin icinden tirnakli relatif yollari cikarir (import/export from '...', location.href='...', url(...))
void extractQuotedPaths(const std::string& src, const char* anchor, std::vector<std::string>& out) {
    size_t pos = 0;
    const size_t alen = std::strlen(anchor);
    while ((pos = src.find(anchor, pos)) != std::string::npos) {
        pos += alen;
        while (pos < src.size() && (src[pos] == ' ' || src[pos] == '\t' || src[pos] == '=' || src[pos] == '('))
            pos++;
        if (pos >= src.size()) break;
        char q = src[pos];
        if (q == '\'' || q == '"') {
            size_t end = src.find(q, pos + 1);
            if (end != std::string::npos && end > pos + 1) {
                std::string val = src.substr(pos + 1, end - pos - 1);
                if (val.rfind("http://", 0) != 0 && val.rfind("https://", 0) != 0 && val.rfind("data:", 0) != 0)
                    out.push_back(std::move(val));
                pos = end + 1;
            }
        } else if (std::strcmp(anchor, "url") == 0) {
            size_t end = src.find(')', pos);
            if (end != std::string::npos && end > pos) {
                std::string val = src.substr(pos, end - pos);
                while (!val.empty() && std::isspace(static_cast<unsigned char>(val.back()))) val.pop_back();
                if (!val.empty() && val.rfind("http", 0) != 0 && val.rfind("data:", 0) != 0)
                    out.push_back(std::move(val));
                pos = end + 1;
            }
        }
    }
}

void extractCssFilters(const std::string& css, std::vector<std::string>& outFxNames) {
    std::string low = toLowerStr(css);
    size_t pos = 0;
    while ((pos = low.find("filter:", pos)) != std::string::npos) {
        if (pos > 0 && (std::isalnum(static_cast<unsigned char>(low[pos - 1])) || low[pos - 1] == '-' || low[pos - 1] == '_')) {
            pos += 7;
            continue;
        }
        pos += 7;
        while (pos < low.size() && std::isspace(static_cast<unsigned char>(low[pos]))) pos++;
        size_t end = pos;
        while (end < low.size() && (std::isalnum(static_cast<unsigned char>(low[end])) || low[end] == '_' || low[end] == '-'))
            end++;
        if (end > pos) {
            std::string name = low.substr(pos, end - pos);
            if (name != "none" && name != "url") outFxNames.push_back(std::move(name));
        }
        pos = end;
    }
}

void extractFilterDecls(const std::string& css, const fs::path& baseDir,
                        std::unordered_map<std::string, fs::path>& outDecls) {
    std::string low = toLowerStr(css);
    size_t pos = 0;
    while ((pos = low.find("@filter", pos)) != std::string::npos) {
        size_t afterAt = pos + 7;
        if (afterAt >= css.size() || !std::isspace(static_cast<unsigned char>(css[afterAt]))) {
            pos = afterAt;
            continue;
        }
        size_t semi = css.find(';', afterAt);
        if (semi == std::string::npos) break;
        size_t ns = afterAt;
        while (ns < semi && std::isspace(static_cast<unsigned char>(css[ns]))) ns++;
        size_t ne = ns;
        while (ne < semi && !std::isspace(static_cast<unsigned char>(css[ne]))) ne++;
        std::string name = toLowerStr(css.substr(ns, ne - ns));
        if (name.size() >= 2 && (name.front() == '"' || name.front() == '\''))
            name = name.substr(1, name.size() - 2);
        size_t u = low.find("url(", ne);
        if (!name.empty() && u != std::string::npos && u < semi) {
            size_t ue = css.find(')', u + 4);
            if (ue != std::string::npos && ue < semi) {
                std::string raw = css.substr(u + 4, ue - (u + 4));
                while (!raw.empty() && std::isspace(static_cast<unsigned char>(raw.front()))) raw.erase(raw.begin());
                while (!raw.empty() && std::isspace(static_cast<unsigned char>(raw.back()))) raw.pop_back();
                if (raw.size() >= 2 && (raw.front() == '"' || raw.front() == '\''))
                    raw = raw.substr(1, raw.size() - 2);
                if (!raw.empty())
                    outDecls[name] = (baseDir / raw).lexically_normal();
            }
        }
        pos = semi + 1;
    }
}

void collectHtmlElementRefs(const Element* el, std::vector<std::string>& outImgs, std::vector<std::string>& outLinks) {
    if (!el) return;
    if (el->tag == "img" || el->tag == "model-viewer") {
        std::string src = el->getAttr("src");
        if (!src.empty()) outImgs.push_back(src);
    } else if (el->tag == "a") {
        std::string href = el->getAttr("href");
        if (!href.empty() && href[0] != '#') outLinks.push_back(href);
    }
    std::string onclk = el->getAttr("onclick");
    if (!onclk.empty()) {
        extractQuotedPaths(onclk, "location.href", outLinks);
        extractQuotedPaths(onclk, "location.assign", outLinks);
    }
    for (const auto& ch : el->children)
        collectHtmlElementRefs(ch.get(), outImgs, outLinks);
}

struct DpkHeader {
    char magic[4];
    uint32_t version;
    uint32_t entryCount;
    uint32_t indexOffset;
};

} // namespace

PakBuildReport PakBuilder::build(const std::string& entryHtmlPath, const std::string& outPakPath, bool moduleMode) {
    PakBuildReport rep{};
    fs::path entryAbs = fs::absolute(entryHtmlPath).lexically_normal();
    if (!fs::exists(entryAbs)) {
        rep.error = "Entry file not found: " + entryAbs.string();
        return rep;
    }
    fs::path rootDir = entryAbs.parent_path();
    std::string entryRel = PakArchive::normalizePath(entryAbs.filename().string());

    struct QueueItem { fs::path full; std::string pakKey; };
    std::queue<QueueItem> q;
    std::set<std::string> visited;
    std::vector<std::pair<std::string, std::vector<uint8_t>>> blobs;

    auto enqueueRel = [&](const fs::path& fromDir, const std::string& ref) {
        if (ref.empty() || ref.rfind("http://", 0) == 0 || ref.rfind("https://", 0) == 0) return;
        fs::path abs = (fromDir / ref).lexically_normal();
        std::error_code ec;
        fs::path rel = fs::relative(abs, rootDir, ec);
        if (ec) return;
        // --module: ana oyundaki dosyalara/asset'lere (../) asla sizma olmaz
        if (moduleMode && rel.string().rfind("..", 0) == 0) return;
        std::string norm = PakArchive::normalizePath(rel.string());
        if (norm.empty()) return;
        if (visited.insert(norm).second)
            q.push({std::move(abs), std::move(norm)});
    };

    auto addBlob = [&](const std::string& key, std::vector<uint8_t> data) {
        std::string norm = PakArchive::normalizePath(key);
        for (const auto& b : blobs)
            if (b.first == norm) return;
        blobs.emplace_back(norm, std::move(data));
    };

    // __entry__ metaverisi: pak acilinca hangi HTML'in baslatilacagini tasir
    {
        std::vector<uint8_t> eb(entryRel.begin(), entryRel.end());
        blobs.emplace_back("__entry__", std::move(eb));
    }

    visited.insert(entryRel);
    q.push({entryAbs, entryRel});

    // esbuild tarafindan tree-shake edilerek uretilen dist/assets/ varliklarini (png/jpg/svg/audio/glb) kuyruga ekle
    {
        fs::path distAssets = rootDir / "dist" / "assets";
        std::error_code ec;
        if (fs::exists(distAssets, ec) && fs::is_directory(distAssets, ec)) {
            for (const auto& ent : fs::recursive_directory_iterator(distAssets, ec)) {
                if (!ent.is_regular_file(ec)) continue;
                fs::path rel = fs::relative(ent.path(), rootDir, ec);
                if (ec) continue;
                std::string norm = PakArchive::normalizePath(rel.string());
                if (!norm.empty() && visited.insert(norm).second)
                    q.push({ent.path(), std::move(norm)});
            }
        }
    }

    std::set<std::string> wantedFx;
    std::unordered_map<std::string, fs::path> filterDecls;
    struct FontDeclItem { std::string family; fs::path fullPath; };
    std::vector<FontDeclItem> fontDecls;
    std::set<std::string> seenFontFamilies;
    struct RawSprite { std::string relPath; int w, h; std::vector<uint8_t> rgba; };
    std::vector<RawSprite> sprites;

    auto collectFontFaces = [&](const std::string& cssText, const fs::path& baseDir) {
        if (moduleMode) return; // Moduller ana oyunun fontlarini kullanir, tekrar pisirmez!
        CssEngine tmpCss;
        tmpCss.addStylesheet(cssText, baseDir.string());
        for (const auto& ff : tmpCss.fontFaces()) {
            std::string fam = toLowerStr(ff.family);
            if (fam.empty() || !seenFontFamilies.insert(fam).second) continue;
            fs::path b = ff.baseDir.empty() ? baseDir : fs::path(ff.baseDir);
            fs::path fp = (b / ff.srcUrl).lexically_normal();
            if (fs::exists(fp)) fontDecls.push_back({fam, fp});
        }
    };

    while (!q.empty()) {
        QueueItem item = std::move(q.front());
        q.pop();
        const fs::path& full = item.full;
        const std::string& rel = item.pakKey;
        std::string ext = toLowerStr(full.extension().string());

        // Font (.ttf/.otf): ham fontu PAKETE KOYMA -> ana pak'ta unified ui.datl'a pisirilir, modulde atlanir
        if (ext == ".ttf" || ext == ".otf") {
            if (moduleMode) continue;
            std::string stem = toLowerStr(full.stem().string());
            bool already = false;
            for (const auto& fd : fontDecls) {
                if (fd.fullPath == full) { already = true; break; }
            }
            if (!already && fs::exists(full) && seenFontFamilies.insert(stem).second)
                fontDecls.push_back({stem, full});
            continue;
        }

        if (!fs::exists(full)) continue;

        std::vector<uint8_t> bytes;
        if (!readFileBytes(full, bytes)) continue;

        // Gorseller (.png/.jpg): <=1024px sprite'lari tek atlases/sprites.datl'da birlestir, buyuk arka planlar standalone kalsin
        if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") {
            int sw = 0, sh = 0, comp = 0;
            unsigned char* px = stbi_load_from_memory(bytes.data(), static_cast<int>(bytes.size()), &sw, &sh, &comp, 4);
            if (px && sw > 0 && sh > 0) {
                if (sw <= 1024 && sh <= 1024) {
                    RawSprite sp{};
                    sp.relPath = PakArchive::normalizePath(rel);
                    sp.w = sw; sp.h = sh;
                    sp.rgba.assign(px, px + static_cast<size_t>(sw) * sh * 4);
                    stbi_image_free(px);
                    sprites.push_back(std::move(sp));
                    rep.imageCount++;
                    continue;
                }
                stbi_image_free(px);
            }
            addBlob(rel, std::move(bytes));
            rep.imageCount++;
            continue;
        }

        addBlob(rel, bytes);
        if (ext == ".svg") { rep.imageCount++; continue; }

        std::string text(reinterpret_cast<const char*>(bytes.data()), bytes.size());
        fs::path curDir = full.parent_path();

        if (ext == ".html" || ext == ".htm") {
            auto doc = HtmlParser::parse(text);
            for (const auto& href : doc.stylesheetHrefs)
                enqueueRel(curDir, href);
            for (const auto& sc : doc.scripts) {
                if (!sc.src.empty()) enqueueRel(curDir, sc.src);
                if (!sc.inlineCode.empty()) {
                    std::vector<std::string> refs;
                    extractQuotedPaths(sc.inlineCode, "from", refs);
                    extractQuotedPaths(sc.inlineCode, "location.href", refs);
                    extractQuotedPaths(sc.inlineCode, "location.assign", refs);
                    for (const auto& r : refs) enqueueRel(curDir, r);
                }
            }
            for (const auto& inl : doc.inlineStyles) {
                collectFontFaces(inl, curDir);
                std::vector<std::string> urls, fxs;
                extractQuotedPaths(inl, "url", urls);
                extractQuotedPaths(inl, "@import", urls);
                extractFilterDecls(inl, curDir, filterDecls);
                extractCssFilters(inl, fxs);
                for (const auto& u : urls) {
                    if (toLowerStr(fs::path(u).extension().string()) == ".fx") continue;
                    enqueueRel(curDir, u);
                }
                for (const auto& fx : fxs) wantedFx.insert(fx);
            }
            std::vector<std::string> imgs, links;
            collectHtmlElementRefs(doc.root.get(), imgs, links);
            for (const auto& u : imgs) enqueueRel(curDir, u);
            for (const auto& u : links) enqueueRel(curDir, u);
        } else if (ext == ".css") {
            collectFontFaces(text, curDir);
            std::vector<std::string> urls, fxs;
            extractQuotedPaths(text, "url", urls);
            extractQuotedPaths(text, "@import", urls);
            extractFilterDecls(text, curDir, filterDecls);
            extractCssFilters(text, fxs);
            for (const auto& u : urls) {
                if (toLowerStr(fs::path(u).extension().string()) == ".fx") continue;
                enqueueRel(curDir, u);
            }
            for (const auto& fx : fxs) wantedFx.insert(fx);
        } else if (ext == ".js" || ext == ".mjs") {
            std::vector<std::string> refs;
            extractQuotedPaths(text, "from", refs);
            extractQuotedPaths(text, "location.href", refs);
            extractQuotedPaths(text, "location.assign", refs);
            for (const auto& r : refs) enqueueRel(curDir, r);
        }
    }

    // Unified Paged Atlas (DATL v2): Tum fontlarin TUM cmap glifleri + sol ust UiPieces + sirali UI sprite'lari
    // ayni 2048x2048 MaxRects sayfalarinda paketlenir; <oyun>/.cache/ui.datl hash-cache'i ile dev + pak paylasilir!
    if (!fontDecls.empty() || !sprites.empty()) {
        std::error_code ec;
        uint64_t sig = 1469598103934665603ULL;
        auto mixStr = [&](const std::string& s) {
            for (unsigned char c : s) { sig ^= c; sig *= 1099511628211ULL; }
            sig ^= 0xFF; sig *= 1099511628211ULL;
        };
        auto mixU64 = [&](uint64_t v) { sig ^= v; sig *= 1099511628211ULL; };
        mixU64(3); // DATL v3 (PNG pages)
        for (const auto& fd : fontDecls) {
            mixStr(fd.family);
            mixStr(fd.fullPath.string());
            mixU64(static_cast<uint64_t>(fs::file_size(fd.fullPath, ec)));
            mixU64(static_cast<uint64_t>(fs::last_write_time(fd.fullPath, ec).time_since_epoch().count()));
        }
        for (const auto& sp : sprites) {
            mixStr(sp.relPath);
            mixU64(static_cast<uint64_t>(sp.w));
            mixU64(static_cast<uint64_t>(sp.h));
            mixU64(static_cast<uint64_t>(sp.rgba.size()));
            if (sp.rgba.size() >= 8) {
                uint64_t head = 0; std::memcpy(&head, sp.rgba.data(), 8); mixU64(head);
            }
        }
        std::string sigStr = std::to_string(sig) + ":" + std::to_string(fontDecls.size()) + ":" + std::to_string(sprites.size());

        fs::path cacheDir = rootDir / ".cache";
        fs::path cacheDatl = cacheDir / "ui.datl";
        fs::path cacheSig = cacheDir / "ui.datl.sig";
        bool cacheHit = false;
        if (fs::exists(cacheDatl, ec) && fs::exists(cacheSig, ec)) {
            std::ifstream sf(cacheSig);
            std::string saved;
            if (sf && std::getline(sf, saved) && saved == sigStr) {
                std::vector<uint8_t> cachedBytes;
                if (readFileBytes(cacheDatl, cachedBytes) && cachedBytes.size() > 20) {
                    rep.fontCount += static_cast<int>(fontDecls.size());
                    addBlob("atlases/ui.datl", std::move(cachedBytes));
                    cacheHit = true;
                }
            }
        }

        if (!cacheHit) {
        // Modullerde yalniz sprite varsa ihtiyaca gore daha kompakt sayfa boyutu sec (512/1024/2048 -> VRAM tasarrufu!)
        int pageSize = 2048;
        if (moduleMode && fontDecls.empty()) {
            size_t totalArea = static_cast<size_t>(UiPieces::kRegionW + 4) * (UiPieces::kRegionH + 4);
            int maxDim = UiPieces::kRegionW + 4;
            for (const auto& sp : sprites) {
                totalArea += static_cast<size_t>(sp.w + 4) * (sp.h + 4);
                maxDim = std::max(maxDim, std::max(sp.w + 4, sp.h + 4));
            }
            if (maxDim <= 512 && totalArea <= 512u * 512u * 75u / 100u) pageSize = 512;
            else if (maxDim <= 1024 && totalArea <= 1024u * 1024u * 75u / 100u) pageSize = 1024;
        }
        PagedAtlasBuilder atlas(pageSize, 2);

        // 1) Tum fontlari siki bounding-box ile Sayfa 0'dan baslayarak ortak atlasa pisir
        struct BakedFont { std::string family; MtsdfFont font; };
        std::vector<BakedFont> bakedFonts;
        bakedFonts.reserve(fontDecls.size());
        for (const auto& fd : fontDecls) {
            BakedFont bf{};
            bf.family = fd.family;
            if (bf.font.bakeIntoPagedAtlas(fd.fullPath.string(), atlas, 40, 5.0f)) {
                bakedFonts.push_back(std::move(bf));
                rep.fontCount++;
            }
        }

        // 2) UI sprite'larini HTML/CSS/JS kesif sirasini koruyarak (ardisik gelenler ayni sayfada!) yerlestir
        struct PlacedSprite { const RawSprite* sp; uint16_t page; int x, y; };
        std::vector<PlacedSprite> placedSprites;
        placedSprites.reserve(sprites.size());
        for (const auto& sp : sprites) {
            int pg = 0, sx = 0, sy = 0;
            if (atlas.pack(sp.w, sp.h, pg, sx, sy)) {
                atlas.blitRgba(pg, sx, sy, sp.w, sp.h, sp.rgba.data());
                placedSprites.push_back({&sp, static_cast<uint16_t>(pg), sx, sy});
            }
        }

        if (!atlas.pages().empty()) {
            std::vector<uint8_t> datl;
            auto appendRaw = [&](const void* src, size_t n) {
                const auto* b = static_cast<const uint8_t*>(src);
                datl.insert(datl.end(), b, b + n);
            };
            uint32_t ver = 3;
            uint32_t pageCnt = static_cast<uint32_t>(atlas.pages().size());
            uint32_t fontCnt = static_cast<uint32_t>(bakedFonts.size());
            uint32_t spriteCnt = static_cast<uint32_t>(placedSprites.size());
            appendRaw("DATL", 4);
            appendRaw(&ver, 4);
            appendRaw(&pageCnt, 4);
            appendRaw(&fontCnt, 4);
            appendRaw(&spriteCnt, 4);

            // Sayfalar (kayipsiz PNG — satir filtresi + zlib ile RLE'den ~4-5x daha kucuk)
            for (const auto& pg : atlas.pages()) {
                int pngLen = 0;
                unsigned char* pngBuf = stbi_write_png_to_mem(
                    pg.rgba.data(), pg.width * 4, pg.width, pg.height, 4, &pngLen);
                int32_t pw = pg.width, ph = pg.height, px0 = pg.piecesX, py0 = pg.piecesY;
                uint32_t plen = (pngBuf && pngLen > 0) ? static_cast<uint32_t>(pngLen) : 0u;
                appendRaw(&pw, 4); appendRaw(&ph, 4);
                appendRaw(&px0, 4); appendRaw(&py0, 4);
                appendRaw(&plen, 4);
                if (pngBuf && plen > 0) {
                    appendRaw(pngBuf, plen);
                    STBIW_FREE(pngBuf);
                }
            }

            // Font tablolari
            for (const auto& bf : bakedFonts) {
                uint16_t nlen = static_cast<uint16_t>(bf.family.size());
                appendRaw(&nlen, 2);
                appendRaw(bf.family.data(), nlen);
                int32_t gpx = bf.font.glyphPx();
                float pr = bf.font.pxRange(), asc = bf.font.ascent(), desc = bf.font.descent(), lh = bf.font.lineHeight();
                uint32_t gCnt = static_cast<uint32_t>(bf.font.glyphs().size());
                appendRaw(&gpx, 4); appendRaw(&pr, 4);
                appendRaw(&asc, 4); appendRaw(&desc, 4); appendRaw(&lh, 4);
                appendRaw(&gCnt, 4);
                for (const auto& gk : bf.font.glyphs()) {
                    const auto& g = gk.second;
                    uint8_t hq = g.hasQuad ? 1 : 0;
                    appendRaw(&g.codepoint, 4); appendRaw(&g.page, 2); appendRaw(&hq, 1);
                    appendRaw(&g.u0, 4); appendRaw(&g.v0, 4); appendRaw(&g.u1, 4); appendRaw(&g.v1, 4);
                    appendRaw(&g.planeL, 4); appendRaw(&g.planeT, 4); appendRaw(&g.planeR, 4); appendRaw(&g.planeB, 4);
                    appendRaw(&g.advance, 4);
                }
            }

            // Sprite tablolari
            for (const auto& p : placedSprites) {
                const auto& pg = atlas.pages()[p.page];
                uint16_t nlen = static_cast<uint16_t>(p.sp->relPath.size());
                float u0 = (static_cast<float>(p.x) + 0.5f) / static_cast<float>(pg.width);
                float v0 = (static_cast<float>(p.y) + 0.5f) / static_cast<float>(pg.height);
                float u1 = (static_cast<float>(p.x + p.sp->w) - 0.5f) / static_cast<float>(pg.width);
                float v1 = (static_cast<float>(p.y + p.sp->h) - 0.5f) / static_cast<float>(pg.height);
                int32_t w32 = p.sp->w, h32 = p.sp->h;
                appendRaw(&nlen, 2);
                appendRaw(p.sp->relPath.data(), nlen);
                appendRaw(&p.page, 2);
                appendRaw(&w32, 4); appendRaw(&h32, 4);
                appendRaw(&u0, 4); appendRaw(&v0, 4); appendRaw(&u1, 4); appendRaw(&v1, 4);
            }

            // Cache'e yaz (sonraki dev acilislari ve pak build'leri <20ms!)
            fs::create_directories(cacheDir, ec);
            {
                std::ofstream cf(cacheDatl, std::ios::binary | std::ios::trunc);
                if (cf) cf.write(reinterpret_cast<const char*>(datl.data()), static_cast<std::streamsize>(datl.size()));
                std::ofstream sf(cacheSig, std::ios::trunc);
                if (sf) sf << sigStr;
            }
            addBlob("atlases/ui.datl", std::move(datl));
        }
        }
    }

    // Yalniz CSS'te kullanilan @filter .fx dosyalarini paketle (tree-shaking!)
    for (const auto& name : wantedFx) {
        auto it = filterDecls.find(name);
        if (it == filterDecls.end()) continue;
        std::vector<uint8_t> bytes;
        if (readFileBytes(it->second, bytes)) {
            addBlob("filters/" + name + ".fx", std::move(bytes));
            rep.fxCount++;
        }
    }

    // DPK1 ikili arsivini yaz
    fs::path outP(outPakPath);
    if (outP.has_parent_path()) {
        std::error_code ec;
        fs::create_directories(outP.parent_path(), ec);
    }
    std::ofstream out(outP, std::ios::binary);
    if (!out) {
        rep.error = "Cannot open output pak: " + outPakPath;
        return rep;
    }

    DpkHeader hdr{};
    std::memcpy(hdr.magic, "DPK1", 4);
    hdr.version = 1;
    hdr.entryCount = static_cast<uint32_t>(blobs.size());
    hdr.indexOffset = 0;
    out.write(reinterpret_cast<const char*>(&hdr), sizeof(hdr));

    struct IndexRec { std::string path; uint32_t off; uint32_t sz; uint32_t fl; };
    std::vector<IndexRec> index;
    index.reserve(blobs.size());

    for (const auto& b : blobs) {
        uint32_t off = static_cast<uint32_t>(out.tellp());
        uint32_t rawSz = static_cast<uint32_t>(b.second.size());
        uint32_t storedSz = rawSz;
        uint32_t flags = 0;

        // game_rd PakWriter paritesi: girisler tek tek zlib'lenir; kazanc yoksa ham saklanir (rastgele erisim korunur)
        bool skipCompress = (b.first == "__entry__" || rawSz < 64);
        if (!skipCompress) {
            std::string bext = toLowerStr(fs::path(b.first).extension().string());
            if (bext == ".jpg" || bext == ".jpeg" || bext == ".png" || bext == ".mp3" || bext == ".ogg" || bext == ".datl")
                skipCompress = true;
        }
        if (!skipCompress) {
            int zLen = 0;
            unsigned char* zBuf = stbi_zlib_compress(
                const_cast<unsigned char*>(b.second.data()), static_cast<int>(rawSz), &zLen, 8);
            if (zBuf && zLen > 0 && static_cast<uint32_t>(zLen + 4) < rawSz) {
                out.write(reinterpret_cast<const char*>(&rawSz), 4);
                out.write(reinterpret_cast<const char*>(zBuf), zLen);
                storedSz = static_cast<uint32_t>(zLen + 4);
                flags = 1;
            }
            if (zBuf) STBIW_FREE(zBuf);
        }
        if (flags == 0 && rawSz > 0)
            out.write(reinterpret_cast<const char*>(b.second.data()), static_cast<std::streamsize>(rawSz));
        index.push_back({b.first, off, storedSz, flags});
        if (b.first != "__entry__")
            rep.packedPaths.push_back(b.first);
    }

    hdr.indexOffset = static_cast<uint32_t>(out.tellp());
    for (const auto& r : index) {
        uint16_t nlen = static_cast<uint16_t>(r.path.size());
        out.write(reinterpret_cast<const char*>(&nlen), 2);
        out.write(r.path.data(), nlen);
        out.write(reinterpret_cast<const char*>(&r.off), 4);
        out.write(reinterpret_cast<const char*>(&r.sz), 4);
        out.write(reinterpret_cast<const char*>(&r.fl), 4);
    }

    rep.totalBytes = static_cast<size_t>(out.tellp());
    out.seekp(0, std::ios::beg);
    out.write(reinterpret_cast<const char*>(&hdr), sizeof(hdr));
    out.close();

    rep.ok = true;
    rep.fileCount = static_cast<int>(rep.packedPaths.size());
    return rep;
}

bool PakBuilder::ensureDevAtlas(const std::string& entryHtmlPath, std::string& outAtlasPath) {
    fs::path entry = fs::absolute(fs::path(entryHtmlPath)).lexically_normal();
    if (!fs::exists(entry)) return false;
    fs::path baseDir = entry.parent_path();
    fs::path cacheDir = baseDir / ".cache";
    fs::path cacheDatl = cacheDir / "ui.datl";
    fs::path cacheSig = cacheDir / "ui.datl.sig";
    std::error_code ec;

    // 1) Hizli imza hesapla (TTF'ler + dist/assets/*.{png,jpg} mtime/boyut; degismediyse <1ms cache hit!)
    std::vector<uint8_t> htmlBytes;
    if (!readFileBytes(entry, htmlBytes)) return false;
    std::string htmlText(htmlBytes.begin(), htmlBytes.end());
    auto doc = HtmlParser::parse(htmlText);

    struct FontDecl { std::string family; fs::path fullPath; };
    std::vector<FontDecl> fontDecls;
    std::set<std::string> seenFam;
    auto scanCss = [&](const std::string& cssText, const fs::path& dir) {
        CssEngine tmp;
        tmp.addStylesheet(cssText, dir.string());
        for (const auto& ff : tmp.fontFaces()) {
            std::string fam = toLowerStr(ff.family);
            if (fam.empty() || !seenFam.insert(fam).second) continue;
            fs::path b = ff.baseDir.empty() ? dir : fs::path(ff.baseDir);
            fs::path fp = (b / ff.srcUrl).lexically_normal();
            if (fs::exists(fp, ec)) fontDecls.push_back({fam, fp});
        }
    };
    for (const auto& href : doc.stylesheetHrefs) {
        fs::path cp = (baseDir / href).lexically_normal();
        std::vector<uint8_t> cb;
        if (readFileBytes(cp, cb))
            scanCss(std::string(cb.begin(), cb.end()), cp.parent_path());
    }
    for (const auto& inl : doc.inlineStyles) scanCss(inl, baseDir);

    std::vector<std::pair<std::string, fs::path>> imgFiles;
    fs::path distAssets = baseDir / "dist" / "assets";
    if (fs::exists(distAssets, ec) && fs::is_directory(distAssets, ec)) {
        for (const auto& ent : fs::recursive_directory_iterator(distAssets, ec)) {
            if (!ent.is_regular_file(ec)) continue;
            std::string ext = toLowerStr(ent.path().extension().string());
            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") continue;
            fs::path rel = fs::relative(ent.path(), baseDir, ec);
            if (!ec) imgFiles.push_back({PakArchive::normalizePath(rel.string()), ent.path()});
        }
    }
    std::sort(imgFiles.begin(), imgFiles.end(),
              [](const auto& a, const auto& b) { return a.first < b.first; });

    if (fontDecls.empty() && imgFiles.empty()) return false;

    uint64_t devSig = 1469598103934665603ULL;
    auto mixS = [&](const std::string& s) {
        for (unsigned char c : s) { devSig ^= c; devSig *= 1099511628211ULL; }
        devSig ^= 0xFF; devSig *= 1099511628211ULL;
    };
    auto mixU = [&](uint64_t v) { devSig ^= v; devSig *= 1099511628211ULL; };
    mixU(300); // dev atlas v3 (PNG pages)
    for (const auto& fd : fontDecls) {
        mixS(fd.family); mixS(fd.fullPath.string());
        mixU(static_cast<uint64_t>(fs::file_size(fd.fullPath, ec)));
        mixU(static_cast<uint64_t>(fs::last_write_time(fd.fullPath, ec).time_since_epoch().count()));
    }
    for (const auto& im : imgFiles) {
        mixS(im.first);
        mixU(static_cast<uint64_t>(fs::file_size(im.second, ec)));
        mixU(static_cast<uint64_t>(fs::last_write_time(im.second, ec).time_since_epoch().count()));
    }
    std::string sigStr = "dev:" + std::to_string(devSig);

    fs::path devSigFile = cacheDir / "ui.dev.sig";
    if (fs::exists(cacheDatl, ec) && fs::exists(devSigFile, ec)) {
        std::ifstream sf(devSigFile);
        std::string saved;
        if (sf && std::getline(sf, saved) && saved == sigStr) {
            outAtlasPath = cacheDatl.string();
            return true;
        }
    }

    // 2) Cache yok/bayat -> tum fontlar + <=1024px sprite'lari tek 2048x2048 MaxRects ui.datl'a pisir
    PagedAtlasBuilder atlas(2048, 2);
    struct BakedFont { std::string family; MtsdfFont font; };
    std::vector<BakedFont> bakedFonts;
    for (const auto& fd : fontDecls) {
        BakedFont bf{}; bf.family = fd.family;
        if (bf.font.bakeIntoPagedAtlas(fd.fullPath.string(), atlas, 40, 5.0f))
            bakedFonts.push_back(std::move(bf));
    }

    struct PlacedSp { std::string relPath; uint16_t page; int x, y, w, h; };
    std::vector<PlacedSp> placed;
    for (const auto& im : imgFiles) {
        std::vector<uint8_t> bytes;
        if (!readFileBytes(im.second, bytes)) continue;
        int sw = 0, sh = 0, comp = 0;
        unsigned char* px = stbi_load_from_memory(bytes.data(), static_cast<int>(bytes.size()), &sw, &sh, &comp, 4);
        if (px && sw > 0 && sh > 0) {
            if (sw <= 1024 && sh <= 1024) {
                int pg = 0, sx = 0, sy = 0;
                if (atlas.pack(sw, sh, pg, sx, sy)) {
                    atlas.blitRgba(pg, sx, sy, sw, sh, px);
                    placed.push_back({im.first, static_cast<uint16_t>(pg), sx, sy, sw, sh});
                }
            }
            stbi_image_free(px);
        }
    }
    if (atlas.pages().empty()) return false;

    std::vector<uint8_t> datl;
    auto appendRaw = [&](const void* src, size_t n) {
        const auto* b = static_cast<const uint8_t*>(src);
        datl.insert(datl.end(), b, b + n);
    };
    uint32_t ver = 3, pageCnt = static_cast<uint32_t>(atlas.pages().size()),
             fontCnt = static_cast<uint32_t>(bakedFonts.size()),
             spriteCnt = static_cast<uint32_t>(placed.size());
    appendRaw("DATL", 4); appendRaw(&ver, 4);
    appendRaw(&pageCnt, 4); appendRaw(&fontCnt, 4); appendRaw(&spriteCnt, 4);

    for (const auto& pg : atlas.pages()) {
        int pngLen = 0;
        unsigned char* pngBuf = stbi_write_png_to_mem(
            pg.rgba.data(), pg.width * 4, pg.width, pg.height, 4, &pngLen);
        int32_t pw = pg.width, ph = pg.height, px0 = pg.piecesX, py0 = pg.piecesY;
        uint32_t plen = (pngBuf && pngLen > 0) ? static_cast<uint32_t>(pngLen) : 0u;
        appendRaw(&pw, 4); appendRaw(&ph, 4); appendRaw(&px0, 4); appendRaw(&py0, 4); appendRaw(&plen, 4);
        if (pngBuf && plen > 0) {
            appendRaw(pngBuf, plen);
            STBIW_FREE(pngBuf);
        }
    }
    for (const auto& bf : bakedFonts) {
        uint16_t nlen = static_cast<uint16_t>(bf.family.size());
        appendRaw(&nlen, 2); appendRaw(bf.family.data(), nlen);
        int32_t gpx = bf.font.glyphPx();
        float pr = bf.font.pxRange(), asc = bf.font.ascent(), desc = bf.font.descent(), lh = bf.font.lineHeight();
        uint32_t gCnt = static_cast<uint32_t>(bf.font.glyphs().size());
        appendRaw(&gpx, 4); appendRaw(&pr, 4); appendRaw(&asc, 4); appendRaw(&desc, 4); appendRaw(&lh, 4); appendRaw(&gCnt, 4);
        for (const auto& gk : bf.font.glyphs()) {
            const auto& g = gk.second; uint8_t hq = g.hasQuad ? 1 : 0;
            appendRaw(&g.codepoint, 4); appendRaw(&g.page, 2); appendRaw(&hq, 1);
            appendRaw(&g.u0, 4); appendRaw(&g.v0, 4); appendRaw(&g.u1, 4); appendRaw(&g.v1, 4);
            appendRaw(&g.planeL, 4); appendRaw(&g.planeT, 4); appendRaw(&g.planeR, 4); appendRaw(&g.planeB, 4);
            appendRaw(&g.advance, 4);
        }
    }
    for (const auto& p : placed) {
        const auto& pg = atlas.pages()[p.page];
        uint16_t nlen = static_cast<uint16_t>(p.relPath.size());
        float u0 = (static_cast<float>(p.x) + 0.5f) / static_cast<float>(pg.width);
        float v0 = (static_cast<float>(p.y) + 0.5f) / static_cast<float>(pg.height);
        float u1 = (static_cast<float>(p.x + p.w) - 0.5f) / static_cast<float>(pg.width);
        float v1 = (static_cast<float>(p.y + p.h) - 0.5f) / static_cast<float>(pg.height);
        int32_t w32 = p.w, h32 = p.h;
        appendRaw(&nlen, 2); appendRaw(p.relPath.data(), nlen); appendRaw(&p.page, 2);
        appendRaw(&w32, 4); appendRaw(&h32, 4);
        appendRaw(&u0, 4); appendRaw(&v0, 4); appendRaw(&u1, 4); appendRaw(&v1, 4);
    }

    fs::create_directories(cacheDir, ec);
    {
        std::ofstream cf(cacheDatl, std::ios::binary | std::ios::trunc);
        if (!cf) return false;
        cf.write(reinterpret_cast<const char*>(datl.data()), static_cast<std::streamsize>(datl.size()));
    }
    {
        std::ofstream sf(devSigFile, std::ios::trunc);
        if (sf) sf << sigStr;
    }
    outAtlasPath = cacheDatl.string();
    return true;
}

} // namespace dc
