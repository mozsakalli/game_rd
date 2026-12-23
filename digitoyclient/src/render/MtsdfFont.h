#pragma once

#include <cstdint>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#include "sokol_gfx.h"

namespace dc {

class PagedAtlasBuilder;

struct GlyphInfo {
    uint32_t codepoint = 0;
    uint16_t page = 0;
    float u0 = 0.f, v0 = 0.f, u1 = 0.f, v1 = 0.f; // atlas UV
    float planeL = 0.f, planeT = 0.f, planeR = 0.f, planeB = 0.f; // 1em biriminde quad ofseti (y-down)
    float advance = 0.f; // 1em biriminde yatay ilerleme
    bool hasQuad = false;
};

struct TextLine {
    size_t start = 0;
    size_t end = 0;
    float width = 0.f;
};

// Dogrudan msdfgen + stb_truetype tabanli nihai MTSDF font atlasi.
// Dev'de TTF'den aninda pisirir; release'te .pak icindeki hazir atlas yuklenir.
class MtsdfFont {
public:
    ~MtsdfFont();

    bool loadFromTtf(const std::string& ttfPath, int glyphPx = 36, float pxRange = 4.0f);
    // TTF cmap tablosundaki TUM glifleri siki bounding-box ile ortak MaxRects sayfali atlasa pisirir
    bool bakeIntoPagedAtlas(const std::string& ttfPath, PagedAtlasBuilder& atlas, int glyphPx = 40, float pxRange = 5.0f);
    bool saveBaked(const std::string& dmtfPath) const;
    bool loadBaked(const std::string& dmtfPath);
    void uploadToGpu(); // sokol_gfx kurulduktan sonra cagrilir
    void shutdown();

    // Paylasimli atlas sayfalarini bu fonta baglar (DATL v2 / FontTable ortak sayfa modu)
    void bindSharedPages(const std::vector<sg_view>* sharedViews, int atlasW, int atlasH, int piecesX, int piecesY);
    void initMetrics(int glyphPx, float pxRange, float ascent, float descent, float lineHeight);
    void addGlyph(const GlyphInfo& g);
    const std::unordered_map<uint32_t, GlyphInfo>& glyphs() const { return _glyphs; }

    const GlyphInfo* findGlyph(uint32_t cp) const;
    void layoutLines(const std::string& utf8, float fontSize, float maxWidth, bool wrap, std::vector<TextLine>& outLines) const;
    void measureText(const std::string& utf8, float fontSize, float maxWidth, bool wrap, float& outW, float& outH) const;
    float longestWordWidth(const std::string& utf8, float fontSize) const;

    float ascent() const { return _ascent; }
    float descent() const { return _descent; }
    float lineHeight() const { return _lineHeight; }
    float pxRange() const { return _pxRange; }
    int glyphPx() const { return _glyphPx; }
    int atlasW() const { return _atlasW; }
    int atlasH() const { return _atlasH; }
    int piecesX() const { return _piecesX; }
    int piecesY() const { return _piecesY; }
    sg_view gpuView(uint16_t page = 0) const;
    bool isLoaded() const { return !_atlasRgba.empty() || (_sharedViews && !_sharedViews->empty()) || !_glyphs.empty(); }

    static uint32_t nextUtf8(const std::string& s, size_t& i);

private:
    std::unordered_map<uint32_t, GlyphInfo> _glyphs;
    std::vector<uint8_t> _atlasRgba;
    const std::vector<sg_view>* _sharedViews = nullptr;
    int _atlasW = 0;
    int _atlasH = 0;
    int _piecesX = 0;
    int _piecesY = 0;
    int _glyphPx = 36;
    float _pxRange = 4.0f;
    float _ascent = 0.8f;
    float _descent = -0.2f;
    float _lineHeight = 1.2f;
    sg_image _img = {SG_INVALID_ID};
    sg_view _view = {SG_INVALID_ID};
};

struct AtlasPageView {
    sg_image img = {SG_INVALID_ID};
    sg_view view = {SG_INVALID_ID};
    int width = 0;
    int height = 0;
    int piecesX = 0;
    int piecesY = 0;
    bool owned = true;
};

// Coklu font tablosu (CSS font-family: primary / bold / regular / light + @font-face).
// Tum fontlar ortak 2048x2048 MaxRects sayfalarini (sol ust 0,0 UiPieces dahil) paylasir -> 0 texture switch!
class FontTable {
public:
    bool loadFont(const std::string& familyName, const std::string& ttfPath, int glyphPx = 40, float pxRange = 5.0f);
    // Tum @font-face fontlarini tek ortak 2048x2048 MaxRects sayfali atlasa (disk cache'li) yukler
    bool loadSharedFonts(const std::vector<std::pair<std::string, std::string>>& familyPaths,
                         const std::string& cachePath = "", int glyphPx = 40, float pxRange = 5.0f);
    // Unified DATL v2 (atlases/ui.datl) icinden fontlari ve paylasimli sayfa view'larini yukler
    void registerExternalFont(const std::string& familyName, std::unique_ptr<MtsdfFont> font);
    void setExternalPages(std::vector<AtlasPageView> pages);

    void uploadAllToGpu();
    void shutdown();

    MtsdfFont* resolve(const std::string& familyName) const;
    MtsdfFont* defaultFont() const { return _default; }
    const std::vector<AtlasPageView>& pages() const { return _pages; }

private:
    std::unordered_map<std::string, std::unique_ptr<MtsdfFont>> _fonts;
    std::vector<AtlasPageView> _pages;
    std::vector<sg_view> _pageViews;
    std::vector<std::vector<uint8_t>> _pendingPageRgba;
    MtsdfFont* _default = nullptr;

    void rebindSharedViews();
};

} // namespace dc
