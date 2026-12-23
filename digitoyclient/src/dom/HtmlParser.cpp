#include "dom/HtmlParser.h"

#include <algorithm>
#include <cctype>
#include <cstdlib>

namespace dc {

namespace {

std::string toLower(std::string s) {
    for (char& c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

std::string trim(const std::string& s) {
    size_t a = 0, b = s.size();
    while (a < b && std::isspace(static_cast<unsigned char>(s[a]))) a++;
    while (b > a && std::isspace(static_cast<unsigned char>(s[b - 1]))) b--;
    return s.substr(a, b - a);
}

std::string decodeEntities(const std::string& s) {
    if (s.find('&') == std::string::npos) return s;
    std::string out;
    out.reserve(s.size());
    for (size_t i = 0; i < s.size(); ) {
        if (s[i] == '&') {
            if (s.compare(i, 5, "&amp;") == 0) { out.push_back('&'); i += 5; continue; }
            if (s.compare(i, 4, "&lt;") == 0) { out.push_back('<'); i += 4; continue; }
            if (s.compare(i, 4, "&gt;") == 0) { out.push_back('>'); i += 4; continue; }
            if (s.compare(i, 6, "&quot;") == 0) { out.push_back('"'); i += 6; continue; }
            if (s.compare(i, 6, "&nbsp;") == 0) { out.push_back(' '); i += 6; continue; }
        }
        out.push_back(s[i++]);
    }
    return out;
}

bool isVoidTag(const std::string& t) {
    return t == "img" || t == "br" || t == "hr" || t == "link" || t == "meta" || t == "input";
}

size_t findCloseTagCaseInsensitive(const std::string& s, size_t from, const std::string& closePattern) {
    const size_t plen = closePattern.size();
    if (s.size() < plen) return std::string::npos;
    for (size_t i = from; i + plen <= s.size(); i++) {
        bool match = true;
        for (size_t j = 0; j < plen; j++) {
            if (std::tolower(static_cast<unsigned char>(s[i + j])) != closePattern[j]) {
                match = false;
                break;
            }
        }
        if (match) return i;
    }
    return std::string::npos;
}

} // namespace

ParsedDocument HtmlParser::parse(const std::string& html) {
    ParsedDocument doc;
    doc.root = std::make_unique<Element>("body");

    std::vector<Element*> stack;
    stack.push_back(doc.root.get());

    const size_t n = html.size();
    size_t i = 0;
    bool insideHead = false;

    while (i < n) {
        size_t lt = html.find('<', i);
        if (lt == std::string::npos) {
            std::string txt = trim(decodeEntities(html.substr(i)));
            if (!txt.empty() && !insideHead) {
                auto* cur = stack.back();
                if (!cur->textContent.empty()) cur->textContent.push_back(' ');
                cur->textContent += txt;
            }
            break;
        }
        if (lt > i && !insideHead) {
            std::string txt = trim(decodeEntities(html.substr(i, lt - i)));
            if (!txt.empty()) {
                auto* cur = stack.back();
                if (!cur->textContent.empty()) cur->textContent.push_back(' ');
                cur->textContent += txt;
            }
        }

        // Yorum <!-- ... -->
        if (lt + 3 < n && html[lt + 1] == '!' && html[lt + 2] == '-' && html[lt + 3] == '-') {
            size_t end = html.find("-->", lt + 4);
            if (end == std::string::npos) break;
            i = end + 3;
            continue;
        }
        // <!DOCTYPE ...>
        if (lt + 1 < n && html[lt + 1] == '!') {
            size_t gt = html.find('>', lt + 2);
            if (gt == std::string::npos) break;
            i = gt + 1;
            continue;
        }

        // Kapanis </tag>
        if (lt + 1 < n && html[lt + 1] == '/') {
            size_t gt = html.find('>', lt + 2);
            if (gt == std::string::npos) break;
            std::string closeTag = toLower(trim(html.substr(lt + 2, gt - (lt + 2))));
            i = gt + 1;
            if (closeTag == "head") { insideHead = false; continue; }
            if (closeTag == "html" || closeTag == "body") continue;
            if (stack.size() > 1) {
                if (stack.back()->tag == closeTag) {
                    stack.pop_back();
                } else {
                    while (stack.size() > 1 && stack.back()->tag != closeTag)
                        stack.pop_back();
                    if (stack.size() > 1 && stack.back()->tag == closeTag)
                        stack.pop_back();
                }
            }
            continue;
        }

        // Acilis <tag ...>
        size_t p = lt + 1;
        while (p < n && std::isspace(static_cast<unsigned char>(html[p]))) p++;
        size_t tagStart = p;
        while (p < n && !std::isspace(static_cast<unsigned char>(html[p])) && html[p] != '>' && html[p] != '/') p++;
        std::string tag = toLower(html.substr(tagStart, p - tagStart));
        if (tag.empty()) { i = lt + 1; continue; }

        auto el = std::make_unique<Element>(tag);
        bool selfClose = false;
        while (p < n) {
            while (p < n && std::isspace(static_cast<unsigned char>(html[p]))) p++;
            if (p >= n) break;
            if (html[p] == '/') {
                selfClose = true;
                p++;
                if (p < n && html[p] == '>') p++;
                break;
            }
            if (html[p] == '>') { p++; break; }

            size_t aStart = p;
            while (p < n && !std::isspace(static_cast<unsigned char>(html[p])) && html[p] != '=' && html[p] != '>' && html[p] != '/') p++;
            std::string aName = html.substr(aStart, p - aStart);
            while (p < n && std::isspace(static_cast<unsigned char>(html[p]))) p++;
            std::string aVal = "true";
            if (p < n && html[p] == '=') {
                p++;
                while (p < n && std::isspace(static_cast<unsigned char>(html[p]))) p++;
                if (p < n && (html[p] == '"' || html[p] == '\'')) {
                    char q = html[p++];
                    size_t vStart = p;
                    while (p < n && html[p] != q) p++;
                    aVal = decodeEntities(html.substr(vStart, p - vStart));
                    if (p < n && html[p] == q) p++;
                } else {
                    size_t vStart = p;
                    while (p < n && !std::isspace(static_cast<unsigned char>(html[p])) && html[p] != '>' && html[p] != '/') p++;
                    aVal = decodeEntities(html.substr(vStart, p - vStart));
                }
            }
            if (!aName.empty())
                el->setAttr(aName, aVal);
        }

        if (tag == "html" || tag == "body") {
            if (tag == "body") {
                for (const auto& kv : el->attrs) doc.root->setAttr(kv.first, kv.second);
            }
            i = p;
            continue;
        }
        if (tag == "head") { insideHead = true; i = p; continue; }
        if (tag == "meta") {
            if (toLower(el->getAttr("name")) == "design-size") {
                std::string c = toLower(trim(el->getAttr("content")));
                size_t xp = c.find('x');
                if (xp != std::string::npos) {
                    float dw = std::strtof(c.substr(0, xp).c_str(), nullptr);
                    float dh = std::strtof(c.substr(xp + 1).c_str(), nullptr);
                    if (dw > 0.f && dh > 0.f) {
                        doc.designWidth = dw;
                        doc.designHeight = dh;
                    }
                }
            }
            i = p;
            continue;
        }
        if (tag == "title") {
            size_t close = findCloseTagCaseInsensitive(html, p, "</title");
            if (close != std::string::npos) {
                doc.title = trim(decodeEntities(html.substr(p, close - p)));
                size_t gt = html.find('>', close + 7);
                i = gt != std::string::npos ? gt + 1 : n;
            } else { i = n; }
            continue;
        }
        if (tag == "link") {
            std::string rel = toLower(el->getAttr("rel"));
            std::string href = el->getAttr("href");
            bool webOnly = (toLower(trim(el->getAttr("data-target"))) == "web");
            if (!webOnly && !href.empty() && (rel == "stylesheet" || rel.empty()))
                doc.stylesheetHrefs.push_back(href);
            i = p;
            continue;
        }
        if (tag == "style") {
            size_t close = findCloseTagCaseInsensitive(html, p, "</style");
            if (close != std::string::npos) {
                doc.inlineStyles.push_back(html.substr(p, close - p));
                size_t gt = html.find('>', close + 7);
                i = gt != std::string::npos ? gt + 1 : n;
            } else {
                doc.inlineStyles.push_back(html.substr(p));
                i = n;
            }
            continue;
        }
        if (tag == "script") {
            std::string src = el->getAttr("src");
            bool isMod = (toLower(trim(el->getAttr("type"))) == "module");
            bool webOnly = (toLower(trim(el->getAttr("data-target"))) == "web");
            size_t close = findCloseTagCaseInsensitive(html, p, "</script");
            std::string body;
            if (close != std::string::npos) {
                body = html.substr(p, close - p);
                size_t gt = html.find('>', close + 8);
                i = gt != std::string::npos ? gt + 1 : n;
            } else {
                i = n;
            }
            if (!webOnly) {
                if (!src.empty()) doc.scripts.push_back({src, {}, isMod});
                else if (!trim(body).empty()) doc.scripts.push_back({{}, body, isMod});
            }
            continue;
        }

        if (!insideHead) {
            Element* raw = stack.back()->appendChild(std::move(el));
            if (!selfClose && !isVoidTag(tag))
                stack.push_back(raw);
        }
        i = p;
    }

    return doc;
}

} // namespace dc
