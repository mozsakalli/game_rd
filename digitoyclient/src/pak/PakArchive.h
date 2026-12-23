#pragma once

#include <cstdint>
#include <string>
#include <unordered_map>
#include <vector>

namespace dc {

struct PakEntry {
    std::string path;
    uint32_t offset = 0;
    uint32_t size = 0;
    uint32_t flags = 0;
};

// DPK1 ikili arsiv okuyucu: masaustunde dosyadan, Android'de AAsset_getBuffer (mmap) ile sifir-kopya okur.
class PakArchive {
public:
    bool openFromFile(const std::string& pakPath);
    bool openFromMemory(const uint8_t* data, size_t size);
    void close();

    bool isOpen() const { return _data != nullptr && _size > 0; }
    const std::string& entryPage() const { return _entryPage; }
    size_t entryCount() const { return _entries.size(); }

    bool exists(const std::string& relPath) const;
    bool readBytes(const std::string& relPath, std::vector<uint8_t>& out) const;
    std::string readText(const std::string& relPath) const;
    std::vector<std::string> listWithPrefix(const std::string& prefix, const std::string& ext = "") const;

    static std::string normalizePath(const std::string& raw);

private:
    bool parseIndex();

    std::vector<uint8_t> _ownedBuf;
    const uint8_t* _data = nullptr;
    size_t _size = 0;
    std::string _entryPage;
    std::unordered_map<std::string, PakEntry> _entries;
};

// Birlesik sanal dosya sistemi: birden fazla .pak (ana game.pak + remote offer/minigame modulleri)
// prefix bazli mount edilebilir; pak'ta yoksa (dev modu) dogrudan diskten okur.
class AssetVfs {
public:
    static AssetVfs& instance();

    // prefix == "" -> ana paket; prefix == "offer" -> "/offer/..." veya "offer/..." yollari bu pak'a yonlenir.
    void mountPak(PakArchive* pak, const std::string& prefix = "");
    void unmountPak(const std::string& prefix);
    void unmountAll();
    bool hasPak() const { return !_mounts.empty(); }

    bool exists(const std::string& path) const;
    bool readBytes(const std::string& path, std::vector<uint8_t>& out) const;
    std::string readText(const std::string& path) const;
    std::vector<std::string> listDir(const std::string& dirPath, const std::string& ext = "") const;

private:
    struct Mount {
        std::string prefix; // normalize edilmis (or. "" veya "offer")
        PakArchive* pak = nullptr;
    };
    const PakArchive* resolveMount(const std::string& path, std::string& outKey) const;

    std::vector<Mount> _mounts;
};

} // namespace dc
