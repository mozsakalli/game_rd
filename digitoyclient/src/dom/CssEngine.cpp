#include "dom/CssEngine.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <sstream>

namespace dc {

namespace {

std::string trim(const std::string& s) {
    size_t a = 0, b = s.size();
    while (a < b && std::isspace(static_cast<unsigned char>(s[a]))) a++;
    while (b > a && std::isspace(static_cast<unsigned char>(s[b - 1]))) b--;
    return s.substr(a, b - a);
}

std::string toLower(std::string s) {
    for (char& c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

std::string stripComments(const std::string& s) {
    std::string out;
    out.reserve(s.size());
    for (size_t i = 0; i < s.size(); ) {
        if (i + 1 < s.size() && s[i] == '/' && s[i + 1] == '*') {
            size_t end = s.find("*/", i + 2);
            if (end == std::string::npos) break;
            i = end + 2;
        } else {
            out.push_back(s[i++]);
        }
    }
    return out;
}

bool parseFloat(const std::string& s, float& out) {
    std::string t = trim(s);
    if (t.empty()) return false;
    char* end = nullptr;
    out = std::strtof(t.c_str(), &end);
    return end != t.c_str();
}

bool parsePx(const std::string& s, float& out) {
    std::string t = toLower(trim(s));
    if (t.size() >= 2 && t.compare(t.size() - 2, 2, "px") == 0)
        t.resize(t.size() - 2);
    return parseFloat(t, out);
}

bool parseLength(const std::string& s, Length& out) {
    std::string t = toLower(trim(s));
    if (t.empty() || t == "none" || t == "initial") { out = {}; return false; }
    if (t == "auto") { out = Length::autoVal(); return true; }
    if (t.back() == '%') {
        float v = 0;
        if (parseFloat(t.substr(0, t.size() - 1), v)) { out = Length::pct(v); return true; }
        return false;
    }
    if (t.size() >= 2 && (t.compare(t.size() - 2, 2, "vw") == 0 || t.compare(t.size() - 2, 2, "vh") == 0)) {
        float v = 0;
        if (parseFloat(t.substr(0, t.size() - 2), v)) { out = Length::pct(v); return true; }
        return false;
    }
    float v = 0;
    if (parsePx(t, v)) { out = Length::px(v); return true; }
    return false;
}

std::vector<std::string> splitSpacesTopLevel(const std::string& s) {
    std::vector<std::string> out;
    std::string cur;
    int depth = 0;
    for (char c : s) {
        if (c == '(') depth++;
        else if (c == ')' && depth > 0) depth--;
        if (depth == 0 && std::isspace(static_cast<unsigned char>(c))) {
            if (!cur.empty()) { out.push_back(cur); cur.clear(); }
        } else {
            cur.push_back(c);
        }
    }
    if (!cur.empty()) out.push_back(cur);
    return out;
}

std::vector<std::string> splitCommaTopLevel(const std::string& s) {
    std::vector<std::string> out;
    std::string cur;
    int depth = 0;
    for (char c : s) {
        if (c == '(') depth++;
        else if (c == ')' && depth > 0) depth--;
        if (depth == 0 && c == ',') {
            out.push_back(trim(cur));
            cur.clear();
        } else {
            cur.push_back(c);
        }
    }
    if (!trim(cur).empty()) out.push_back(trim(cur));
    return out;
}

int hexNibble(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return 10 + (c - 'a');
    if (c >= 'A' && c <= 'F') return 10 + (c - 'A');
    return -1;
}

void setYgEdge(YGNodeRef yg, YGEdge edge, const Length& l, bool isMargin) {
    if (l.unit == LengthUnit::Px) {
        if (isMargin) YGNodeStyleSetMargin(yg, edge, l.value);
        else YGNodeStyleSetPadding(yg, edge, l.value);
    } else if (l.unit == LengthUnit::Percent) {
        if (isMargin) YGNodeStyleSetMarginPercent(yg, edge, l.value);
        else YGNodeStyleSetPaddingPercent(yg, edge, l.value);
    } else if (l.unit == LengthUnit::Auto && isMargin) {
        YGNodeStyleSetMarginAuto(yg, edge);
    }
}

void setYgPos(YGNodeRef yg, YGEdge edge, const Length& l) {
    if (l.unit == LengthUnit::Px) YGNodeStyleSetPosition(yg, edge, l.value);
    else if (l.unit == LengthUnit::Percent) YGNodeStyleSetPositionPercent(yg, edge, l.value);
}

void parseEdge4(const std::string& val, Length out[4]) {
    auto parts = splitSpacesTopLevel(val);
    Length v[4];
    int n = 0;
    for (const auto& p : parts) {
        if (n < 4 && parseLength(p, v[n])) n++;
    }
    if (n == 1) { out[0] = out[1] = out[2] = out[3] = v[0]; }
    else if (n == 2) { out[0] = out[2] = v[0]; out[1] = out[3] = v[1]; }
    else if (n == 3) { out[0] = v[0]; out[1] = out[3] = v[1]; out[2] = v[2]; }
    else if (n >= 4) { out[0] = v[0]; out[1] = v[1]; out[2] = v[2]; out[3] = v[3]; }
}

bool parseFill(const std::string& val, FillStyle& out) {
    std::string t = trim(val);
    std::string tl = toLower(t);
    if (tl.rfind("linear-gradient(", 0) == 0 && t.back() == ')') {
        auto args = splitCommaTopLevel(t.substr(16, t.size() - 17));
        bool horiz = false;
        size_t idx = 0;
        if (!args.empty()) {
            std::string a0 = toLower(args[0]);
            if (a0.find("right") != std::string::npos || a0.find("90deg") != std::string::npos) {
                horiz = true; idx = 1;
            } else if (a0.find("bottom") != std::string::npos || a0.find("180deg") != std::string::npos || a0.find("deg") != std::string::npos) {
                idx = 1;
            }
        }
        // 2..kMaxStops renk duragini (opsiyonel % pozisyonuyla) ayristir
        GradientStop parsed[FillStyle::kMaxStops];
        bool hasPos[FillStyle::kMaxStops] = {};
        int count = 0;
        for (size_t i = idx; i < args.size() && count < FillStyle::kMaxStops; i++) {
            auto toks = splitSpacesTopLevel(args[i]);
            if (toks.empty()) continue;
            Color c{};
            if (!CssEngine::parseColor(toks[0], c)) continue;
            parsed[count].color = c;
            parsed[count].pos = -1.f;
            if (toks.size() >= 2) {
                std::string ps = trim(toks[1]);
                if (!ps.empty() && ps.back() == '%') {
                    float pct = 0.f;
                    if (parseFloat(ps.substr(0, ps.size() - 1), pct)) {
                        parsed[count].pos = std::clamp(pct * 0.01f, 0.f, 1.f);
                        hasPos[count] = true;
                    }
                }
            }
            count++;
        }
        if (count >= 2) {
            if (!hasPos[0]) { parsed[0].pos = 0.f; hasPos[0] = true; }
            if (!hasPos[count - 1]) { parsed[count - 1].pos = 1.f; hasPos[count - 1] = true; }
            // Pozisyonu belirtilmemis ara duraklari komsu bilinen pozisyonlar arasinda esit dagit
            int i = 0;
            while (i < count) {
                if (hasPos[i]) { i++; continue; }
                int start = i - 1;
                int end = i;
                while (end < count && !hasPos[end]) end++;
                float p0 = parsed[start].pos;
                float p1 = parsed[end].pos;
                int span = end - start;
                for (int k = start + 1; k < end; k++)
                    parsed[k].pos = p0 + (p1 - p0) * (static_cast<float>(k - start) / static_cast<float>(span));
                i = end;
            }
            out.type = horiz ? FillType::LinearHorizontal : FillType::LinearVertical;
            out.c0 = parsed[0].color;
            out.c1 = parsed[count - 1].color;
            out.stopCount = static_cast<uint8_t>(count);
            for (int k = 0; k < count; k++) out.stops[k] = parsed[k];
            return true;
        }
        return false;
    }
    if (tl.rfind("radial-gradient(", 0) == 0 && t.back() == ')') {
        auto args = splitCommaTopLevel(t.substr(16, t.size() - 17));
        Color c0{}, c1{};
        if (args.size() >= 2 && CssEngine::parseColor(args[args.size() - 2], c0) && CssEngine::parseColor(args[args.size() - 1], c1)) {
            out.type = FillType::Radial;
            out.c0 = c0;
            out.c1 = c1;
            return true;
        }
        return false;
    }
    Color solid{};
    if (CssEngine::parseColor(t, solid)) {
        out.type = FillType::Solid;
        out.c0 = solid;
        out.c1 = solid;
        return true;
    }
    return false;
}

bool parseTimeSec(const std::string& s, float& outSec) {
    std::string t = toLower(trim(s));
    if (t.size() > 2 && t.compare(t.size() - 2, 2, "ms") == 0) {
        float v = 0; if (parseFloat(t.substr(0, t.size() - 2), v)) { outSec = v * 0.001f; return true; }
    } else if (t.size() > 1 && t.back() == 's') {
        float v = 0; if (parseFloat(t.substr(0, t.size() - 1), v)) { outSec = v; return true; }
    }
    return false;
}

bool parseTimingFunc(const std::string& s, TimingFunc& out) {
    std::string t = toLower(trim(s));
    if (t == "linear") { out = {AnimEase::Linear, 0}; return true; }
    if (t == "ease") { out = {AnimEase::Ease, 0}; return true; }
    if (t == "ease-in") { out = {AnimEase::EaseIn, 0}; return true; }
    if (t == "ease-out") { out = {AnimEase::EaseOut, 0}; return true; }
    if (t == "ease-in-out") { out = {AnimEase::EaseInOut, 0}; return true; }
    if (t.rfind("cubic-bezier(", 0) == 0 && t.back() == ')') {
        auto ps = splitCommaTopLevel(t.substr(13, t.size() - 14));
        float x1 = 0, y1 = 0, x2 = 1, y2 = 1;
        if (ps.size() == 4 &&
            parseFloat(ps[0], x1) && parseFloat(ps[1], y1) &&
            parseFloat(ps[2], x2) && parseFloat(ps[3], y2))
        {
            out = TimingFunc::bezier(CubicBezierCache::intern(x1, y1, x2, y2));
            return true;
        }
    }
    return false;
}

bool parseFillMode(const std::string& s, AnimFillMode& out) {
    std::string t = toLower(trim(s));
    if (t == "none") { out = AnimFillMode::None; return true; }
    if (t == "forwards") { out = AnimFillMode::Forwards; return true; }
    if (t == "backwards") { out = AnimFillMode::Backwards; return true; }
    if (t == "both") { out = AnimFillMode::Both; return true; }
    return false;
}

bool parseAngleDeg(const std::string& raw, float& outDeg) {
    std::string rs = trim(raw);
    if (rs.size() > 3 && rs.compare(rs.size() - 3, 3, "deg") == 0)
        return parseFloat(rs.substr(0, rs.size() - 3), outDeg);
    if (rs.size() > 3 && rs.compare(rs.size() - 3, 3, "rad") == 0) {
        float r = 0;
        if (parseFloat(rs.substr(0, rs.size() - 3), r)) { outDeg = r * 57.2957795f; return true; }
        return false;
    }
    return parseFloat(rs, outDeg);
}

void parseTransformInto(const std::string& vl, Length& tx, Length& ty, float& sx, float& sy, float& rotDeg, float* rotXDeg, float* rotYDeg, uint8_t* outMask) {
    size_t ti = vl.find("translate(");
    if (ti != std::string::npos) {
        size_t end = vl.find(')', ti + 10);
        if (end != std::string::npos) {
            auto ps = splitCommaTopLevel(vl.substr(ti + 10, end - (ti + 10)));
            if (ps.size() >= 1) parseLength(ps[0], tx);
            if (ps.size() >= 2) parseLength(ps[1], ty);
            if (outMask) *outMask |= KF_Translate;
        }
    }
    size_t txi = vl.find("translatex(");
    if (txi != std::string::npos) {
        size_t end = vl.find(')', txi + 11);
        if (end != std::string::npos && parseLength(vl.substr(txi + 11, end - (txi + 11)), tx)) {
            if (outMask) *outMask |= KF_Translate;
        }
    }
    size_t tyi = vl.find("translatey(");
    if (tyi != std::string::npos) {
        size_t end = vl.find(')', tyi + 11);
        if (end != std::string::npos && parseLength(vl.substr(tyi + 11, end - (tyi + 11)), ty)) {
            if (outMask) *outMask |= KF_Translate;
        }
    }
    size_t si = vl.find("scale(");
    if (si != std::string::npos) {
        size_t end = vl.find(')', si + 6);
        if (end != std::string::npos) {
            auto ps = splitCommaTopLevel(vl.substr(si + 6, end - (si + 6)));
            float x = 1.f, y = 1.f;
            if (ps.size() >= 1 && parseFloat(ps[0], x)) {
                sx = x;
                sy = (ps.size() >= 2 && parseFloat(ps[1], y)) ? y : x;
                if (outMask) *outMask |= KF_Scale;
            }
        }
    }
    auto findRot = [&](const char* fn, float& target, bool markKf) {
        size_t flen = std::strlen(fn);
        size_t ri = vl.find(fn);
        if (ri != std::string::npos) {
            size_t end = vl.find(')', ri + flen);
            if (end != std::string::npos) {
                float deg = 0.f;
                if (parseAngleDeg(vl.substr(ri + flen, end - (ri + flen)), deg)) {
                    target = deg;
                    if (markKf && outMask) *outMask |= KF_Rotation;
                }
            }
        }
    };
    findRot("rotate(", rotDeg, true);
    findRot("rotatez(", rotDeg, true);
    if (rotXDeg) findRot("rotatex(", *rotXDeg, false);
    if (rotYDeg) findRot("rotatey(", *rotYDeg, false);
}

std::string stripQuotes(std::string s) {
    s = trim(s);
    if (s.size() >= 2 && ((s.front() == '"' && s.back() == '"') || (s.front() == '\'' && s.back() == '\'')))
        return s.substr(1, s.size() - 2);
    return s;
}

} // namespace

void CssEngine::clear() {
    _vars.clear();
    _rules.clear();
    _keyframes.clear();
    _fontFaces.clear();
    _filters.clear();
}

const KeyframeClip* CssEngine::findKeyframes(const std::string& name) const {
    auto it = _keyframes.find(name);
    return it != _keyframes.end() ? &it->second : nullptr;
}

void CssEngine::setSafeAreaInsets(float top, float right, float bottom, float left) {
    _safeTop = top;
    _safeRight = right;
    _safeBottom = bottom;
    _safeLeft = left;
}

bool CssEngine::parseColor(const std::string& raw, Color& out) {
    std::string s = toLower(trim(raw));
    // Renk sonundaki % stop bilgisini at ("#ff0000 50%")
    auto toks = splitSpacesTopLevel(s);
    if (!toks.empty()) s = toks[0];
    if (s.empty()) return false;
    if (s == "transparent") { out = Color::transparent(); return true; }
    if (s == "white") { out = Color::white(); return true; }
    if (s == "black") { out = {0, 0, 0, 1}; return true; }

    if (s[0] == '#') {
        std::string h = s.substr(1);
        if (h.size() == 3 || h.size() == 4) {
            int r = hexNibble(h[0]), g = hexNibble(h[1]), b = hexNibble(h[2]);
            int a = h.size() == 4 ? hexNibble(h[3]) : 15;
            if (r < 0 || g < 0 || b < 0 || a < 0) return false;
            out = {(r * 17) / 255.f, (g * 17) / 255.f, (b * 17) / 255.f, (a * 17) / 255.f};
            return true;
        }
        if (h.size() == 6 || h.size() == 8) {
            auto byte = [&](size_t off) -> int {
                int hi = hexNibble(h[off]), lo = hexNibble(h[off + 1]);
                return (hi < 0 || lo < 0) ? -1 : (hi << 4) | lo;
            };
            int r = byte(0), g = byte(2), b = byte(4);
            int a = h.size() == 8 ? byte(6) : 255;
            if (r < 0 || g < 0 || b < 0 || a < 0) return false;
            out = {r / 255.f, g / 255.f, b / 255.f, a / 255.f};
            return true;
        }
        return false;
    }

    if ((s.rfind("rgba(", 0) == 0 || s.rfind("rgb(", 0) == 0) && s.back() == ')') {
        size_t open = s.find('(');
        auto parts = splitCommaTopLevel(s.substr(open + 1, s.size() - open - 2));
        if (parts.size() >= 3) {
            float r = 0, g = 0, b = 0, a = 1.f;
            if (parseFloat(parts[0], r) && parseFloat(parts[1], g) && parseFloat(parts[2], b)) {
                if (parts.size() >= 4) parseFloat(parts[3], a);
                out = {r / 255.f, g / 255.f, b / 255.f, std::clamp(a, 0.f, 1.f)};
                return true;
            }
        }
    }
    return false;
}

std::string CssEngine::resolveVars(const std::string& val) const {
    if (val.find("var(") == std::string::npos && val.find("env(") == std::string::npos)
        return val;
    std::string out = val;
    for (int iter = 0; iter < 6; iter++) {
        size_t pv = out.find("var(");
        size_t pe = out.find("env(");
        bool isEnv = false;
        size_t p = pv;
        if (pe != std::string::npos && (pv == std::string::npos || pe < pv)) {
            p = pe;
            isEnv = true;
        }
        if (p == std::string::npos) break;
        size_t close = out.find(')', p + 4);
        if (close == std::string::npos) break;
        std::string inner = trim(out.substr(p + 4, close - (p + 4)));
        std::string name = inner;
        std::string fallback;
        size_t comma = inner.find(',');
        if (comma != std::string::npos) {
            name = trim(inner.substr(0, comma));
            fallback = trim(inner.substr(comma + 1));
        }
        std::string rep;
        if (isEnv) {
            std::string nl = toLower(name);
            auto fmtPx = [](float v) {
                char buf[32];
                std::snprintf(buf, sizeof(buf), "%.2fpx", v);
                return std::string(buf);
            };
            if (nl == "safe-area-inset-top") rep = fmtPx(_safeTop);
            else if (nl == "safe-area-inset-right") rep = fmtPx(_safeRight);
            else if (nl == "safe-area-inset-bottom") rep = fmtPx(_safeBottom);
            else if (nl == "safe-area-inset-left") rep = fmtPx(_safeLeft);
            else rep = fallback.empty() ? "0px" : fallback;
        } else {
            auto it = _vars.find(name);
            rep = (it != _vars.end()) ? it->second : fallback;
        }
        out.replace(p, close - p + 1, rep);
    }
    return out;
}

std::vector<CssDecl> CssEngine::parseDecls(const std::string& block) {
    std::vector<CssDecl> out;
    size_t i = 0, n = block.size();
    while (i < n) {
        size_t semi = block.find(';', i);
        if (semi == std::string::npos) semi = n;
        std::string item = trim(block.substr(i, semi - i));
        i = semi + 1;
        size_t colon = item.find(':');
        if (colon == std::string::npos) continue;
        std::string prop = toLower(trim(item.substr(0, colon)));
        std::string val = trim(item.substr(colon + 1));
        if (!prop.empty() && !val.empty())
            out.push_back({std::move(prop), std::move(val)});
    }
    return out;
}

bool CssEngine::parseSelector(const std::string& sel, CssRule& outRule) {
    std::string s = trim(sel);
    if (s.empty()) return false;
    // ::before / ::after gibi pseudo-elementleri simdilik atla
    if (s.find("::") != std::string::npos) return false;

    std::vector<std::string> tokens;
    std::string cur;
    for (char c : s) {
        if (c == '>') {
            if (!cur.empty()) { tokens.push_back(cur); cur.clear(); }
            tokens.push_back(">");
        } else if (std::isspace(static_cast<unsigned char>(c))) {
            if (!cur.empty()) { tokens.push_back(cur); cur.clear(); }
        } else {
            cur.push_back(c);
        }
    }
    if (!cur.empty()) tokens.push_back(cur);
    if (tokens.empty()) return false;

    bool nextDirect = false;
    for (size_t i = 0; i < tokens.size(); i++) {
        const std::string& tok = tokens[i];
        if (tok == ">") { nextDirect = true; continue; }
        std::string partStr = tok;
        if (i == tokens.size() - 1) {
            size_t col = partStr.find(':');
            if (col != std::string::npos) {
                outRule.pseudo = toLower(partStr.substr(col + 1));
                partStr = partStr.substr(0, col);
            }
        }
        if (partStr.empty()) return false;
        CssSelectorPart sp;
        sp.directChild = nextDirect;
        nextDirect = false;

        if (partStr == "*") {
            sp.tag = "*";
        } else {
            // Compound selector: [tag][#id][.cls1][.cls2]...
            size_t pos = 0, len = partStr.size();
            if (partStr[0] != '.' && partStr[0] != '#') {
                size_t next = partStr.find_first_of(".#", 0);
                if (next == std::string::npos) next = len;
                sp.tag = toLower(partStr.substr(0, next));
                pos = next;
            }
            while (pos < len) {
                char kind = partStr[pos++];
                size_t next = partStr.find_first_of(".#", pos);
                if (next == std::string::npos) next = len;
                std::string seg = partStr.substr(pos, next - pos);
                if (!seg.empty()) {
                    if (kind == '#') sp.id = seg;
                    else if (kind == '.') sp.classes.push_back(seg);
                }
                pos = next;
            }
        }
        outRule.parts.push_back(std::move(sp));
    }
    return !outRule.parts.empty();
}

void CssEngine::addStylesheet(const std::string& css, const std::string& baseDir) {
    std::string s = stripComments(css);
    size_t i = 0, n = s.size();
    while (i < n) {
        while (i < n && std::isspace(static_cast<unsigned char>(s[i]))) i++;
        if (i >= n) break;

        if (s[i] == '@') {
            size_t brace = s.find('{', i);
            size_t semi = s.find(';', i);
            if (semi != std::string::npos && (brace == std::string::npos || semi < brace)) {
                std::string stmt = trim(s.substr(i, semi - i));
                std::string sl = toLower(stmt);
                // @filter <name> url("<path>");
                if (sl.rfind("@filter", 0) == 0 && stmt.size() > 7 &&
                    std::isspace(static_cast<unsigned char>(stmt[7]))) {
                    std::string rest = trim(stmt.substr(7));
                    size_t sp = 0;
                    while (sp < rest.size() && !std::isspace(static_cast<unsigned char>(rest[sp]))) sp++;
                    std::string fname = toLower(stripQuotes(rest.substr(0, sp)));
                    std::string after = trim(rest.substr(sp));
                    size_t u = toLower(after).find("url(");
                    if (!fname.empty() && u != std::string::npos) {
                        size_t end = after.find(')', u + 4);
                        if (end != std::string::npos) {
                            std::string src = stripQuotes(after.substr(u + 4, end - (u + 4)));
                            if (!src.empty())
                                _filters.push_back(FilterDecl{std::move(fname), std::move(src), baseDir});
                        }
                    }
                }
                i = semi + 1;
                continue;
            }
            if (brace == std::string::npos) break;
            std::string header = trim(s.substr(i, brace - i));
            int depth = 1;
            size_t p = brace + 1;
            while (p < n && depth > 0) {
                if (s[p] == '{') depth++;
                else if (s[p] == '}') depth--;
                p++;
            }
            std::string blockBody = s.substr(brace + 1, (p > brace + 1 ? p - brace - 2 : 0));
            i = p;

            std::string hl = toLower(header);
            if (hl.rfind("@keyframes", 0) == 0) {
                std::string kfName = trim(header.substr(10));
                if (!kfName.empty()) parseKeyframesBlock(kfName, blockBody);
            } else if (hl.rfind("@font-face", 0) == 0) {
                auto decls = parseDecls(blockBody);
                FontFaceDecl ff;
                for (const auto& d : decls) {
                    if (d.prop == "font-family") ff.family = toLower(stripQuotes(d.val));
                    else if (d.prop == "src") {
                        size_t u = toLower(d.val).find("url(");
                        if (u != std::string::npos) {
                            size_t end = d.val.find(')', u + 4);
                            if (end != std::string::npos)
                                ff.srcUrl = stripQuotes(d.val.substr(u + 4, end - (u + 4)));
                        }
                    }
                }
                if (!ff.family.empty() && !ff.srcUrl.empty()) {
                    ff.baseDir = baseDir;
                    _fontFaces.push_back(std::move(ff));
                }
            }
            continue;
        }

        size_t open = s.find('{', i);
        if (open == std::string::npos) break;
        size_t close = s.find('}', open + 1);
        if (close == std::string::npos) break;

        std::string selList = trim(s.substr(i, open - i));
        std::string body = s.substr(open + 1, close - (open + 1));
        i = close + 1;

        auto decls = parseDecls(body);
        if (selList == ":root") {
            for (const auto& d : decls) {
                if (d.prop.rfind("--", 0) == 0)
                    _vars[d.prop] = d.val;
            }
            continue;
        }

        for (const auto& singleSel : splitCommaTopLevel(selList)) {
            CssRule r;
            if (parseSelector(singleSel, r)) {
                r.decls = decls;
                _rules.push_back(std::move(r));
            }
        }
    }
}

void CssEngine::parseKeyframesBlock(const std::string& name, const std::string& body) {
    KeyframeClip clip;
    clip.name = name;
    size_t i = 0, n = body.size();
    while (i < n) {
        size_t open = body.find('{', i);
        if (open == std::string::npos) break;
        size_t close = body.find('}', open + 1);
        if (close == std::string::npos) break;
        std::string pctStr = toLower(trim(body.substr(i, open - i)));
        auto decls = parseDecls(body.substr(open + 1, close - (open + 1)));
        i = close + 1;

        for (const auto& tok : splitCommaTopLevel(pctStr)) {
            float off = -1.f;
            if (tok == "from") off = 0.f;
            else if (tok == "to") off = 1.f;
            else if (!tok.empty() && tok.back() == '%') {
                float p = 0;
                if (parseFloat(tok.substr(0, tok.size() - 1), p)) off = std::clamp(p * 0.01f, 0.f, 1.f);
            }
            if (off < 0.f) continue;

            KeyframeStop st{};
            st.offset = off;
            for (const auto& d : decls) {
                std::string vl = toLower(resolveVars(d.val));
                if (d.prop == "opacity") {
                    if (parseFloat(vl, st.opacity)) st.mask |= KF_Opacity;
                } else if (d.prop == "transform") {
                    parseTransformInto(vl, st.translateX, st.translateY, st.scaleX, st.scaleY, st.rotationDeg, nullptr, nullptr, &st.mask);
                }
            }
            if (st.mask != KF_None) clip.stops.push_back(st);
        }
    }
    std::sort(clip.stops.begin(), clip.stops.end(),
              [](const KeyframeStop& a, const KeyframeStop& b) { return a.offset < b.offset; });
    if (!clip.stops.empty())
        _keyframes[name] = std::move(clip);
}

static bool matchesPart(const CssSelectorPart& p, const Element* el) {
    if (!p.tag.empty() && p.tag != "*" && p.tag != el->tag) return false;
    if (!p.id.empty() && p.id != el->id) return false;
    for (const auto& c : p.classes)
        if (!el->hasClass(c)) return false;
    return true;
}

bool CssEngine::matchesRule(const CssRule& rule, const Element* el) {
    if (!rule.pseudo.empty()) {
        if (rule.pseudo == "active" && !el->active) return false;
        if (rule.pseudo == "hover" && !el->hovered) return false;
        if (rule.pseudo == "disabled" && !el->disabled) return false;
        if (rule.pseudo != "active" && rule.pseudo != "hover" && rule.pseudo != "disabled") return false;
    }

    int pi = static_cast<int>(rule.parts.size()) - 1;
    const Element* cur = el;
    if (pi < 0 || !cur || !matchesPart(rule.parts[pi], cur)) return false;

    while (pi > 0) {
        bool direct = rule.parts[pi].directChild;
        pi--;
        cur = cur->parent;
        if (direct) {
            if (!cur || !matchesPart(rule.parts[pi], cur)) return false;
        } else {
            while (cur && !matchesPart(rule.parts[pi], cur)) cur = cur->parent;
            if (!cur) return false;
        }
    }
    return true;
}

void CssEngine::applyDeclList(Element* el, const std::vector<CssDecl>& decls) const {
    YGNodeRef yg = el->yg;
    auto& st = el->style;
    bool hasExplicitTextAlign = false;
    bool hasAlignItems = false;
    bool hasJustify = false;
    bool isFlex = false;

    for (const auto& d : decls) {
        const std::string& prop = d.prop;
        std::string val = resolveVars(d.val);
        std::string vl = toLower(val);

        if (prop == "display") {
            if (vl == "none") { st.displayNone = true; YGNodeStyleSetDisplay(yg, YGDisplayNone); }
            else {
                st.displayNone = false;
                YGNodeStyleSetDisplay(yg, YGDisplayFlex);
                if (vl == "flex") { isFlex = true; YGNodeStyleSetFlexDirection(yg, YGFlexDirectionRow); }
                else if (vl == "block") { isFlex = false; YGNodeStyleSetFlexDirection(yg, YGFlexDirectionColumn); }
            }
        } else if (prop == "flex-direction") {
            isFlex = true;
            if (vl == "row") YGNodeStyleSetFlexDirection(yg, YGFlexDirectionRow);
            else if (vl == "row-reverse") YGNodeStyleSetFlexDirection(yg, YGFlexDirectionRowReverse);
            else if (vl == "column") YGNodeStyleSetFlexDirection(yg, YGFlexDirectionColumn);
            else if (vl == "column-reverse") YGNodeStyleSetFlexDirection(yg, YGFlexDirectionColumnReverse);
        } else if (prop == "flex-wrap") {
            if (vl == "wrap") YGNodeStyleSetFlexWrap(yg, YGWrapWrap);
            else if (vl == "wrap-reverse") YGNodeStyleSetFlexWrap(yg, YGWrapWrapReverse);
            else YGNodeStyleSetFlexWrap(yg, YGWrapNoWrap);
        } else if (prop == "flex") {
            float g = 0;
            if (vl == "none") { YGNodeStyleSetFlexGrow(yg, 0); YGNodeStyleSetFlexShrink(yg, 0); YGNodeStyleSetFlexBasisAuto(yg); }
            else if (vl == "auto") { YGNodeStyleSetFlexGrow(yg, 1); YGNodeStyleSetFlexShrink(yg, 1); YGNodeStyleSetFlexBasisAuto(yg); }
            else if (parseFloat(vl, g)) { YGNodeStyleSetFlexGrow(yg, g); YGNodeStyleSetFlexShrink(yg, 1); YGNodeStyleSetFlexBasis(yg, 0); }
        } else if (prop == "flex-grow") {
            float g = 0; if (parseFloat(vl, g)) YGNodeStyleSetFlexGrow(yg, g);
        } else if (prop == "flex-shrink") {
            float sh = 1; if (parseFloat(vl, sh)) YGNodeStyleSetFlexShrink(yg, sh);
        } else if (prop == "flex-basis") {
            Length l{};
            if (parseLength(vl, l)) {
                if (l.unit == LengthUnit::Px) YGNodeStyleSetFlexBasis(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetFlexBasisPercent(yg, l.value);
                else YGNodeStyleSetFlexBasisAuto(yg);
            }
        } else if (prop == "gap") {
            auto ps = splitSpacesTopLevel(vl);
            float g0 = 0, g1 = 0;
            if (ps.size() == 1 && parsePx(ps[0], g0)) YGNodeStyleSetGap(yg, YGGutterAll, g0);
            else if (ps.size() >= 2 && parsePx(ps[0], g0) && parsePx(ps[1], g1)) {
                YGNodeStyleSetGap(yg, YGGutterRow, g0);
                YGNodeStyleSetGap(yg, YGGutterColumn, g1);
            }
        } else if (prop == "row-gap") {
            float g = 0; if (parsePx(vl, g)) YGNodeStyleSetGap(yg, YGGutterRow, g);
        } else if (prop == "column-gap") {
            float g = 0; if (parsePx(vl, g)) YGNodeStyleSetGap(yg, YGGutterColumn, g);
        } else if (prop == "justify-content") {
            hasJustify = true;
            if (vl == "center") YGNodeStyleSetJustifyContent(yg, YGJustifyCenter);
            else if (vl == "flex-end" || vl == "end") YGNodeStyleSetJustifyContent(yg, YGJustifyFlexEnd);
            else if (vl == "space-between") YGNodeStyleSetJustifyContent(yg, YGJustifySpaceBetween);
            else if (vl == "space-around") YGNodeStyleSetJustifyContent(yg, YGJustifySpaceAround);
            else if (vl == "space-evenly") YGNodeStyleSetJustifyContent(yg, YGJustifySpaceEvenly);
            else YGNodeStyleSetJustifyContent(yg, YGJustifyFlexStart);
        } else if (prop == "align-items") {
            hasAlignItems = true;
            if (vl == "flex-start" || vl == "start") YGNodeStyleSetAlignItems(yg, YGAlignFlexStart);
            else if (vl == "center") YGNodeStyleSetAlignItems(yg, YGAlignCenter);
            else if (vl == "flex-end" || vl == "end") YGNodeStyleSetAlignItems(yg, YGAlignFlexEnd);
            else YGNodeStyleSetAlignItems(yg, YGAlignStretch);
        } else if (prop == "align-self") {
            if (vl == "flex-start" || vl == "start") YGNodeStyleSetAlignSelf(yg, YGAlignFlexStart);
            else if (vl == "center") YGNodeStyleSetAlignSelf(yg, YGAlignCenter);
            else if (vl == "flex-end" || vl == "end") YGNodeStyleSetAlignSelf(yg, YGAlignFlexEnd);
            else if (vl == "stretch") YGNodeStyleSetAlignSelf(yg, YGAlignStretch);
            else YGNodeStyleSetAlignSelf(yg, YGAlignAuto);
        } else if (prop == "align-content") {
            if (vl == "flex-start" || vl == "start") YGNodeStyleSetAlignContent(yg, YGAlignFlexStart);
            else if (vl == "center") YGNodeStyleSetAlignContent(yg, YGAlignCenter);
            else if (vl == "flex-end" || vl == "end") YGNodeStyleSetAlignContent(yg, YGAlignFlexEnd);
            else if (vl == "space-between") YGNodeStyleSetAlignContent(yg, YGAlignSpaceBetween);
            else if (vl == "space-around") YGNodeStyleSetAlignContent(yg, YGAlignSpaceAround);
            else YGNodeStyleSetAlignContent(yg, YGAlignStretch);
        } else if (prop == "box-sizing") {
            YGNodeStyleSetBoxSizing(yg, vl == "content-box" ? YGBoxSizingContentBox : YGBoxSizingBorderBox);
        } else if (prop == "width") {
            Length l{};
            if (parseLength(vl, l)) {
                if (l.unit == LengthUnit::Px) YGNodeStyleSetWidth(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetWidthPercent(yg, l.value);
                else YGNodeStyleSetWidthAuto(yg);
            }
        } else if (prop == "height") {
            Length l{};
            if (parseLength(vl, l)) {
                if (l.unit == LengthUnit::Px) YGNodeStyleSetHeight(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetHeightPercent(yg, l.value);
                else YGNodeStyleSetHeightAuto(yg);
            }
        } else if (prop == "min-width") {
            Length l{}; if (parseLength(vl, l)) {
                el->hasExplicitMinW = true;
                if (l.unit == LengthUnit::Px) YGNodeStyleSetMinWidth(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetMinWidthPercent(yg, l.value);
            }
        } else if (prop == "max-width") {
            Length l{}; if (parseLength(vl, l)) {
                if (l.unit == LengthUnit::Px) YGNodeStyleSetMaxWidth(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetMaxWidthPercent(yg, l.value);
            }
        } else if (prop == "min-height") {
            Length l{}; if (parseLength(vl, l)) {
                el->hasExplicitMinH = true;
                if (l.unit == LengthUnit::Px) YGNodeStyleSetMinHeight(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetMinHeightPercent(yg, l.value);
            }
        } else if (prop == "max-height") {
            Length l{}; if (parseLength(vl, l)) {
                if (l.unit == LengthUnit::Px) YGNodeStyleSetMaxHeight(yg, l.value);
                else if (l.unit == LengthUnit::Percent) YGNodeStyleSetMaxHeightPercent(yg, l.value);
            }
        } else if (prop == "padding") {
            Length e[4]; parseEdge4(vl, e);
            setYgEdge(yg, YGEdgeTop, e[0], false);
            setYgEdge(yg, YGEdgeRight, e[1], false);
            setYgEdge(yg, YGEdgeBottom, e[2], false);
            setYgEdge(yg, YGEdgeLeft, e[3], false);
        } else if (prop == "padding-left") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeLeft, l, false); }
        else if (prop == "padding-top") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeTop, l, false); }
        else if (prop == "padding-right") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeRight, l, false); }
        else if (prop == "padding-bottom") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeBottom, l, false); }
        else if (prop == "margin") {
            Length e[4]; parseEdge4(vl, e);
            setYgEdge(yg, YGEdgeTop, e[0], true);
            setYgEdge(yg, YGEdgeRight, e[1], true);
            setYgEdge(yg, YGEdgeBottom, e[2], true);
            setYgEdge(yg, YGEdgeLeft, e[3], true);
        } else if (prop == "margin-left") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeLeft, l, true); }
        else if (prop == "margin-top") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeTop, l, true); }
        else if (prop == "margin-right") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeRight, l, true); }
        else if (prop == "margin-bottom") { Length l{}; if (parseLength(vl, l)) setYgEdge(yg, YGEdgeBottom, l, true); }
        else if (prop == "position") {
            YGNodeStyleSetPositionType(yg, vl == "absolute" ? YGPositionTypeAbsolute : YGPositionTypeRelative);
        } else if (prop == "left") { Length l{}; if (parseLength(vl, l)) setYgPos(yg, YGEdgeLeft, l); }
        else if (prop == "top") { Length l{}; if (parseLength(vl, l)) setYgPos(yg, YGEdgeTop, l); }
        else if (prop == "right") { Length l{}; if (parseLength(vl, l)) setYgPos(yg, YGEdgeRight, l); }
        else if (prop == "bottom") { Length l{}; if (parseLength(vl, l)) setYgPos(yg, YGEdgeBottom, l); }
        else if (prop == "overflow" || prop == "overflow-x" || prop == "overflow-y") {
            OverflowMode m = OverflowMode::Visible;
            if (vl == "hidden") m = OverflowMode::Hidden;
            else if (vl == "scroll") m = OverflowMode::Scroll;
            else if (vl == "auto") m = OverflowMode::Auto;

            if (prop == "overflow") { st.overflow = st.overflowX = st.overflowY = m; }
            else if (prop == "overflow-x") { st.overflowX = m; }
            else { st.overflowY = m; }

            if (st.canScrollX() || st.canScrollY()) {
                st.overflow = OverflowMode::Scroll;
                YGNodeStyleSetOverflow(yg, YGOverflowScroll);
            } else if (st.overflowX == OverflowMode::Hidden || st.overflowY == OverflowMode::Hidden) {
                st.overflow = OverflowMode::Hidden;
                YGNodeStyleSetOverflow(yg, YGOverflowHidden);
            } else {
                st.overflow = OverflowMode::Visible;
                YGNodeStyleSetOverflow(yg, YGOverflowVisible);
            }
        } else if (prop == "background" || prop == "background-color") {
            parseFill(val, st.background);
        } else if (prop == "border") {
            auto ps = splitSpacesTopLevel(val);
            for (const auto& p : ps) {
                float bw = 0; Color bc{};
                if (parseColor(p, bc)) st.borderColor = bc;
                else if (parsePx(p, bw)) {
                    st.borderWidth = bw;
                    st.borderWidths[0] = st.borderWidths[1] = st.borderWidths[2] = st.borderWidths[3] = bw;
                    YGNodeStyleSetBorder(yg, YGEdgeAll, bw);
                }
            }
        } else if (prop == "border-top" || prop == "border-right" || prop == "border-bottom" || prop == "border-left") {
            int side = (prop == "border-top") ? 0 : (prop == "border-right") ? 1 : (prop == "border-bottom") ? 2 : 3;
            YGEdge edge = (side == 0) ? YGEdgeTop : (side == 1) ? YGEdgeRight : (side == 2) ? YGEdgeBottom : YGEdgeLeft;
            auto ps = splitSpacesTopLevel(val);
            for (const auto& p : ps) {
                float bw = 0; Color bc{};
                if (parseColor(p, bc)) st.borderColor = bc;
                else if (parsePx(p, bw)) {
                    st.borderWidths[side] = bw;
                    st.borderWidth = std::max(st.borderWidth, bw);
                    YGNodeStyleSetBorder(yg, edge, bw);
                }
            }
        } else if (prop == "border-radius") {
            auto ps = splitSpacesTopLevel(vl);
            float r[4] = {0, 0, 0, 0};
            int n = 0;
            for (const auto& p : ps) if (n < 4 && parsePx(p, r[n])) n++;
            if (n == 1) st.radius[0] = st.radius[1] = st.radius[2] = st.radius[3] = r[0];
            else if (n == 2) { st.radius[0] = st.radius[2] = r[0]; st.radius[1] = st.radius[3] = r[1]; }
            else if (n >= 4) { for (int k = 0; k < 4; k++) st.radius[k] = r[k]; }
        } else if (prop == "box-shadow") {
            auto layers = splitCommaTopLevel(val);
            for (const auto& layer : layers) {
                auto ps = splitSpacesTopLevel(layer);
                bool isInset = false;
                float nums[3] = {0, 0, 0}; int ni = 0;
                Color sc = Color::transparent();
                for (const auto& p : ps) {
                    if (toLower(p) == "inset") { isInset = true; continue; }
                    Color c{};
                    if (parseColor(p, c)) sc = c;
                    else if (ni < 3 && parsePx(p, nums[ni])) ni++;
                }
                if (isInset) {
                    st.innerShadowColor = sc;
                    st.innerShadowOffsetX = nums[0];
                    st.innerShadowOffsetY = nums[1];
                    st.innerShadowBlur = nums[2];
                } else {
                    st.shadowColor = sc;
                    st.shadowOffsetX = nums[0];
                    st.shadowOffsetY = nums[1];
                    st.shadowBlur = nums[2];
                }
            }
        } else if (prop == "opacity") {
            float op = 1.f; if (parseFloat(vl, op)) st.opacity = std::clamp(op, 0.f, 1.f);
        } else if (prop == "color") {
            parseColor(val, st.color);
        } else if (prop == "font-size") {
            float fs = 16.f; if (parsePx(vl, fs)) st.fontSize = fs;
        } else if (prop == "font-family") {
            size_t comma = val.find(',');
            std::string first = (comma != std::string::npos) ? val.substr(0, comma) : val;
            st.fontFamily = toLower(stripQuotes(first));
        } else if (prop == "text-shadow") {
            if (vl == "none") {
                st.textShadowColor = Color::transparent();
                st.textShadowOffsetX = st.textShadowOffsetY = st.textShadowBlur = 0.f;
            } else {
                auto ps = splitSpacesTopLevel(val);
                float nums[3] = {0, 0, 0}; int ni = 0;
                for (const auto& p : ps) {
                    Color sc{};
                    if (parseColor(p, sc)) st.textShadowColor = sc;
                    else if (ni < 3 && parsePx(p, nums[ni])) ni++;
                }
                st.textShadowOffsetX = nums[0];
                st.textShadowOffsetY = nums[1];
                st.textShadowBlur = nums[2];
            }
        } else if (prop == "-webkit-text-stroke" || prop == "text-stroke") {
            if (vl == "0" || vl == "0px") {
                st.textStrokeWidth = 0.f;
                st.textStrokeColor = Color::transparent();
            } else {
                auto ps = splitSpacesTopLevel(val);
                for (const auto& p : ps) {
                    Color sc{};
                    float sw = 0.f;
                    if (parseColor(p, sc)) st.textStrokeColor = sc;
                    else if (parsePx(p, sw)) st.textStrokeWidth = std::max(0.f, sw);
                }
            }
        } else if (prop == "-webkit-text-stroke-width" || prop == "text-stroke-width") {
            float sw = 0.f; if (parsePx(vl, sw)) st.textStrokeWidth = std::max(0.f, sw);
        } else if (prop == "-webkit-text-stroke-color" || prop == "text-stroke-color") {
            parseColor(val, st.textStrokeColor);
        } else if (prop == "-webkit-background-clip" || prop == "background-clip") {
            st.backgroundClipText = (vl == "text");
        } else if (prop == "transition") {
            auto ps = splitSpacesTopLevel(vl);
            if (ps.empty() || ps[0] == "none") {
                st.transitionSec = 0.f;
            } else {
                for (const auto& p : ps) {
                    float sec = 0; TimingFunc tf{};
                    if (parseTimeSec(p, sec)) st.transitionSec = sec;
                    else if (parseTimingFunc(p, tf)) st.transitionTiming = tf;
                }
            }
        } else if (prop == "animation") {
            auto ps = splitSpacesTopLevel(val);
            if (ps.empty() || toLower(ps[0]) == "none") {
                st.animation = {};
            } else {
                st.animation = {};
                st.animation.name = ps[0];
                bool seenDur = false;
                for (size_t k = 1; k < ps.size(); k++) {
                    std::string tl = toLower(ps[k]);
                    float sec = 0; TimingFunc tf{}; AnimFillMode fm{};
                    if (tl == "infinite") st.animation.loop = true;
                    else if (tl == "alternate") st.animation.alternate = true;
                    else if (parseFillMode(tl, fm)) st.animation.fillMode = fm;
                    else if (parseTimeSec(tl, sec)) {
                        if (!seenDur) { st.animation.durationSec = sec; seenDur = true; }
                        else st.animation.delaySec = sec;
                    } else if (parseTimingFunc(tl, tf)) st.animation.timing = tf;
                }
            }
        } else if (prop == "animation-delay") {
            float sec = 0; if (parseTimeSec(vl, sec)) st.animation.delaySec = sec;
        } else if (prop == "animation-fill-mode") {
            AnimFillMode fm{}; if (parseFillMode(vl, fm)) st.animation.fillMode = fm;
        } else if (prop == "text-align") {
            hasExplicitTextAlign = true;
            if (vl == "center") st.textAlign = TextAlign::Center;
            else if (vl == "right") st.textAlign = TextAlign::Right;
            else st.textAlign = TextAlign::Left;
        } else if (prop == "white-space") {
            st.textWrap = (vl != "nowrap");
        } else if (prop == "z-index") {
            st.zIndex = std::atoi(vl.c_str());
        } else if (prop == "pointer-events") {
            st.pointerEventsNone = (vl == "none");
        } else if (prop == "background-size") {
            if (vl == "contain") st.imageFit = ImageFit::Contain;
            else if (vl == "cover") st.imageFit = ImageFit::Cover;
            else st.imageFit = ImageFit::Stretch;
        } else if (prop == "mix-blend-mode") {
            if (vl == "additive" || vl == "lighter" || vl == "screen") st.blendMode = 1;
            else if (vl == "premultiplied") st.blendMode = 2;
            else st.blendMode = 0;
        } else if (prop == "filter") {
            if (vl == "none") {
                st.fxName.clear();
                st.fxParams[0] = st.fxParams[1] = st.fxParams[2] = st.fxParams[3] = 0.f;
            } else {
                size_t open = vl.find('(');
                size_t close = vl.rfind(')');
                if (open != std::string::npos && close != std::string::npos && close > open) {
                    st.fxName = trim(vl.substr(0, open));
                    auto ps = splitCommaTopLevel(vl.substr(open + 1, close - open - 1));
                    st.fxParams[0] = st.fxParams[1] = st.fxParams[2] = st.fxParams[3] = 0.f;
                    for (size_t k = 0; k < ps.size() && k < 4; k++)
                        parseFloat(ps[k], st.fxParams[k]);
                } else {
                    st.fxName = trim(vl);
                    st.fxParams[0] = 1.f;
                }
            }
        } else if (prop == "transform") {
            parseTransformInto(vl, st.translateX, st.translateY, st.scaleX, st.scaleY, st.rotationDeg, &st.rotationXDeg, &st.rotationYDeg, nullptr);
        }
    }

    // W3C Flexbox anonim metin hizalamasi: dogrudan metin iceren flex kutusunda align-items / justify-content metni de hizalar.
    if (isFlex || hasAlignItems || hasJustify) {
        auto dir = YGNodeStyleGetFlexDirection(yg);
        bool row = (dir == YGFlexDirectionRow || dir == YGFlexDirectionRowReverse);
        auto mapAlignV = [](YGAlign a) {
            if (a == YGAlignCenter) return VAlign::Center;
            if (a == YGAlignFlexEnd) return VAlign::Bottom;
            return VAlign::Top;
        };
        auto mapAlignH = [](YGAlign a) {
            if (a == YGAlignCenter) return TextAlign::Center;
            if (a == YGAlignFlexEnd) return TextAlign::Right;
            return TextAlign::Left;
        };
        auto mapJustifyV = [](YGJustify j) {
            if (j == YGJustifyCenter || j == YGJustifySpaceAround || j == YGJustifySpaceEvenly) return VAlign::Center;
            if (j == YGJustifyFlexEnd) return VAlign::Bottom;
            return VAlign::Top;
        };
        auto mapJustifyH = [](YGJustify j) {
            if (j == YGJustifyCenter || j == YGJustifySpaceAround || j == YGJustifySpaceEvenly) return TextAlign::Center;
            if (j == YGJustifyFlexEnd) return TextAlign::Right;
            return TextAlign::Left;
        };
        if (row) {
            if (hasAlignItems) st.textAlignV = mapAlignV(YGNodeStyleGetAlignItems(yg));
            if (hasJustify && !hasExplicitTextAlign) st.textAlign = mapJustifyH(YGNodeStyleGetJustifyContent(yg));
        } else {
            if (hasJustify) st.textAlignV = mapJustifyV(YGNodeStyleGetJustifyContent(yg));
            if (hasAlignItems && !hasExplicitTextAlign) st.textAlign = mapAlignH(YGNodeStyleGetAlignItems(yg));
        }
    }
}

