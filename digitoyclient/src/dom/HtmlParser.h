#pragma once

#include <memory>
#include <string>
#include <vector>

#include "dom/Node.h"

namespace dc {

struct ScriptTag {
    std::string src;
    std::string inlineCode;
    bool isModule = false;
};

struct ParsedDocument {
    std::unique_ptr<Element> root; // <body> veya sentetik kok div
    std::vector<std::string> stylesheetHrefs;
    std::vector<std::string> inlineStyles;
    std::vector<ScriptTag> scripts;
    std::string title;
    float designWidth = 0.f;  // <meta name="design-size" content="1280x720" />
    float designHeight = 0.f;
};

// Standart HTML5 parser: tam belge (<!DOCTYPE><html><head><body>) ve hafif fragment destekler.
// <style> ve <script> bloklarini raw text olarak korur.
class HtmlParser {
public:
    static ParsedDocument parse(const std::string& html);
};

} // namespace dc
