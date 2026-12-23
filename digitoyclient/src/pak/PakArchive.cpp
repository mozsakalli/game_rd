#include "pak/PakArchive.h"
#include "stb_image.h"

#include <algorithm>
#include <cctype>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>

namespace fs = std::filesystem;

namespace dc {

namespace {
struct DpkHeader {
    char magic[4]; // "DPK1"
    uint32_t version;
    uint32_t entryCount;
    uint32_t indexOffset;
};
} // namespace

std::string PakArchive::normalizePath(const std::string& raw) {
    std::string s = raw;
    for (char& c : s) {
        if (c == '\\') c = '/';
    }
    // Query/hash kismini ayir
    size_t q = s.find_first_of("?#");
    if (q != std::string::npos) s.resize(q);

    // Segment bazli "." ve ".." cozumu
    std::vector<std::string> parts;
    size_t i = 0;
    while (i < s.size()) {
        while (i < s.size() && s[i] == '/') i++;
        size_t j = i;
        while (j < s.size() && s[j] != '/') j++;
        if (j > i) {
            std::string seg = s.substr(i, j - i);
            if (seg == ".") {
                // atla
            } else if (seg == "..") {
                if (!parts.empty()) parts.pop_back();
            } else {
                parts.push_back(std::move(seg));
            }
        }
        i = j;
    }
    std::string out;
    for (size_t k = 0; k < parts.size(); k++) {
        if (k > 0) out.push_back('/');
        out += parts[k];
    }
    for (char& c : out) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return out;
}

bool PakArchive::openFromFile(const std::string& pakPath) {
    close();
    std::ifstream f(pakPath, std::ios::binary | std::ios::ate);
    if (!f) return false;
    std::streamsize sz = f.tellg();
    if (sz < static_cast<std::streamsize>(sizeof(DpkHeader))) return false;
    f.seekg(0, std::ios::beg);
    _ownedBuf.resize(static_cast<size_t>(sz));
    if (!f.read(reinterpret_cast<char*>(_ownedBuf.data()), sz)) {
        _ownedBuf.clear();
        return false;
    }
    _data = _ownedBuf.data();
    _size = _ownedBuf.size();
    return parseIndex();
}

bool PakArchive::openFromMemory(const uint8_t* data, size_t size) {
    close();
    if (!data || size < sizeof(DpkHeader)) return false;
    _data = data;
    _size = size;
    return parseIndex();
}

void PakArchive::close() {
    _ownedBuf.clear();
    _data = nullptr;
    _size = 0;
    _entryPage.clear();
    _entries.clear();
}

bool PakArchive::parseIndex() {
    DpkHeader hdr{};
    std::memcpy(&hdr, _data, sizeof(hdr));
    if (std::memcmp(hdr.magic, "DPK1", 4) != 0 || hdr.version != 1) {
        close();
        return false;
    }
    if (hdr.indexOffset > _size) {
        close();
        return false;
    }

    size_t pos = hdr.indexOffset;
    auto readU32 = [&](uint32_t& v) -> bool {
        if (pos + 4 > _size) return false;
        std::memcpy(&v, _data + pos, 4);
        pos += 4;
        return true;
    };
    auto readU16 = [&](uint16_t& v) -> bool {
        if (pos + 2 > _size) return false;
        std::memcpy(&v, _data + pos, 2);
        pos += 2;
        return true;
    };

    _entries.clear();
    _entries.reserve(hdr.entryCount);
    for (uint32_t i = 0; i < hdr.entryCount; i++) {
        uint16_t nameLen = 0;
        uint32_t off = 0, sz = 0, fl = 0;
        if (!readU16(nameLen) || pos + nameLen > _size) { close(); return false; }
        std::string name(reinterpret_cast<const char*>(_data + pos), nameLen);
        pos += nameLen;
        if (!readU32(off) || !readU32(sz) || !readU32(fl)) { close(); return false; }
        if (static_cast<size_t>(off) + sz > _size) { close(); return false; }

        std::string key = normalizePath(name);
        if (key == "__entry__") {
            _entryPage.assign(reinterpret_cast<const char*>(_data + off), sz);
            continue;
        }
        _entries[key] = {key, off, sz, fl};
    }
    return true;
}

bool PakArchive::exists(const std::string& relPath) const {
    if (!isOpen()) return false;
    return _entries.find(normalizePath(relPath)) != _entries.end();
}

bool PakArchive::readBytes(const std::string& relPath, std::vector<uint8_t>& out) const {
    if (!isOpen()) return false;
    auto it = _entries.find(normalizePath(relPath));
    if (it == _entries.end()) return false;
    const auto& e = it->second;
    if (e.flags == 1 && e.size > 4) {
        uint32_t rawLen = 0;
        std::memcpy(&rawLen, _data + e.offset, 4);
        if (rawLen == 0 || rawLen > 256u * 1024u * 1024u) return false;
        out.resize(rawLen);
        int dec = stbi_zlib_decode_buffer(
            reinterpret_cast<char*>(out.data()), static_cast<int>(rawLen),
            reinterpret_cast<const char*>(_data + e.offset + 4), static_cast<int>(e.size - 4));
        if (dec != static_cast<int>(rawLen)) {
            out.clear();
            return false;
        }
        return true;
    }
    out.resize(e.size);
    if (e.size > 0)
        std::memcpy(out.data(), _data + e.offset, e.size);
    return true;
}

std::string PakArchive::readText(const std::string& relPath) const {
    std::vector<uint8_t> buf;
    if (!readBytes(relPath, buf)) return {};
    return std::string(reinterpret_cast<const char*>(buf.data()), buf.size());
}

std::vector<std::string> PakArchive::listWithPrefix(const std::string& prefix, const std::string& ext) const {
    std::vector<std::string> res;
    if (!isOpen()) return res;
    std::string pfx = normalizePath(prefix);
    if (!pfx.empty() && pfx.back() != '/') pfx.push_back('/');
    std::string extLow = ext;
    for (char& c : extLow) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));

    for (const auto& kv : _entries) {
        const std::string& k = kv.first;
        if (!pfx.empty() && k.rfind(pfx, 0) != 0) continue;
        if (!extLow.empty()) {
            if (k.size() < extLow.size() || k.compare(k.size() - extLow.size(), extLow.size(), extLow) != 0)
                continue;
        }
        res.push_back(k);
    }
    std::sort(res.begin(), res.end());
    return res;
}