void CssEngine::applyElement(Element* el) const {
    if (!el || el->isTextNode() || !el->yg) return;
    el->styleDirty = false;
    // Varsayilanlari temizle; standart CSS metin ozelliklerini parent'tan miras al
    el->style = ComputedStyle{};
    if (el->parent && !el->parent->isTextNode()) {
        el->style.fontFamily = el->parent->style.fontFamily;
        el->style.fontSize = el->parent->style.fontSize;
        el->style.color = el->parent->style.color;
        el->style.textShadowColor = el->parent->style.textShadowColor;
        el->style.textShadowOffsetX = el->parent->style.textShadowOffsetX;
        el->style.textShadowOffsetY = el->parent->style.textShadowOffsetY;
        el->style.textShadowBlur = el->parent->style.textShadowBlur;
        el->style.textStrokeWidth = el->parent->style.textStrokeWidth;
        el->style.textStrokeColor = el->parent->style.textStrokeColor;
        el->style.pointerEventsNone = el->parent->style.pointerEventsNone;
    }
    el->hasExplicitMinW = false;
    el->hasExplicitMinH = false;
    if (el->tag == "button") {
        el->style.textAlign = TextAlign::Center;
        el->style.textAlignV = VAlign::Center;
    } else if (el->tag == "input") {
        el->style.textAlignV = VAlign::Center;
        el->style.textWrap = false;
    }

    // 1) Normal kurallar (cascade sirasinda)
    for (const auto& r : _rules) {
        if (!r.pseudo.empty()) continue;
        if (matchesRule(r, el))
            applyDeclList(el, r.decls);
    }
    // 2) Inline style="..."
    if (!el->inlineStyle.empty()) {
        applyDeclList(el, parseDecls(el->inlineStyle));
    }
    // 3) Pseudo-state kurallari (:hover, :active, :disabled)
    for (const auto& r : _rules) {
        if (r.pseudo.empty()) continue;
        if (matchesRule(r, el))
            applyDeclList(el, r.decls);
    }
    el->markTransformDirty();
}

