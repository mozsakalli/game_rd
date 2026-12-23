#pragma once

#include <algorithm>
#include <climits>
#include <cstdint>
#include <cstring>
#include <vector>

#include "render/UiPieces.h"

namespace dc {

// Klasik MaxRects Best-Short-Side-Fit (BSSF) 2D dikdortgen paketleyici.
// Gevsek grid / shelf yerine font gliflerini ve UI sprite'larini siki sekilde yerlestirir.
class MaxRectsBin {
public:
    struct Rect {
        int x = 0, y = 0, w = 0, h = 0;
    };

    void init(int width, int height) {
        _w = width;
        _h = height;
        _free.clear();
        _free.push_back({0, 0, width, height});
    }

    // Sabit bir alani (or. sol ust 0,0 UiPieces bolgesi) rezerve eder.
    bool reserve(int x, int y, int w, int h) {
        Rect used{x, y, w, h};
        size_t n = _free.size();
        for (size_t i = 0; i < n; ) {
            if (splitFreeNode(_free[i], used)) {
                _free.erase(_free.begin() + static_cast<ptrdiff_t>(i));
                n--;
            } else {
                i++;
            }
        }
        pruneFreeList();
        return true;
    }

    bool insert(int w, int h, Rect& out) {
        if (w <= 0 || h <= 0) return false;
        int bestShort = INT_MAX;
        int bestLong = INT_MAX;
        int bestIdx = -1;
        Rect best{};

        for (size_t i = 0; i < _free.size(); i++) {
            const auto& f = _free[i];
            if (f.w >= w && f.h >= h) {
                int remX = f.w - w;
                int remY = f.h - h;
                int shortSide = std::min(remX, remY);
                int longSide = std::max(remX, remY);
                if (shortSide < bestShort || (shortSide == bestShort && longSide < bestLong)) {
                    best = {f.x, f.y, w, h};
                    bestShort = shortSide;
                    bestLong = longSide;
                    bestIdx = static_cast<int>(i);
                }
            }
        }

        if (bestIdx < 0) return false;

        size_t n = _free.size();
        for (size_t i = 0; i < n; ) {
            if (splitFreeNode(_free[i], best)) {
                _free.erase(_free.begin() + static_cast<ptrdiff_t>(i));
                n--;
            } else {
                i++;
            }
        }
        pruneFreeList();
        out = best;
        return true;
    }

    int width() const { return _w; }
    int height() const { return _h; }

private:
    int _w = 0, _h = 0;
    std::vector<Rect> _free;

    static bool isContainedIn(const Rect& a, const Rect& b) {
        return a.x >= b.x && a.y >= b.y &&
               a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h;
    }

    // Degerle kopyala: _free.push_back() vector'u reallocate ederse referans gecersiz kalmasin (ASan UAF onlemi)
    bool splitFreeNode(Rect freeNode, const Rect& used) {
        if (used.x >= freeNode.x + freeNode.w || used.x + used.w <= freeNode.x ||
            used.y >= freeNode.y + freeNode.h || used.y + used.h <= freeNode.y)
            return false;

        if (used.x < freeNode.x + freeNode.w && used.x + used.w > freeNode.x) {
            if (used.y > freeNode.y && used.y < freeNode.y + freeNode.h) {
                Rect n = freeNode;
                n.h = used.y - n.y;
                _free.push_back(n);
            }
            if (used.y + used.h < freeNode.y + freeNode.h) {
                Rect n = freeNode;
                n.y = used.y + used.h;
                n.h = freeNode.y + freeNode.h - n.y;
                _free.push_back(n);
            }
        }
        if (used.y < freeNode.y + freeNode.h && used.y + used.h > freeNode.y) {
            if (used.x > freeNode.x && used.x < freeNode.x + freeNode.w) {
                Rect n = freeNode;
                n.w = used.x - n.x;
                _free.push_back(n);
            }
            if (used.x + used.w < freeNode.x + freeNode.w) {
                Rect n = freeNode;
                n.x = used.x + used.w;
                n.w = freeNode.x + freeNode.w - n.x;
                _free.push_back(n);
            }
        }
        return true;
    }