// ===== AssetVfs =====

AssetVfs& AssetVfs::instance() {
    static AssetVfs vfs;
    return vfs;
}

void AssetVfs::mountPak(PakArchive* pak, const std::string& prefix) {
    if (!pak || !pak->isOpen()) return;
    std::string norm = PakArchive::normalizePath(prefix);
    for (auto& m : _mounts) {
        if (m.prefix == norm) { m.pak = pak; return; }
    }
    _mounts.push_back({std::move(norm), pak});
    // En uzun prefix once eslessin (or. "offer/v2" > "offer" > "")
    std::sort(_mounts.begin(), _mounts.end(),
              [](const Mount& a, const Mount& b) { return a.prefix.size() > b.prefix.size(); });
}

void AssetVfs::unmountPak(const std::string& prefix) {
    std::string norm = PakArchive::normalizePath(prefix);
    _mounts.erase(std::remove_if(_mounts.begin(), _mounts.end(),
                                 [&](const Mount& m) { return m.prefix == norm; }),
                  _mounts.end());
}

void AssetVfs::unmountAll() { _mounts.clear(); }

const PakArchive* AssetVfs::resolveMount(const std::string& path, std::string& outKey) const {
    if (_mounts.empty()) return nullptr;
    std::string norm = PakArchive::normalizePath(path);
    for (const auto& m : _mounts) {
        if (!m.pak || !m.pak->isOpen()) continue;
        if (m.prefix.empty()) {
            if (m.pak->exists(norm)) { outKey = norm; return m.pak; }
        } else if (norm.rfind(m.prefix + "/", 0) == 0) {
            std::string sub = norm.substr(m.prefix.size() + 1);
            if (m.pak->exists(sub)) { outKey = std::move(sub); return m.pak; }
        }
    }
    return nullptr;
}

bool AssetVfs::exists(const std::string& path) const {
    std::string key;
    if (resolveMount(path, key)) return true;
    return fs::exists(fs::path(path));
}

bool AssetVfs::readBytes(const std::string& path, std::vector<uint8_t>& out) const {
    std::string key;
    if (const PakArchive* p = resolveMount(path, key)) {
        if (p->readBytes(key, out)) return true;
    }
    std::ifstream f(path, std::ios::binary | std::ios::ate);
    if (!f) return false;
    std::streamsize sz = f.tellg();
    if (sz < 0) return false;
    f.seekg(0, std::ios::beg);
    out.resize(static_cast<size_t>(sz));
    return sz == 0 || static_cast<bool>(f.read(reinterpret_cast<char*>(out.data()), sz));
}

std::string AssetVfs::readText(const std::string& path) const {
    std::string key;
    if (const PakArchive* p = resolveMount(path, key)) {
        return p->readText(key);
    }
    std::ifstream f(path, std::ios::binary);
    if (!f) return {};
    std::ostringstream ss;
    ss << f.rdbuf();
    return ss.str();
}

std::vector<std::string> AssetVfs::listDir(const std::string& dirPath, const std::string& ext) const {
    if (!_mounts.empty()) {
        std::string norm = PakArchive::normalizePath(dirPath);
        for (const auto& m : _mounts) {
            if (!m.pak || !m.pak->isOpen()) continue;
            if (m.prefix.empty()) {
                auto list = m.pak->listWithPrefix(norm, ext);
                if (!list.empty()) return list;
            } else if (norm == m.prefix || norm.rfind(m.prefix + "/", 0) == 0) {
                std::string sub = (norm == m.prefix) ? "" : norm.substr(m.prefix.size() + 1);
                auto list = m.pak->listWithPrefix(sub, ext);
                if (!list.empty()) {
                    for (auto& item : list) item = m.prefix + "/" + item;
                    return list;
                }
            }
        }
    }
    std::vector<std::string> out;
    fs::path p(dirPath);
    if (!fs::exists(p) || !fs::is_directory(p)) return out;
    std::string extLow = ext;
    for (char& c : extLow) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    for (const auto& e : fs::directory_iterator(p)) {
        if (!e.is_regular_file()) continue;
        std::string eExt = e.path().extension().string();
        for (char& c : eExt) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
        if (!extLow.empty() && eExt != extLow) continue;
        out.push_back(e.path().string());
    }
    std::sort(out.begin(), out.end());
    return out;
}

} // namespace dc
