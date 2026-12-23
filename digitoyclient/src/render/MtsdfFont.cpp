#include "render/MtsdfFont.h"
#include "render/AtlasPacker.h"
#include "render/UiPieces.h"
#include "pak/PakArchive.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <cstdio>
#include <fstream>
#include <set>
#include <vector>

#define STB_TRUETYPE_IMPLEMENTATION
#include "stb_truetype.h"
#include "msdfgen.h"

namespace dc {

namespace {

// Varsayilan charset: ASCII (32..126) + Turkce + sik kullanilan semboller
std::vector<uint32_t> defaultCharset() {
    std::vector<uint32_t> cps;
    for (uint32_t c = 32; c <= 126; c++) cps.push_back(c);
    const uint32_t extra[] = {
        0x00C7, 0x00E7, // Ç ç
        0x011E, 0x011F, // Ğ ğ
        0x0130, 0x0131, // İ ı
        0x00D6, 0x00F6, // Ö ö
        0x015E, 0x015F, // Ş ş
        0x00DC, 0x00FC, // Ü ü
        0x2014, 0x2013, 0x2022, 0x2026, 0x20BA, 0x00A9 // — – • … ₺ ©
    };
    for (uint32_t c : extra) cps.push_back(c);
    return cps;
}

uint16_t readBe16(const uint8_t* p) {
    return static_cast<uint16_t>((static_cast<uint16_t>(p[0]) << 8) | p[1]);
}

uint32_t readBe32(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24) | (static_cast<uint32_t>(p[1]) << 16) |
           (static_cast<uint32_t>(p[2]) << 8) | static_cast<uint32_t>(p[3]);
}

// TTF cmap tablosundaki TUM Unicode codepoint'leri (>= 32) cikarir (format 4 + format 12)
std::vector<uint32_t> extractAllCmapCodepoints(const uint8_t* data, size_t len) {
    std::set<uint32_t> cps;
    if (!data || len < 12) return defaultCharset();
    uint16_t numTables = readBe16(data + 4);
    uint32_t cmapOff = 0, cmapLen = 0;
    for (uint16_t i = 0; i < numTables; i++) {
        size_t rec = 12 + static_cast<size_t>(i) * 16;
        if (rec + 16 > len) break;
        if (std::memcmp(data + rec, "cmap", 4) == 0) {
            cmapOff = readBe32(data + rec + 8);
            cmapLen = readBe32(data + rec + 12);
            break;
        }
    }
    if (cmapOff == 0 || cmapOff + 4 > len) return defaultCharset();
    uint16_t numSub = readBe16(data + cmapOff + 2);
    for (uint16_t i = 0; i < numSub; i++) {
        size_t subRec = cmapOff + 4 + static_cast<size_t>(i) * 8;
        if (subRec + 8 > len) break;
        uint32_t subOff = readBe32(data + subRec + 4);
        size_t o = cmapOff + subOff;
        if (o + 4 > len) continue;
        uint16_t fmt = readBe16(data + o);
        if (fmt == 4 && o + 14 <= len) {
            uint16_t segCount = readBe16(data + o + 6) / 2;
            size_t endOff = o + 14;
            size_t startOff = endOff + static_cast<size_t>(segCount) * 2 + 2;
            if (startOff + static_cast<size_t>(segCount) * 2 > len) continue;
            for (uint16_t s = 0; s < segCount; s++) {
                uint16_t ec = readBe16(data + endOff + static_cast<size_t>(s) * 2);
                uint16_t sc = readBe16(data + startOff + static_cast<size_t>(s) * 2);
                if (sc == 0xFFFF && ec == 0xFFFF) continue;
                for (uint32_t c = std::max<uint32_t>(sc, 32); c <= ec; c++)
                    cps.insert(c);
            }
        } else if (fmt == 12 && o + 16 <= len) {
            uint32_t nGroups = readBe32(data + o + 12);
            for (uint32_t g = 0; g < nGroups; g++) {
                size_t go = o + 16 + static_cast<size_t>(g) * 12;
                if (go + 12 > len) break;
                uint32_t sc = readBe32(data + go);
                uint32_t ec = readBe32(data + go + 4);
                if (ec < 32 || ec - sc > 65536) continue;
                for (uint32_t c = std::max<uint32_t>(sc, 32); c <= ec; c++)
                    cps.insert(c);
            }
        }
    }
    if (cps.empty()) return defaultCharset();
    cps.insert(' ');
    return std::vector<uint32_t>(cps.begin(), cps.end());
}

bool buildGlyphShape(const stbtt_fontinfo& fi, int glyphIndex, float scaleToEm, msdfgen::Shape& shape) {
    stbtt_vertex* verts = nullptr;
    int n = stbtt_GetGlyphShape(&fi, glyphIndex, &verts);
    if (n <= 0 || !verts) {
        if (verts) stbtt_FreeShape(&fi, verts);
        return false;
    }

    msdfgen::Contour* contour = nullptr;
    msdfgen::Point2 cur(0, 0), start(0, 0);
    for (int i = 0; i < n; i++) {
        const auto& v = verts[i];
        msdfgen::Point2 p(v.x * scaleToEm, v.y * scaleToEm);
        switch (v.type) {
            case STBTT_vmove:
                if (contour && !contour->edges.empty() && (cur.x != start.x || cur.y != start.y))
                    contour->addEdge(msdfgen::EdgeHolder(cur, start));
                contour = &shape.addContour();
                cur = start = p;
                break;
            case STBTT_vline:
                if (contour && (p.x != cur.x || p.y != cur.y))
                    contour->addEdge(msdfgen::EdgeHolder(cur, p));
                cur = p;
                break;
            case STBTT_vcurve: {
                msdfgen::Point2 c(v.cx * scaleToEm, v.cy * scaleToEm);
                if (contour)
                    contour->addEdge(msdfgen::EdgeHolder(cur, c, p));
                cur = p;
                break;
            }
            case STBTT_vcubic: {
                msdfgen::Point2 c1(v.cx * scaleToEm, v.cy * scaleToEm);
                msdfgen::Point2 c2(v.cx1 * scaleToEm, v.cy1 * scaleToEm);
                if (contour)
                    contour->addEdge(msdfgen::EdgeHolder(cur, c1, c2, p));
                cur = p;
                break;
            }
        }
    }
    if (contour && !contour->edges.empty() && (cur.x != start.x || cur.y != start.y))
        contour->addEdge(msdfgen::EdgeHolder(cur, start));
    stbtt_FreeShape(&fi, verts);
    for (size_t i = 0; i < shape.contours.size(); ) {
        if (shape.contours[i].edges.empty()) shape.contours.erase(shape.contours.begin() + static_cast<ptrdiff_t>(i));
        else i++;
    }
    shape.normalize();
    return !shape.contours.empty();
}

} // namespace

