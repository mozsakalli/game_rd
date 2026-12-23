#include "render/TextureCache.h"
#include "pak/PakArchive.h"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <vector>

#include "stb_image.h"

namespace dc {

namespace {
struct DatlHeader {
    char magic[4]; // "DATL"
    uint32_t version;
    int32_t atlasW;
    int32_t atlasH;
    uint32_t spriteCount;
    uint32_t rleRunCount;
};
} // namespace

TextureCache::~TextureCache() { shutdown(); }

bool TextureCache::loadUnifiedAtlasFromVfs(const std::string& atlasPath, FontTable& fonts) {
    if (!_atlasPages.empty()) return true;
    std::vector<uint8_t> raw;
    if (!AssetVfs::instance().readBytes(atlasPath, raw) || raw.size() < 20)
        return false;

    size_t pos = 0;
    auto readMem = [&](void* dst, size_t n) -> bool {
        if (pos + n > raw.size()) return false;
        std::memcpy(dst, raw.data() + pos, n);
        pos += n;
        return true;
    };

    char magic[4];
    uint32_t ver = 0, pageCnt = 0, fontCnt = 0, spriteCnt = 0;
    if (!readMem(magic, 4) || std::memcmp(magic, "DATL", 4) != 0 ||
        !readMem(&ver, 4) || (ver != 2 && ver != 3) ||
        !readMem(&pageCnt, 4) || !readMem(&fontCnt, 4) || !readMem(&spriteCnt, 4) ||
        pageCnt == 0)
        return false;

    std::vector<AtlasPageView> pages;
    pages.reserve(pageCnt);
    for (uint32_t p = 0; p < pageCnt; p++) {
        int32_t pw = 0, ph = 0, px0 = 0, py0 = 0;
        if (!readMem(&pw, 4) || !readMem(&ph, 4) || !readMem(&px0, 4) || !readMem(&py0, 4))
            return false;
        if (pw <= 0 || ph <= 0 || pw > 8192 || ph > 8192) return false;

        std::vector<uint8_t> rgba;
        if (ver == 3) {
            uint32_t pngLen = 0;
            if (!readMem(&pngLen, 4) || pngLen == 0 || pos + pngLen > raw.size()) return false;
            int dw = 0, dh = 0, comp = 0;
            unsigned char* px = stbi_load_from_memory(raw.data() + pos, static_cast<int>(pngLen), &dw, &dh, &comp, 4);
            pos += pngLen;
            if (!px || dw != pw || dh != ph) {
                if (px) stbi_image_free(px);
                return false;
            }
            rgba.assign(px, px + static_cast<size_t>(pw) * ph * 4);
            stbi_image_free(px);
        } else {
            uint32_t runs = 0;
            if (!readMem(&runs, 4)) return false;
            std::vector<uint16_t> rleCnt(runs);
            std::vector<uint32_t> rleVal(runs);
            if (!readMem(rleCnt.data(), rleCnt.size() * sizeof(uint16_t)) ||
                !readMem(rleVal.data(), rleVal.size() * sizeof(uint32_t)))
                return false;

            const size_t totalPx = static_cast<size_t>(pw) * ph;
            rgba.assign(totalPx * 4, 0);
            uint32_t* dst = reinterpret_cast<uint32_t*>(rgba.data());
            size_t outPos = 0;
            for (uint32_t i = 0; i < runs && outPos < totalPx; i++) {
                size_t end = std::min(totalPx, outPos + rleCnt[i]);
                std::fill(dst + outPos, dst + end, rleVal[i]);
                outPos = end;
            }
        }

        sg_image_desc d{};
        d.width = pw;
        d.height = ph;
        d.pixel_format = SG_PIXELFORMAT_RGBA8;
        d.data.mip_levels[0].ptr = rgba.data();
        d.data.mip_levels[0].size = rgba.size();
        sg_image img = sg_make_image(&d);
        sg_view_desc vd{};
        vd.texture.image = img;
        sg_view view = sg_make_view(&vd);

        AtlasPageView ap{};
        ap.img = img; ap.view = view;
        ap.width = pw; ap.height = ph;
        ap.piecesX = px0; ap.piecesY = py0;
        ap.owned = true;
        pages.push_back(ap);
    }

    // Fontlarin view sahipligi TextureCache'te kalir; FontTable dis sayfa referansi olarak baglar
    std::vector<AtlasPageView> fontPages = pages;
    for (auto& fp : fontPages) fp.owned = false;
    fonts.setExternalPages(std::move(fontPages));

    for (uint32_t fi = 0; fi < fontCnt; fi++) {
        uint16_t nlen = 0;
        if (!readMem(&nlen, 2) || pos + nlen > raw.size()) return false;
        std::string fam(reinterpret_cast<const char*>(raw.data() + pos), nlen);
        pos += nlen;
        int32_t gpx = 40; float pr = 5.f, asc = 0.8f, desc = -0.2f, lh = 1.2f;
        uint32_t gCnt = 0;
        if (!readMem(&gpx, 4) || !readMem(&pr, 4) || !readMem(&asc, 4) || !readMem(&desc, 4) || !readMem(&lh, 4) || !readMem(&gCnt, 4))
            return false;
        auto f = std::make_unique<MtsdfFont>();
        f->initMetrics(gpx, pr, asc, desc, lh);
        for (uint32_t gi = 0; gi < gCnt; gi++) {
            GlyphInfo g{};
            uint8_t hq = 0;
            if (!readMem(&g.codepoint, 4) || !readMem(&g.page, 2) || !readMem(&hq, 1) ||
                !readMem(&g.u0, 4) || !readMem(&g.v0, 4) || !readMem(&g.u1, 4) || !readMem(&g.v1, 4) ||
                !readMem(&g.planeL, 4) || !readMem(&g.planeT, 4) || !readMem(&g.planeR, 4) || !readMem(&g.planeB, 4) ||
                !readMem(&g.advance, 4))
                return false;
            g.hasQuad = (hq != 0);
            f->addGlyph(g);
        }
        fonts.registerExternalFont(fam, std::move(f));
    }

    for (uint32_t si = 0; si < spriteCnt; si++) {
        uint16_t nlen = 0;
        if (!readMem(&nlen, 2) || pos + nlen > raw.size()) return false;
        std::string p(reinterpret_cast<const char*>(raw.data() + pos), nlen);
        pos += nlen;
        uint16_t pgIdx = 0;
        int32_t sw = 0, sh = 0;
        float u0 = 0.f, v0 = 0.f, u1 = 1.f, v1 = 1.f;
        if (!readMem(&pgIdx, 2) || !readMem(&sw, 4) || !readMem(&sh, 4) ||
            !readMem(&u0, 4) || !readMem(&v0, 4) || !readMem(&u1, 4) || !readMem(&v1, 4))
            return false;
        if (pgIdx >= pages.size()) continue;
        TextureEntry te{};
        te.img = pages[pgIdx].img;
        te.view = pages[pgIdx].view;
        te.width = sw; te.height = sh;
        te.u0 = u0; te.v0 = v0; te.u1 = u1; te.v1 = v1;
        te.owned = false;
        _cache[PakArchive::normalizePath(p)] = te;
    }

    _atlasPages = std::move(pages);
    return true;
}

bool TextureCache::loadModuleAtlasFromVfs(const std::string& prefix, const std::string& atlasPath) {
    std::string pfx = PakArchive::normalizePath(prefix);
    if (pfx.empty()) return false;
    unloadModule(pfx);

    std::vector<uint8_t> raw;
    if (!AssetVfs::instance().readBytes(atlasPath, raw) || raw.size() < 20)
        return false;

    size_t pos = 0;
    auto readMem = [&](void* dst, size_t n) -> bool {
        if (pos + n > raw.size()) return false;
        std::memcpy(dst, raw.data() + pos, n);
        pos += n;
        return true;
    };

    char magic[4];
    uint32_t ver = 0, pageCnt = 0, fontCnt = 0, spriteCnt = 0;
    if (!readMem(magic, 4) || std::memcmp(magic, "DATL", 4) != 0 ||
        !readMem(&ver, 4) || (ver != 2 && ver != 3) ||
        !readMem(&pageCnt, 4) || !readMem(&fontCnt, 4) || !readMem(&spriteCnt, 4) ||
        pageCnt == 0)
        return false;

    std::vector<AtlasPageView> pages;
    pages.reserve(pageCnt);
    for (uint32_t p = 0; p < pageCnt; p++) {
        int32_t pw = 0, ph = 0, px0 = 0, py0 = 0;
        if (!readMem(&pw, 4) || !readMem(&ph, 4) || !readMem(&px0, 4) || !readMem(&py0, 4))
            return false;
        if (pw <= 0 || ph <= 0 || pw > 8192 || ph > 8192) return false;

        std::vector<uint8_t> rgba;
        if (ver == 3) {
            uint32_t pngLen = 0;
            if (!readMem(&pngLen, 4) || pngLen == 0 || pos + pngLen > raw.size()) return false;
            int dw = 0, dh = 0, comp = 0;
            unsigned char* px = stbi_load_from_memory(raw.data() + pos, static_cast<int>(pngLen), &dw, &dh, &comp, 4);
            pos += pngLen;
            if (!px || dw != pw || dh != ph) {
                if (px) stbi_image_free(px);
                return false;
            }
            rgba.assign(px, px + static_cast<size_t>(pw) * ph * 4);
            stbi_image_free(px);
        } else {
            uint32_t runs = 0;
            if (!readMem(&runs, 4)) return false;
            std::vector<uint16_t> rleCnt(runs);
            std::vector<uint32_t> rleVal(runs);
            if (!readMem(rleCnt.data(), rleCnt.size() * sizeof(uint16_t)) ||
                !readMem(rleVal.data(), rleVal.size() * sizeof(uint32_t)))
                return false;
            const size_t totalPx = static_cast<size_t>(pw) * ph;
            rgba.assign(totalPx * 4, 0);
            uint32_t* dst = reinterpret_cast<uint32_t*>(rgba.data());
            size_t outPos = 0;
            for (uint32_t i = 0; i < runs && outPos < totalPx; i++) {
                size_t end = std::min(totalPx, outPos + rleCnt[i]);
                std::fill(dst + outPos, dst + end, rleVal[i]);
                outPos = end;
            }
        }

        sg_image_desc d{};
        d.width = pw; d.height = ph;
        d.pixel_format = SG_PIXELFORMAT_RGBA8;
        d.data.mip_levels[0].ptr = rgba.data();
        d.data.mip_levels[0].size = rgba.size();
        sg_image img = sg_make_image(&d);
        sg_view_desc vd{};
        vd.texture.image = img;
        sg_view view = sg_make_view(&vd);

        AtlasPageView ap{};
        ap.img = img; ap.view = view;
        ap.width = pw; ap.height = ph;
        ap.piecesX = px0; ap.piecesY = py0;
        ap.owned = true;
        pages.push_back(ap);
    }

    // Font bloklarini atla (moduller ana oyunun fontlarini kullanir)
    for (uint32_t fi = 0; fi < fontCnt; fi++) {
        uint16_t nlen = 0;
        if (!readMem(&nlen, 2) || pos + nlen + 24 > raw.size()) return false;
        pos += nlen + 20;
        uint32_t gCnt = 0;
        if (!readMem(&gCnt, 4)) return false;
        size_t skip = static_cast<size_t>(gCnt) * (4 + 2 + 1 + 4 * 9);
        if (pos + skip > raw.size()) return false;
        pos += skip;
    }

    std::vector<std::string> keys;
    keys.reserve(spriteCnt);
    for (uint32_t si = 0; si < spriteCnt; si++) {
        uint16_t nlen = 0;
        if (!readMem(&nlen, 2) || pos + nlen > raw.size()) return false;
        std::string p(reinterpret_cast<const char*>(raw.data() + pos), nlen);
        pos += nlen;
        uint16_t pgIdx = 0;
        int32_t sw = 0, sh = 0;
        float u0 = 0.f, v0 = 0.f, u1 = 1.f, v1 = 1.f;
        if (!readMem(&pgIdx, 2) || !readMem(&sw, 4) || !readMem(&sh, 4) ||
            !readMem(&u0, 4) || !readMem(&v0, 4) || !readMem(&u1, 4) || !readMem(&v1, 4))
            return false;
        if (pgIdx >= pages.size()) continue;
        TextureEntry te{};
        te.img = pages[pgIdx].img;
        te.view = pages[pgIdx].view;
        te.width = sw; te.height = sh;
        te.u0 = u0; te.v0 = v0; te.u1 = u1; te.v1 = v1;
        te.owned = false;
        std::string fullKey = PakArchive::normalizePath(pfx + "/" + p);
        _cache[fullKey] = te;
        keys.push_back(std::move(fullKey));
    }

    _modulePages[pfx] = std::move(pages);
    _moduleKeys[pfx] = std::move(keys);
    return true;
}

void TextureCache::unloadModule(const std::string& prefix) {
    std::string pfx = PakArchive::normalizePath(prefix);
    auto kit = _moduleKeys.find(pfx);
    if (kit != _moduleKeys.end()) {
        for (const auto& k : kit->second)
            _cache.erase(k);
        _moduleKeys.erase(kit);
    }
    auto pit = _modulePages.find(pfx);
    if (pit != _modulePages.end()) {
        for (auto& p : pit->second) {
            if (p.owned) {
                if (p.view.id != SG_INVALID_ID) sg_destroy_view(p.view);
                if (p.img.id != SG_INVALID_ID) sg_destroy_image(p.img);
            }
        }
        _modulePages.erase(pit);
    }
}

bool TextureCache::loadAtlasFromVfs(const std::string& atlasPath) {
    if (_atlasImg.id != SG_INVALID_ID) return true;
    std::vector<uint8_t> raw;
    if (!AssetVfs::instance().readBytes(atlasPath, raw) || raw.size() < sizeof(DatlHeader))
        return false;

    size_t pos = 0;
    auto readMem = [&](void* dst, size_t n) -> bool {
        if (pos + n > raw.size()) return false;
        std::memcpy(dst, raw.data() + pos, n);
        pos += n;
        return true;
    };

    DatlHeader hdr{};
    if (!readMem(&hdr, sizeof(hdr))) return false;
    if (std::memcmp(hdr.magic, "DATL", 4) != 0 || hdr.version != 1) return false;
    if (hdr.atlasW <= 0 || hdr.atlasH <= 0 || hdr.atlasW > 8192 || hdr.atlasH > 8192) return false;

    struct Rec { std::string path; int32_t w, h; float u0, v0, u1, v1; };
    std::vector<Rec> recs;
    recs.reserve(hdr.spriteCount);
    for (uint32_t i = 0; i < hdr.spriteCount; i++) {
        uint16_t nlen = 0;
        if (!readMem(&nlen, 2) || pos + nlen > raw.size()) return false;
        std::string p(reinterpret_cast<const char*>(raw.data() + pos), nlen);
        pos += nlen;
        Rec r{};
        r.path = PakArchive::normalizePath(p);
        if (!readMem(&r.w, 4) || !readMem(&r.h, 4) ||
            !readMem(&r.u0, 4) || !readMem(&r.v0, 4) || !readMem(&r.u1, 4) || !readMem(&r.v1, 4))
            return false;
        recs.push_back(std::move(r));
    }

    std::vector<uint16_t> rleCnt(hdr.rleRunCount);
    std::vector<uint32_t> rleVal(hdr.rleRunCount);
    if (!readMem(rleCnt.data(), rleCnt.size() * sizeof(uint16_t))) return false;
    if (!readMem(rleVal.data(), rleVal.size() * sizeof(uint32_t))) return false;

    const size_t totalPx = static_cast<size_t>(hdr.atlasW) * hdr.atlasH;
    std::vector<uint8_t> rgba(totalPx * 4);
    uint32_t* dst = reinterpret_cast<uint32_t*>(rgba.data());
    size_t outPos = 0;
    for (uint32_t i = 0; i < hdr.rleRunCount && outPos < totalPx; i++) {
        size_t end = std::min(totalPx, outPos + rleCnt[i]);
        std::fill(dst + outPos, dst + end, rleVal[i]);
        outPos = end;
    }

    sg_image_desc d{};
    d.width = hdr.atlasW;
    d.height = hdr.atlasH;
    d.pixel_format = SG_PIXELFORMAT_RGBA8;
    d.data.mip_levels[0].ptr = rgba.data();
    d.data.mip_levels[0].size = rgba.size();
    _atlasImg = sg_make_image(&d);
    sg_view_desc vd{};
    vd.texture.image = _atlasImg;
    _atlasView = sg_make_view(&vd);

    for (const auto& r : recs) {
        TextureEntry te{};
        te.img = _atlasImg;
        te.view = _atlasView;
        te.width = r.w;
        te.height = r.h;
        te.u0 = r.u0; te.v0 = r.v0; te.u1 = r.u1; te.v1 = r.v1;
        te.owned = false;
        _cache[r.path] = te;
    }
    return true;
}

void TextureCache::setBaseDir(const std::string& baseDir) {
    _baseDir = PakArchive::normalizePath(baseDir);
    if (!_baseDir.empty() && _baseDir.back() != '/') _baseDir.push_back('/');
}

const TextureEntry* TextureCache::load(const std::string& filepath) {
    if (filepath.empty()) return nullptr;
    std::string key = PakArchive::normalizePath(filepath);
    auto it = _cache.find(key);
    if (it != _cache.end())
        return it->second.valid() ? &it->second : nullptr;

    // Dev modunda mutlak dosya yolu geldiginde baseDir'e gore goreli anahtari unified atlas cache'inde ara
    if (!_baseDir.empty() && key.size() > _baseDir.size() && key.compare(0, _baseDir.size(), _baseDir) == 0) {
        std::string rel = key.substr(_baseDir.size());
        auto rit = _cache.find(rel);
        if (rit != _cache.end())
            return rit->second.valid() ? &rit->second : nullptr;
    }

    TextureEntry entry{};
    int w = 0, h = 0, comp = 0;
    std::vector<uint8_t> raw;
    unsigned char* pixels = nullptr;
    if (AssetVfs::instance().readBytes(filepath, raw) && !raw.empty()) {
        pixels = stbi_load_from_memory(raw.data(), static_cast<int>(raw.size()), &w, &h, &comp, 4);
    }
    if (pixels) {
        sg_image_desc d{};
        d.width = w;
        d.height = h;
        d.pixel_format = SG_PIXELFORMAT_RGBA8;
        d.data.mip_levels[0].ptr = pixels;
        d.data.mip_levels[0].size = static_cast<size_t>(w) * h * 4;
        entry.img = sg_make_image(&d);
        sg_view_desc vd{};
        vd.texture.image = entry.img;
        entry.view = sg_make_view(&vd);
        entry.width = w;
        entry.height = h;
        stbi_image_free(pixels);
    } else {
        std::fprintf(stderr, "[tex] Failed to load: %s\n", filepath.c_str());
    }
    auto [ins, _] = _cache.emplace(key, entry);
    return ins->second.valid() ? &ins->second : nullptr;
}

void TextureCache::shutdown() {
    for (auto& kv : _cache) {
        if (!kv.second.owned) continue;
        if (kv.second.view.id != SG_INVALID_ID)
            sg_destroy_view(kv.second.view);
        if (kv.second.img.id != SG_INVALID_ID)
            sg_destroy_image(kv.second.img);
    }
    _cache.clear();
    if (_atlasView.id != SG_INVALID_ID) { sg_destroy_view(_atlasView); _atlasView.id = SG_INVALID_ID; }
    if (_atlasImg.id != SG_INVALID_ID) { sg_destroy_image(_atlasImg); _atlasImg.id = SG_INVALID_ID; }
    for (auto& p : _atlasPages) {
        if (p.owned) {
            if (p.view.id != SG_INVALID_ID) sg_destroy_view(p.view);
            if (p.img.id != SG_INVALID_ID) sg_destroy_image(p.img);
        }
    }
    _atlasPages.clear();
    for (auto& kv : _modulePages) {
        for (auto& p : kv.second) {
            if (p.owned) {
                if (p.view.id != SG_INVALID_ID) sg_destroy_view(p.view);
                if (p.img.id != SG_INVALID_ID) sg_destroy_image(p.img);
            }
        }
    }
    _modulePages.clear();
    _moduleKeys.clear();
}

} // namespace dc