void CssEngine::applyTree(Element* root) const {
    if (!root) return;
    auto applyRec = [&](auto&& self, Element* e) -> void {
        applyElement(e);
        for (auto& ch : e->children)
            self(self, ch.get());
    };
    applyRec(applyRec, root);
    root->applyAutoMinSizes();
}

bool CssEngine::applyDirtyTree(Element* root, bool* outNeedsAnim) const {
    if (!root) return false;
    bool needsAnim = false;
    auto rec = [&](auto&& self, Element* e) -> bool {
        if (!e || e->isTextNode()) return false;
        bool dirtyHere = e->styleDirty;
        if (dirtyHere) {
            applyElement(e);
            if (e->style.animation.active() || e->style.transitionSec > 0.f ||
                e->anim.trDuration > 0.f || !e->anim.activeAnimName.empty())
                needsAnim = true;
        }
        bool childDirty = false;
        for (auto& ch : e->children)
            if (self(self, ch.get())) childDirty = true;
        // W3C §4.5: cocugu eklenen/silinen/degisen ata flex ogelerinin min-width: auto tabanini tazele (O(derinlik)).
        if (dirtyHere || childDirty)
            e->applyAutoMinSizeSelf();
        return dirtyHere || childDirty;
    };
    bool any = rec(rec, root);
    if (outNeedsAnim) *outNeedsAnim = needsAnim;
    return any;
}

} // namespace dc