MtsdfFont::~MtsdfFont() { shutdown(); }

void MtsdfFont::shutdown() {
    if (_view.id != SG_INVALID_ID) {
        sg_destroy_view(_view);
        _view.id = SG_INVALID_ID;
    }
    if (_img.id != SG_INVALID_ID) {
        sg_destroy_image(_img);
        _img.id = SG_INVALID_ID;
    }
    _glyphs.clear();
    _atlasRgba.clear();
}

uint32_t MtsdfFont::nextUtf8(const std::string& s, size_t& i) {
    unsigned char c = static_cast<unsigned char>(s[i]);
    if (c < 0x80) { i++; return c; }
    if ((c & 0xE0) == 0xC0 && i + 1 < s.size()) {
        uint32_t cp = ((c & 0x1F) << 6) | (static_cast<unsigned char>(s[i + 1]) & 0x3F);
        i += 2; return cp;
    }
    if ((c & 0xF0) == 0xE0 && i + 2 < s.size()) {
        uint32_t cp = ((c & 0x0F) << 12) |
                      ((static_cast<unsigned char>(s[i + 1]) & 0x3F) << 6) |
                      (static_cast<unsigned char>(s[i + 2]) & 0x3F);
        i += 3; return cp;
    }
    if ((c & 0xF8) == 0xF0 && i + 3 < s.size()) {
        uint32_t cp = ((c & 0x07) << 18) |
                      ((static_cast<unsigned char>(s[i + 1]) & 0x3F) << 12) |
                      ((static_cast<unsigned char>(s[i + 2]) & 0x3F) << 6) |
                      (static_cast<unsigned char>(s[i + 3]) & 0x3F);
        i += 4; return cp;
    }
    i++;
    return '?';
}