    void pruneFreeList() {
        for (size_t i = 0; i < _free.size(); i++) {
            for (size_t j = i + 1; j < _free.size(); ) {
                if (isContainedIn(_free[i], _free[j])) {
                    _free.erase(_free.begin() + static_cast<ptrdiff_t>(i));
                    i--;
                    break;
                }
                if (isContainedIn(_free[j], _free[i])) {
                    _free.erase(_free.begin() + static_cast<ptrdiff_t>(j));
                } else {
                    j++;
                }
            }
        }
    }
};

// 2048x2048 sayfali ortak UI atlasi (her sayfanin sol ust 0,0'inda 512x128 UiPieces SDF bolgesi bulunur).
struct PagedAtlasPage {
    int width = 2048;
    int height = 2048;
    int piecesX = 0;
    int piecesY = 0;
    MaxRectsBin bin;
    std::vector<uint8_t> rgba;
};

class PagedAtlasBuilder {
public:
    explicit PagedAtlasBuilder(int pageSize = 2048, int gutter = 2)
        : _pageSize(pageSize), _gutter(gutter) {}

    int addPage() {
        PagedAtlasPage p{};
        p.width = _pageSize;
        p.height = _pageSize;
        p.piecesX = 0;
        p.piecesY = 0;
        p.rgba.assign(static_cast<size_t>(_pageSize) * _pageSize * 4, 0);
        p.bin.init(_pageSize, _pageSize);
        // Sol ust (0,0) bolgesine UiPieces SDF parcalarini pisir ve rezerve et
        UiPieces::bakeRegionRgba(p.rgba.data(), _pageSize, _pageSize, 0, 0);
        p.bin.reserve(0, 0, UiPieces::kRegionW + _gutter, UiPieces::kRegionH + _gutter);
        _pages.push_back(std::move(p));
        return static_cast<int>(_pages.size()) - 1;
    }

    // Verilen w x h dikdortgeni (gutter dahil) mevcut aktif sayfaya veya yeni sayfaya yerlestirir.
    bool pack(int w, int h, int& outPage, int& outX, int& outY) {
        if (w <= 0 || h <= 0) return false;
        int pw = w + _gutter;
        int ph = h + _gutter;
        if (pw > _pageSize || ph > _pageSize) return false;

        if (_pages.empty()) addPage();

        // Once mevcut sayfalarda yer ara (siralama lokalitesini korumak icin son sayfadan geriye)
        MaxRectsBin::Rect r{};
        for (int i = static_cast<int>(_pages.size()) - 1; i >= 0; i--) {
            if (_pages[i].bin.insert(pw, ph, r)) {
                outPage = i;
                outX = r.x;
                outY = r.y;
                return true;
            }
        }
        int np = addPage();
        if (!_pages[np].bin.insert(pw, ph, r)) return false;
        outPage = np;
        outX = r.x;
        outY = r.y;
        return true;
    }

    void blitRgba(int pageIdx, int dstX, int dstY, int w, int h, const uint8_t* srcRgba) {
        if (pageIdx < 0 || pageIdx >= static_cast<int>(_pages.size()) || !srcRgba) return;
        auto& pg = _pages[pageIdx];
        for (int y = 0; y < h; y++) {
            std::memcpy(
                pg.rgba.data() + (static_cast<size_t>(dstY + y) * pg.width + dstX) * 4,
                srcRgba + static_cast<size_t>(y) * w * 4,
                static_cast<size_t>(w) * 4);
        }
    }

    std::vector<PagedAtlasPage>& pages() { return _pages; }
    const std::vector<PagedAtlasPage>& pages() const { return _pages; }
    int pageSize() const { return _pageSize; }

private:
    int _pageSize = 2048;
    int _gutter = 2;
    std::vector<PagedAtlasPage> _pages;
};

} // namespace dc
