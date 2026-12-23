#pragma once

#include <string>
#include <unordered_map>
#include <vector>

#include "sokol_gfx.h"
#include "render/MtsdfFont.h"

namespace dc {

struct TextureEntry {
    sg_image img = {SG_INVALID_ID};
    sg_view view = {SG_INVALID_ID};
    int width = 0;
    int height = 0;
    float u0 = 0.f, v0 = 0.f, u1 = 1.f, v1 = 1.f;
    bool owned = true;
    bool valid() const { return view.id != SG_INVALID_ID; }
};

class TextureCache {
public:
    ~TextureCache();
    // Unified DATL v2/v3 (atlases/ui.datl): ortak sayfalardan hem FontTable hem sprite'lari yukler
    bool loadUnifiedAtlasFromVfs(const std::string& atlasPath, FontTable& fonts);
    // Remote/DLC modul atlasi (<prefix>/atlases/ui.datl): sprite'lari prefix altina ekler, unmount'ta VRAM temizler
    bool loadModuleAtlasFromVfs(const std::string& prefix, const std::string& atlasPath);
    void unloadModule(const std::string& prefix);
    // Geriye uyumlu DATL v1 sprite atlasi
    bool loadAtlasFromVfs(const std::string& atlasPath);
    const TextureEntry* load(const std::string& filepath);
    void setBaseDir(const std::string& baseDir);
    const std::vector<AtlasPageView>& atlasPages() const { return _atlasPages; }
    const std::unordered_map<std::string, std::vector<AtlasPageView>>& modulePages() const { return _modulePages; }
    void shutdown();

private:
    std::unordered_map<std::string, TextureEntry> _cache;
    std::string _baseDir;
    sg_image _atlasImg = {SG_INVALID_ID};
    sg_view _atlasView = {SG_INVALID_ID};
    std::vector<AtlasPageView> _atlasPages;
    std::unordered_map<std::string, std::vector<AtlasPageView>> _modulePages;
    std::unordered_map<std::string, std::vector<std::string>> _moduleKeys;
};

} // namespace dc