bool MtsdfFont::loadFromTtf(const std::string& ttfPath, int glyphPx, float pxRange) {
    shutdown();
    std::ifstream f(ttfPath, std::ios::binary | std::ios::ate);
    if (!f) {
        std::fprintf(stderr, "[font] Cannot open TTF: %s\n", ttfPath.c_str());
        return false;
    }
    std::streamsize sz = f.tellg();
    f.seekg(0, std::ios::beg);
    std::vector<uint8_t> buf(static_cast<size_t>(sz));
    if (!f.read(reinterpret_cast<char*>(buf.data()), sz))
        return false;

    stbtt_fontinfo fi{};
    if (!stbtt_InitFont(&fi, buf.data(), stbtt_GetFontOffsetForIndex(buf.data(), 0)))
        return false;

    _glyphPx = glyphPx;
    _pxRange = pxRange;

    int asc = 0, desc = 0, lg = 0;
    stbtt_GetFontVMetrics(&fi, &asc, &desc, &lg);
    // W3C CSS font-size = TTF unitsPerEm (ascent - descent degil; aksi halde Chrome'dan ~%15-20 kucuk cizilir)
    float scaleToEm = stbtt_ScaleForMappingEmToPixels(&fi, 1.0f);
    if (scaleToEm <= 0.f) {
        float emUnits = static_cast<float>(asc - desc);
        if (emUnits <= 0.f) emUnits = 1000.f;
        scaleToEm = 1.0f / emUnits;
    }
    _ascent = asc * scaleToEm;
    _descent = desc * scaleToEm;
    _lineHeight = (asc - desc + lg) * scaleToEm;

    auto charset = defaultCharset();
    const int pad = static_cast<int>(std::ceil(pxRange)) + 2;
    const int cell = glyphPx + pad * 2;
    const int gutter = 2; // komsu hucreler arasi 2px sifir bant (bilinear bleed = 0)
    const int stride = cell + gutter;
    const int cols = 16;
    const int rows = (static_cast<int>(charset.size()) + cols - 1) / cols;

    int glyphAreaH = rows * stride + gutter;
    _atlasW = std::max(cols * stride + gutter, UiPieces::kRegionW + 16);
    _piecesX = 8;
    _piecesY = glyphAreaH + 8;
    _atlasH = _piecesY + UiPieces::kRegionH + 8;
    _atlasRgba.assign(static_cast<size_t>(_atlasW) * _atlasH * 4, 0);
    UiPieces::bakeRegionRgba(_atlasRgba.data(), _atlasW, _atlasH, _piecesX, _piecesY);

    msdfgen::Bitmap<float, 4> bmp(cell, cell);

    for (size_t idx = 0; idx < charset.size(); idx++) {
        uint32_t cp = charset[idx];
        int gi = stbtt_FindGlyphIndex(&fi, static_cast<int>(cp));
        int adv = 0, lsb = 0;
        stbtt_GetGlyphHMetrics(&fi, gi, &adv, &lsb);

        GlyphInfo info{};
        info.codepoint = cp;
        info.advance = adv * scaleToEm;

        msdfgen::Shape shape;
        if (gi > 0 && buildGlyphShape(fi, gi, scaleToEm, shape)) {
            auto b = shape.getBounds();
            double bw = b.r - b.l;
            double bh = b.t - b.b;
            if (bw > 1e-5 && bh > 1e-5) {
                msdfgen::edgeColoringSimple(shape, 3.0);
                double scale = static_cast<double>(glyphPx);
                // Glifi hucreye sigdir (tasma varsa olcegi kis)
                double maxDim = std::max(bw, bh);
                if (maxDim * scale > glyphPx)
                    scale = static_cast<double>(glyphPx) / maxDim;

                double rangeEm = static_cast<double>(pxRange) / scale;
                double tx = -b.l + (cell / scale - bw) * 0.5;
                double ty = -b.b + (cell / scale - bh) * 0.5;

                msdfgen::generateMTSDF(bmp, shape, msdfgen::Projection(msdfgen::Vector2(scale, scale), msdfgen::Vector2(tx, ty)), rangeEm);

                int cx = gutter + static_cast<int>(idx % cols) * stride;
                int cy = gutter + static_cast<int>(idx / cols) * stride;
                // msdfgen y-up -> GPU atlas satir 0 ustte (y-flip)
                for (int y = 0; y < cell; y++) {
                    int srcY = cell - 1 - y;
                    for (int x = 0; x < cell; x++) {
                        size_t dst = (static_cast<size_t>(cy + y) * _atlasW + (cx + x)) * 4;
                        for (int c = 0; c < 4; c++) {
                            float v = std::clamp(bmp(x, srcY)[c], 0.f, 1.f);
                            _atlasRgba[dst + c] = static_cast<uint8_t>(std::lround(v * 255.f));
                        }
                    }
                }

                // 0.5px iceri cekilmis UV -> bilinear filtre asla hucre disina tasmaz
                const double insetPx = 0.5;
                info.u0 = static_cast<float>((cx + insetPx) / _atlasW);
                info.v0 = static_cast<float>((cy + insetPx) / _atlasH);
                info.u1 = static_cast<float>((cx + cell - insetPx) / _atlasW);
                info.v1 = static_cast<float>((cy + cell - insetPx) / _atlasH);

                // 1em uzayinda quad sinirlari (y-down, baseline = _ascent; inset ile birebir hizali)
                double emL = (insetPx / scale) - tx;
                double emB = (insetPx / scale) - ty;
                double emR = ((cell - insetPx) / scale) - tx;
                double emT = ((cell - insetPx) / scale) - ty;
                info.planeL = static_cast<float>(emL);
                info.planeR = static_cast<float>(emR);
                info.planeT = _ascent - static_cast<float>(emT);
                info.planeB = _ascent - static_cast<float>(emB);
                info.hasQuad = true;
            }
        }
        _glyphs[cp] = info;
    }
    return true;
}

