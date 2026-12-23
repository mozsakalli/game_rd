#pragma once

#include <string>
#include <vector>

namespace dc {

struct PakBuildReport {
    bool ok = false;
    int fileCount = 0;
    int fontCount = 0;
    int fxCount = 0;
    int imageCount = 0;
    size_t totalBytes = 0;
    std::vector<std::string> packedPaths;
    std::string error;
};

// Giriş HTML'den başlayarak BFS bağımlılık taraması (tree-shaking) + font .dmtf pişirme + DPK1 .pak üretici.
class PakBuilder {
public:
    static PakBuildReport build(const std::string& entryHtmlPath, const std::string& outPakPath, bool moduleMode = false);
    // Dev (klasor) modu icin hash-cache'li unified atlas (<oyun>/.cache/ui.datl) uretir/dogrular.
    static bool ensureDevAtlas(const std::string& entryHtmlPath, std::string& outAtlasPath);
};

} // namespace dc