bool MtsdfFont::bakeIntoPagedAtlas(const std::string& ttfPath, PagedAtlasBuilder& atlas, int glyphPx, float pxRange) {
    std::ifstream ifs(ttfPath, std::ios::binary | std::ios::ate);
    if (!ifs) return false;
    auto sz = ifs.tellg();
    if (sz <= 0) return false;
    std::vector<uint8_t> buf(static_cast<size_t>(sz));
    ifs.seekg(0);
    if (!ifs.read(reinterpret_cast<char*>(buf.data()), sz))
        return false;

    stbtt_fontinfo fi{};
    if (!stbtt_InitFont(&fi, buf.data(), stbtt_GetFontOffsetForIndex(buf.data(), 0)))
        return false;

    _glyphPx = glyphPx;
    _pxRange = pxRange;

    int asc = 0, desc = 0, lg = 0;
    stbtt_GetFontVMetrics(&fi, &asc, &desc, &lg);
    float scaleToEm = stbtt_ScaleForMappingEmToPixels(&fi, 1.0f);
    if (scaleToEm <= 0.f) {
        float emUnits = static_cast<float>(asc - desc);
        if (emUnits <= 0.f) emUnits = 1000.f;
        scaleToEm = 1.0f / emUnits;
    }
    _ascent = asc * scaleToEm;
    _descent = desc * scaleToEm;
    _lineHeight = (asc - desc + lg) * scaleToEm;
    _atlasW = atlas.pageSize();
    _atlasH = atlas.pageSize();
    _piecesX = 0;
    _piecesY = 0;
    _glyphs.clear();

    auto charset = extractAllCmapCodepoints(buf.data(), buf.size());
    const int pad = static_cast<int>(std::ceil(pxRange)) + 1;
    const double baseScale = static_cast<double>(glyphPx);
    const double maxGlyphDim = static_cast<double>(glyphPx) * 2.0;

    // Ayni TTF glyphIndex'ini paylasan codepoint'leri tekrar pisirme (dedup!)
    std::unordered_map<int, GlyphInfo> bakedByGi;
    std::vector<uint8_t> glyphRgba;

    for (uint32_t cp : charset) {
        int gi = stbtt_FindGlyphIndex(&fi, static_cast<int>(cp));
        int adv = 0, lsb = 0;
        stbtt_GetGlyphHMetrics(&fi, gi, &adv, &lsb);

        auto prevIt = bakedByGi.find(gi);
        if (gi > 0 && prevIt != bakedByGi.end()) {
            GlyphInfo dup = prevIt->second;
            dup.codepoint = cp;
            dup.advance = adv * scaleToEm;
            _glyphs[cp] = dup;
            continue;
        }

        GlyphInfo info{};
        info.codepoint = cp;
        info.advance = adv * scaleToEm;

        msdfgen::Shape shape;
        if (gi > 0 && buildGlyphShape(fi, gi, scaleToEm, shape)) {
            auto b = shape.getBounds();
            double bw = b.r - b.l;
            double bh = b.t - b.b;
            if (bw > 1e-5 && bh > 1e-5) {
                msdfgen::edgeColoringSimple(shape, 3.0);
                double scale = baseScale;
                double maxDim = std::max(bw * scale, bh * scale);
                if (maxDim > maxGlyphDim)
                    scale *= maxGlyphDim / maxDim;

                int gw = std::max(4, static_cast<int>(std::ceil(bw * scale)) + pad * 2);
                int gh = std::max(4, static_cast<int>(std::ceil(bh * scale)) + pad * 2);

                int pageIdx = 0, gx = 0, gy = 0;
                if (atlas.pack(gw, gh, pageIdx, gx, gy)) {
                    double tx = (gw * 0.5) / scale - (b.l + b.r) * 0.5;
                    double ty = (gh * 0.5) / scale - (b.b + b.t) * 0.5;

                    msdfgen::Bitmap<float, 4> bmp(gw, gh);
                    msdfgen::SDFTransformation tr(
                        msdfgen::Projection(msdfgen::Vector2(scale, scale), msdfgen::Vector2(tx, ty)),
                        msdfgen::Range(pxRange / scale)
                    );
                    msdfgen::generateMTSDF(bmp, shape, tr);

                    glyphRgba.resize(static_cast<size_t>(gw) * gh * 4);
                    for (int y = 0; y < gh; y++) {
                        int srcY = gh - 1 - y; // msdfgen y-up -> GPU y-down
                        for (int x = 0; x < gw; x++) {
                            const float* px = bmp(x, srcY);
                            uint8_t* dst = glyphRgba.data() + (static_cast<size_t>(y) * gw + x) * 4;
                            for (int c = 0; c < 4; c++) {
                                float v = std::clamp(px[c], 0.0f, 1.0f);
                                dst[c] = static_cast<uint8_t>(std::lround(v * 255.0f));
                            }
                        }
                    }
                    atlas.blitRgba(pageIdx, gx, gy, gw, gh, glyphRgba.data());

                    const double pw = static_cast<double>(atlas.pages()[pageIdx].width);
                    const double ph = static_cast<double>(atlas.pages()[pageIdx].height);
                    const double insetPx = 0.5;
                    info.page = static_cast<uint16_t>(pageIdx);
                    info.u0 = static_cast<float>((gx + insetPx) / pw);
                    info.v0 = static_cast<float>((gy + insetPx) / ph);
                    info.u1 = static_cast<float>((gx + gw - insetPx) / pw);
                    info.v1 = static_cast<float>((gy + gh - insetPx) / ph);

                    double emL = (insetPx / scale) - tx;
                    double emB = (insetPx / scale) - ty;
                    double emR = ((gw - insetPx) / scale) - tx;
                    double emT = ((gh - insetPx) / scale) - ty;
                    info.planeL = static_cast<float>(emL);
                    info.planeR = static_cast<float>(emR);
                    info.planeT = _ascent - static_cast<float>(emT);
                    info.planeB = _ascent - static_cast<float>(emB);
                    info.hasQuad = true;
                }
            }
        }
        if (gi > 0) bakedByGi[gi] = info;
        _glyphs[cp] = info;
    }
    return true;
}

void MtsdfFont::bindSharedPages(const std::vector<sg_view>* sharedViews, int atlasW, int atlasH, int piecesX, int piecesY) {
    _sharedViews = sharedViews;
    _atlasW = atlasW;
    _atlasH = atlasH;
    _piecesX = piecesX;
    _piecesY = piecesY;
}

void MtsdfFont::initMetrics(int glyphPx, float pxRange, float ascent, float descent, float lineHeight) {
    _glyphPx = glyphPx;
    _pxRange = pxRange;
    _ascent = ascent;
    _descent = descent;
    _lineHeight = lineHeight;
    _glyphs.clear();
}

void MtsdfFont::addGlyph(const GlyphInfo& g) {
    _glyphs[g.codepoint] = g;
}

sg_view MtsdfFont::gpuView(uint16_t page) const {
    if (_sharedViews && page < _sharedViews->size())
        return (*_sharedViews)[page];
    return _view;
}

namespace {
struct DmtfHeader {
    char magic[4]; // "DMTF"
    uint32_t version;
    int32_t glyphPx;
    float pxRange;
    float ascent;
    float descent;
    float lineHeight;
    int32_t atlasW;
    int32_t atlasH;
    int32_t piecesX;
    int32_t piecesY;
    uint32_t glyphCount;
    uint32_t rleRunCount;
};
} // namespace

bool MtsdfFont::saveBaked(const std::string& dmtfPath) const {
    if (_atlasRgba.empty() || _atlasW <= 0 || _atlasH <= 0) return false;
    std::ofstream f(dmtfPath, std::ios::binary);
    if (!f) return false;

    const uint32_t* px = reinterpret_cast<const uint32_t*>(_atlasRgba.data());
    const size_t totalPx = static_cast<size_t>(_atlasW) * _atlasH;
    std::vector<uint32_t> rleVal;
    std::vector<uint16_t> rleCnt;
    rleVal.reserve(totalPx / 4);
    rleCnt.reserve(totalPx / 4);
    for (size_t i = 0; i < totalPx; ) {
        uint32_t v = px[i];
        uint16_t c = 1;
        while (i + c < totalPx && c < 65535 && px[i + c] == v) c++;
        rleVal.push_back(v);
        rleCnt.push_back(c);
        i += c;
    }

    DmtfHeader hdr{};
    std::memcpy(hdr.magic, "DMTF", 4);
    hdr.version = 1;
    hdr.glyphPx = _glyphPx;
    hdr.pxRange = _pxRange;
    hdr.ascent = _ascent;
    hdr.descent = _descent;
    hdr.lineHeight = _lineHeight;
    hdr.atlasW = _atlasW;
    hdr.atlasH = _atlasH;
    hdr.piecesX = _piecesX;
    hdr.piecesY = _piecesY;
    hdr.glyphCount = static_cast<uint32_t>(_glyphs.size());
    hdr.rleRunCount = static_cast<uint32_t>(rleVal.size());

    f.write(reinterpret_cast<const char*>(&hdr), sizeof(hdr));
    for (const auto& kv : _glyphs)
        f.write(reinterpret_cast<const char*>(&kv.second), sizeof(GlyphInfo));
    f.write(reinterpret_cast<const char*>(rleCnt.data()), static_cast<std::streamsize>(rleCnt.size() * sizeof(uint16_t)));
    f.write(reinterpret_cast<const char*>(rleVal.data()), static_cast<std::streamsize>(rleVal.size() * sizeof(uint32_t)));
    return static_cast<bool>(f);
}

bool MtsdfFont::loadBaked(const std::string& dmtfPath) {
    std::vector<uint8_t> raw;
    if (!AssetVfs::instance().readBytes(dmtfPath, raw)) return false;
    if (raw.size() < sizeof(DmtfHeader)) return false;

    size_t pos = 0;
    auto readMem = [&](void* dst, size_t n) -> bool {
        if (pos + n > raw.size()) return false;
        std::memcpy(dst, raw.data() + pos, n);
        pos += n;
        return true;
    };

    DmtfHeader hdr{};
    if (!readMem(&hdr, sizeof(hdr))) return false;
    if (std::memcmp(hdr.magic, "DMTF", 4) != 0 || hdr.version != 1) return false;
    if (hdr.atlasW <= 0 || hdr.atlasH <= 0 || hdr.atlasW > 8192 || hdr.atlasH > 8192) return false;

    _glyphPx = hdr.glyphPx;
    _pxRange = hdr.pxRange;
    _ascent = hdr.ascent;
    _descent = hdr.descent;
    _lineHeight = hdr.lineHeight;
    _atlasW = hdr.atlasW;
    _atlasH = hdr.atlasH;
    _piecesX = hdr.piecesX;
    _piecesY = hdr.piecesY;

    _glyphs.clear();
    _glyphs.reserve(hdr.glyphCount);
    for (uint32_t i = 0; i < hdr.glyphCount; i++) {
        GlyphInfo gi{};
        if (!readMem(&gi, sizeof(GlyphInfo))) return false;
        _glyphs[gi.codepoint] = gi;
    }

    std::vector<uint16_t> rleCnt(hdr.rleRunCount);
    std::vector<uint32_t> rleVal(hdr.rleRunCount);
    if (!readMem(rleCnt.data(), rleCnt.size() * sizeof(uint16_t))) return false;
    if (!readMem(rleVal.data(), rleVal.size() * sizeof(uint32_t))) return false;

    const size_t totalPx = static_cast<size_t>(_atlasW) * _atlasH;
    _atlasRgba.resize(totalPx * 4);
    uint32_t* dst = reinterpret_cast<uint32_t*>(_atlasRgba.data());
    size_t outPos = 0;
    for (uint32_t i = 0; i < hdr.rleRunCount && outPos < totalPx; i++) {
        uint16_t c = rleCnt[i];
        uint32_t v = rleVal[i];
        size_t end = std::min(totalPx, outPos + c);
        std::fill(dst + outPos, dst + end, v);
        outPos = end;
    }
    return outPos == totalPx;
}

void MtsdfFont::uploadToGpu() {
    if (_atlasRgba.empty() || _img.id != SG_INVALID_ID) return;
    sg_image_desc d{};
    d.width = _atlasW;
    d.height = _atlasH;
    d.pixel_format = SG_PIXELFORMAT_RGBA8;
    d.data.mip_levels[0].ptr = _atlasRgba.data();
    d.data.mip_levels[0].size = _atlasRgba.size();
    _img = sg_make_image(&d);

    sg_view_desc vd{};
    vd.texture.image = _img;
    _view = sg_make_view(&vd);
}

const GlyphInfo* MtsdfFont::findGlyph(uint32_t cp) const {
    auto it = _glyphs.find(cp);
    if (it != _glyphs.end()) return &it->second;
    it = _glyphs.find('?');
    return it != _glyphs.end() ? &it->second : nullptr;
}

void MtsdfFont::layoutLines(const std::string& utf8, float fontSize, float maxWidth, bool wrap, std::vector<TextLine>& outLines) const {
    outLines.clear();
    if (utf8.empty()) return;

    auto charAdv = [&](uint32_t cp) -> float {
        const GlyphInfo* g = findGlyph(cp);
        return g ? g->advance * fontSize : fontSize * 0.5f;
    };

    const size_t n = utf8.size();
    size_t lineStart = 0;
    size_t i = 0;
    float lineW = 0.f;
    size_t lastSpacePos = std::string::npos;
    size_t afterLastSpace = 0;
    float widthAtSpace = 0.f;

    while (i < n) {
        size_t cpStart = i;
        uint32_t cp = nextUtf8(utf8, i);
        if (cp == '\n') {
            outLines.push_back({lineStart, cpStart, lineW});
            lineStart = i;
            lineW = 0.f;
            lastSpacePos = std::string::npos;
            continue;
        }

        float adv = charAdv(cp);
        if (cp == ' ' || cp == '\t') {
            lastSpacePos = cpStart;
            afterLastSpace = i;
            widthAtSpace = lineW;
        }

        if (wrap && lineW > 0.f && lineW + adv > maxWidth + 0.01f) {
            if (lastSpacePos != std::string::npos && lastSpacePos > lineStart) {
                // Kelime sinirindan kir (boslugu yut)
                outLines.push_back({lineStart, lastSpacePos, widthAtSpace});
                lineStart = afterLastSpace;
                i = afterLastSpace;
                lineW = 0.f;
                lastSpacePos = std::string::npos;
            } else {
                // Tek kelime satirdan uzun: karakterden kir
                outLines.push_back({lineStart, cpStart, lineW});
                lineStart = cpStart;
                lineW = adv;
                lastSpacePos = std::string::npos;
            }
            continue;
        }

        lineW += adv;
    }

    if (lineStart <= n)
        outLines.push_back({lineStart, n, lineW});
}

void MtsdfFont::measureText(const std::string& utf8, float fontSize, float maxWidth, bool wrap, float& outW, float& outH) const {
    if (utf8.empty()) { outW = 0.f; outH = 0.f; return; }
    std::vector<TextLine> lines;
    layoutLines(utf8, fontSize, maxWidth, wrap, lines);
    float mw = 0.f;
    for (const auto& ln : lines) mw = std::max(mw, ln.width);
    outW = mw;
    outH = static_cast<float>(lines.size()) * _lineHeight * fontSize;
}

float MtsdfFont::longestWordWidth(const std::string& utf8, float fontSize) const {
    float best = 0.f, cur = 0.f;
    size_t i = 0;
    while (i < utf8.size()) {
        uint32_t cp = nextUtf8(utf8, i);
        if (cp == ' ' || cp == '\t' || cp == '\n') {
            best = std::max(best, cur);
            cur = 0.f;
        } else {
            const GlyphInfo* g = findGlyph(cp);
            cur += g ? g->advance * fontSize : fontSize * 0.5f;
        }
    }
    return std::max(best, cur);
}

bool FontTable::loadFont(const std::string& familyName, const std::string& ttfPath, int glyphPx, float pxRange) {
    std::string key = familyName;
    for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));

    // Sayfa gecislerinde zaten yuklu fontu yeniden pisirme (0 ms!)
    if (_fonts.find(key) != _fonts.end())
        return true;

    namespace fs = std::filesystem;
    fs::path p(ttfPath);
    fs::path baked = p;
    baked.replace_extension(".dmtf");

    auto f = std::make_unique<MtsdfFont>();
    bool ok = false;
    auto& vfs = AssetVfs::instance();
    if (p.extension() == ".dmtf" && vfs.exists(p.string())) {
        ok = f->loadBaked(p.string());
    } else if (vfs.exists(baked.string())) {
        ok = f->loadBaked(baked.string());
    } else if (fs::exists(p)) {
        ok = f->loadFromTtf(p.string(), glyphPx, pxRange);
    }
    if (!ok) return false;

    MtsdfFont* raw = f.get();
    _fonts[key] = std::move(f);
    if (!_default || key == "primary") _default = raw;
    return true;
}

bool FontTable::loadSharedFonts(const std::vector<std::pair<std::string, std::string>>& familyPaths,
                                const std::string& cachePath, int glyphPx, float pxRange) {
    if (familyPaths.empty()) return false;
    namespace fs = std::filesystem;

    // Hepsi zaten yukluyse 0ms'de don
    bool allLoaded = true;
    for (const auto& kv : familyPaths) {
        std::string key = kv.first;
        for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        if (_fonts.find(key) == _fonts.end()) { allLoaded = false; break; }
    }
    if (allLoaded) return true;

    // Disk cache taze mi kontrol et (tum kaynak TTF'lerden yeni olmali)
    bool cacheFresh = false;
    if (!cachePath.empty() && fs::exists(cachePath)) {
        std::error_code ec;
        auto ct = fs::last_write_time(cachePath, ec);
        cacheFresh = !ec;
        for (const auto& kv : familyPaths) {
            if (!fs::exists(kv.second, ec)) continue;
            if (fs::last_write_time(kv.second, ec) > ct) { cacheFresh = false; break; }
        }
    }

    auto loadCache = [&](const std::string& path) -> bool {
        std::ifstream ifs(path, std::ios::binary | std::ios::ate);
        if (!ifs) return false;
        auto sz = ifs.tellg();
        if (sz < 20) return false;
        std::vector<uint8_t> raw(static_cast<size_t>(sz));
        ifs.seekg(0);
        if (!ifs.read(reinterpret_cast<char*>(raw.data()), sz)) return false;

        size_t pos = 0;
        auto rd = [&](void* dst, size_t n) -> bool {
            if (pos + n > raw.size()) return false;
            std::memcpy(dst, raw.data() + pos, n);
            pos += n;
            return true;
        };
        char magic[4]; uint32_t ver = 0, pCnt = 0, fCnt = 0;
        if (!rd(magic, 4) || std::memcmp(magic, "SFNT", 4) != 0 ||
            !rd(&ver, 4) || ver != 1 || !rd(&pCnt, 4) || !rd(&fCnt, 4) || pCnt == 0 || fCnt == 0)
            return false;

        std::vector<AtlasPageView> newPages;
        std::vector<std::vector<uint8_t>> newRgba;
        for (uint32_t p = 0; p < pCnt; p++) {
            int32_t pw = 0, ph = 0, px = 0, py = 0;
            uint32_t runs = 0;
            if (!rd(&pw, 4) || !rd(&ph, 4) || !rd(&px, 4) || !rd(&py, 4) || !rd(&runs, 4)) return false;
            if (pw <= 0 || ph <= 0 || pw > 4096 || ph > 4096) return false;
            std::vector<uint16_t> rc(runs);
            std::vector<uint32_t> rv(runs);
            if (!rd(rc.data(), rc.size() * sizeof(uint16_t)) || !rd(rv.data(), rv.size() * sizeof(uint32_t))) return false;
            size_t totalPx = static_cast<size_t>(pw) * ph;
            std::vector<uint8_t> rgba(totalPx * 4, 0);
            uint32_t* dst = reinterpret_cast<uint32_t*>(rgba.data());
            size_t out = 0;
            for (uint32_t r = 0; r < runs && out < totalPx; r++) {
                size_t end = std::min(totalPx, out + rc[r]);
                std::fill(dst + out, dst + end, rv[r]);
                out = end;
            }
            AtlasPageView ap{};
            ap.width = pw; ap.height = ph; ap.piecesX = px; ap.piecesY = py; ap.owned = true;
            newPages.push_back(ap);
            newRgba.push_back(std::move(rgba));
        }

        std::unordered_map<std::string, std::unique_ptr<MtsdfFont>> loadedFonts;
        for (uint32_t fi = 0; fi < fCnt; fi++) {
            uint16_t nlen = 0;
            if (!rd(&nlen, 2) || pos + nlen > raw.size()) return false;
            std::string fam(reinterpret_cast<const char*>(raw.data() + pos), nlen);
            pos += nlen;
            int32_t gpx = 40; float pr = 5.f, asc = 0.8f, desc = -0.2f, lh = 1.2f;
            uint32_t gCnt = 0;
            if (!rd(&gpx, 4) || !rd(&pr, 4) || !rd(&asc, 4) || !rd(&desc, 4) || !rd(&lh, 4) || !rd(&gCnt, 4))
                return false;
            auto f = std::make_unique<MtsdfFont>();
            f->initMetrics(gpx, pr, asc, desc, lh);
            for (uint32_t gi = 0; gi < gCnt; gi++) {
                GlyphInfo g{};
                uint8_t hq = 0;
                if (!rd(&g.codepoint, 4) || !rd(&g.page, 2) || !rd(&hq, 1) ||
                    !rd(&g.u0, 4) || !rd(&g.v0, 4) || !rd(&g.u1, 4) || !rd(&g.v1, 4) ||
                    !rd(&g.planeL, 4) || !rd(&g.planeT, 4) || !rd(&g.planeR, 4) || !rd(&g.planeB, 4) ||
                    !rd(&g.advance, 4))
                    return false;
                g.hasQuad = (hq != 0);
                f->addGlyph(g);
            }
            loadedFonts[fam] = std::move(f);
        }

        // Istek listesindeki tum fontlar cache'te var mi?
        for (const auto& kv : familyPaths) {
            std::string key = kv.first;
            for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
            if (loadedFonts.find(key) == loadedFonts.end()) return false;
        }

        _pages = std::move(newPages);
        _pendingPageRgba = std::move(newRgba);
        _pageViews.assign(_pages.size(), sg_view{SG_INVALID_ID});
        for (auto& kv : loadedFonts) {
            MtsdfFont* rawF = kv.second.get();
            _fonts[kv.first] = std::move(kv.second);
            if (!_default || kv.first == "primary") _default = rawF;
        }
        rebindSharedViews();
        return true;
    };

    if (cacheFresh && loadCache(cachePath))
        return true;

    // Ortak 2048x2048 MaxRects sayfali atlasa tum fontlarin TUM cmap gliflerini pisir
    PagedAtlasBuilder atlas(2048, 2);
    std::vector<std::pair<std::string, std::unique_ptr<MtsdfFont>>> baked;
    for (const auto& kv : familyPaths) {
        std::string key = kv.first;
        for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        if (!fs::exists(kv.second)) continue;
        auto f = std::make_unique<MtsdfFont>();
        if (f->bakeIntoPagedAtlas(kv.second, atlas, glyphPx, pxRange))
            baked.push_back({key, std::move(f)});
    }
    if (baked.empty() || atlas.pages().empty()) return false;

    // Disk cache'e yaz (sonraki acilislar <20ms)
    if (!cachePath.empty()) {
        std::error_code ec;
        fs::create_directories(fs::path(cachePath).parent_path(), ec);
        std::ofstream ofs(cachePath, std::ios::binary | std::ios::trunc);
        if (ofs) {
            auto wr = [&](const void* src, size_t n) { ofs.write(reinterpret_cast<const char*>(src), static_cast<std::streamsize>(n)); };
            uint32_t ver = 1, pCnt = static_cast<uint32_t>(atlas.pages().size()), fCnt = static_cast<uint32_t>(baked.size());
            wr("SFNT", 4); wr(&ver, 4); wr(&pCnt, 4); wr(&fCnt, 4);
            for (const auto& pg : atlas.pages()) {
                const uint32_t* px = reinterpret_cast<const uint32_t*>(pg.rgba.data());
                size_t totalPx = static_cast<size_t>(pg.width) * pg.height;
                std::vector<uint16_t> rc; std::vector<uint32_t> rv;
                rc.reserve(totalPx / 8); rv.reserve(totalPx / 8);
                for (size_t i = 0; i < totalPx; ) {
                    uint32_t v = px[i]; uint16_t c = 1;
                    while (i + c < totalPx && c < 65535 && px[i + c] == v) c++;
                    rc.push_back(c); rv.push_back(v); i += c;
                }
                int32_t pw = pg.width, ph = pg.height, px0 = pg.piecesX, py0 = pg.piecesY;
                uint32_t runs = static_cast<uint32_t>(rc.size());
                wr(&pw, 4); wr(&ph, 4); wr(&px0, 4); wr(&py0, 4); wr(&runs, 4);
                wr(rc.data(), rc.size() * sizeof(uint16_t));
                wr(rv.data(), rv.size() * sizeof(uint32_t));
            }
            for (const auto& bf : baked) {
                uint16_t nlen = static_cast<uint16_t>(bf.first.size());
                wr(&nlen, 2); wr(bf.first.data(), nlen);
                const auto& f = *bf.second;
                int32_t gpx = f.glyphPx(); float pr = f.pxRange(), asc = f.ascent(), desc = f.descent(), lh = f.lineHeight();
                uint32_t gCnt = static_cast<uint32_t>(f.glyphs().size());
                wr(&gpx, 4); wr(&pr, 4); wr(&asc, 4); wr(&desc, 4); wr(&lh, 4); wr(&gCnt, 4);
                for (const auto& gk : f.glyphs()) {
                    const auto& g = gk.second;
                    uint8_t hq = g.hasQuad ? 1 : 0;
                    wr(&g.codepoint, 4); wr(&g.page, 2); wr(&hq, 1);
                    wr(&g.u0, 4); wr(&g.v0, 4); wr(&g.u1, 4); wr(&g.v1, 4);
                    wr(&g.planeL, 4); wr(&g.planeT, 4); wr(&g.planeR, 4); wr(&g.planeB, 4);
                    wr(&g.advance, 4);
                }
            }
        }
    }

    _pages.clear();
    _pendingPageRgba.clear();
    for (auto& pg : atlas.pages()) {
        AtlasPageView ap{};
        ap.width = pg.width; ap.height = pg.height;
        ap.piecesX = pg.piecesX; ap.piecesY = pg.piecesY;
        ap.owned = true;
        _pages.push_back(ap);
        _pendingPageRgba.push_back(std::move(pg.rgba));
    }
    _pageViews.assign(_pages.size(), sg_view{SG_INVALID_ID});
    for (auto& bf : baked) {
        MtsdfFont* rawF = bf.second.get();
        _fonts[bf.first] = std::move(bf.second);
        if (!_default || bf.first == "primary") _default = rawF;
    }
    rebindSharedViews();
    return true;
}

void FontTable::registerExternalFont(const std::string& familyName, std::unique_ptr<MtsdfFont> font) {
    std::string key = familyName;
    for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    MtsdfFont* rawF = font.get();
    _fonts[key] = std::move(font);
    if (!_default || key == "primary") _default = rawF;
    rebindSharedViews();
}

void FontTable::setExternalPages(std::vector<AtlasPageView> pages) {
    _pages = std::move(pages);
    _pendingPageRgba.clear();
    _pageViews.resize(_pages.size());
    for (size_t i = 0; i < _pages.size(); i++) _pageViews[i] = _pages[i].view;
    rebindSharedViews();
}

void FontTable::rebindSharedViews() {
    if (_pages.empty()) return;
    int aw = _pages[0].width, ah = _pages[0].height;
    int px = _pages[0].piecesX, py = _pages[0].piecesY;
    for (auto& kv : _fonts)
        kv.second->bindSharedPages(&_pageViews, aw, ah, px, py);
}

void FontTable::uploadAllToGpu() {
    for (size_t i = 0; i < _pages.size(); i++) {
        if (_pages[i].view.id != SG_INVALID_ID) continue;
        if (i >= _pendingPageRgba.size() || _pendingPageRgba[i].empty()) continue;
        sg_image_desc d{};
        d.width = _pages[i].width;
        d.height = _pages[i].height;
        d.pixel_format = SG_PIXELFORMAT_RGBA8;
        d.data.mip_levels[0].ptr = _pendingPageRgba[i].data();
        d.data.mip_levels[0].size = _pendingPageRgba[i].size();
        _pages[i].img = sg_make_image(&d);
        sg_view_desc vd{};
        vd.texture.image = _pages[i].img;
        _pages[i].view = sg_make_view(&vd);
        _pageViews[i] = _pages[i].view;
        _pendingPageRgba[i].clear();
        _pendingPageRgba[i].shrink_to_fit();
    }
    rebindSharedViews();
    for (auto& kv : _fonts)
        kv.second->uploadToGpu();
}

void FontTable::shutdown() {
    for (auto& kv : _fonts)
        kv.second->shutdown();
    _fonts.clear();
    for (auto& p : _pages) {
        if (p.owned) {
            if (p.view.id != SG_INVALID_ID) sg_destroy_view(p.view);
            if (p.img.id != SG_INVALID_ID) sg_destroy_image(p.img);
        }
    }
    _pages.clear();
    _pageViews.clear();
    _pendingPageRgba.clear();
    _default = nullptr;
}

MtsdfFont* FontTable::resolve(const std::string& familyName) const {
    if (!familyName.empty()) {
        std::string key = familyName;
        for (char& c : key) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        auto it = _fonts.find(key);
        if (it != _fonts.end()) return it->second.get();
    }
    return _default;
}

} // namespace dc
