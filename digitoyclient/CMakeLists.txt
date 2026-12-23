cmake_minimum_required(VERSION 3.22.1)
project(digitoyclient LANGUAGES C CXX)

set(DC_ROOT "${CMAKE_CURRENT_SOURCE_DIR}")

# 1) QuickJS-ng (C11)
add_library(dc_quickjs STATIC
    "${DC_ROOT}/third_party/quickjs/quickjs.c"
    "${DC_ROOT}/third_party/quickjs/dtoa.c"
    "${DC_ROOT}/third_party/quickjs/libregexp.c"
    "${DC_ROOT}/third_party/quickjs/libunicode.c"
)
set_target_properties(dc_quickjs PROPERTIES C_STANDARD 11)
target_compile_definitions(dc_quickjs PRIVATE _GNU_SOURCE)
target_compile_options(dc_quickjs PRIVATE -O2 -w)

# 2) Facebook C++ Yoga (C++20)
file(GLOB_RECURSE DC_YOGA_SRCS "${DC_ROOT}/third_party/yoga/*.cpp")
add_library(dc_yoga STATIC ${DC_YOGA_SRCS})
set_target_properties(dc_yoga PROPERTIES CXX_STANDARD 20 CXX_STANDARD_REQUIRED ON)
target_include_directories(dc_yoga PUBLIC "${DC_ROOT}/third_party")
target_compile_options(dc_yoga PRIVATE -O2 -w)

# 3) msdfgen core (C++17)
file(GLOB DC_MSDF_SRCS "${DC_ROOT}/third_party/msdfgen/core/*.cpp")
add_library(dc_msdfgen STATIC ${DC_MSDF_SRCS})
set_target_properties(dc_msdfgen PROPERTIES CXX_STANDARD 17 CXX_STANDARD_REQUIRED ON)
target_include_directories(dc_msdfgen PUBLIC
    "${DC_ROOT}/third_party/msdfgen"
    "${DC_ROOT}/third_party/msdfgen/core"
)
target_compile_definitions(dc_msdfgen PUBLIC MSDFGEN_PUBLIC=)
target_compile_options(dc_msdfgen PRIVATE -O2 -w)

# 4) Platform katmani (de_async, de_net, de_fs, de_music)
add_library(dc_platform STATIC
    "${DC_ROOT}/src/platform/de_async.c"
    "${DC_ROOT}/src/platform/de_net.c"
    "${DC_ROOT}/src/platform/de_fs.c"
    "${DC_ROOT}/src/platform/de_music.c"
)
set_target_properties(dc_platform PROPERTIES C_STANDARD 11)
target_include_directories(dc_platform PUBLIC
    "${DC_ROOT}/src"
    "${DC_ROOT}/src/platform"
    "${DC_ROOT}/third_party/stb"
)
target_compile_options(dc_platform PRIVATE -O2 -w)

# 5) DigitoyClient uygulama kutuphanesi (Android NativeActivity -> libdigitoyclient.so)
set(DC_APP_SRCS
    "${DC_ROOT}/src/render/SokolImpl.cpp"
    "${DC_ROOT}/src/main.cpp"
    "${DC_ROOT}/src/platform/de_device_key.cpp"
    "${DC_ROOT}/src/pak/PakArchive.cpp"
    "${DC_ROOT}/src/pak/PakBuilder.cpp"
    "${DC_ROOT}/src/js/JsRuntime.cpp"
    "${DC_ROOT}/src/js/NetBindings.cpp"
    "${DC_ROOT}/src/js/AudioBindings.cpp"
    "${DC_ROOT}/src/js/DomBindings.cpp"
    "${DC_ROOT}/src/dom/Node.cpp"
    "${DC_ROOT}/src/dom/HtmlParser.cpp"
    "${DC_ROOT}/src/dom/CssEngine.cpp"
    "${DC_ROOT}/src/style/AnimEngine.cpp"
    "${DC_ROOT}/src/render/UiPieces.cpp"
    "${DC_ROOT}/src/render/Shader.cpp"
    "${DC_ROOT}/src/render/MtsdfFont.cpp"
    "${DC_ROOT}/src/render/TextureCache.cpp"
    "${DC_ROOT}/src/render/ModelRenderer.cpp"
    "${DC_ROOT}/src/render/Renderer.cpp"
)

if(ANDROID)
    add_library(digitoyclient SHARED ${DC_APP_SRCS})
    target_compile_definitions(digitoyclient PRIVATE SOKOL_GLES3)
    target_link_libraries(digitoyclient PRIVATE
        dc_quickjs dc_yoga dc_msdfgen dc_platform
        GLESv3 android log m dl
    )
    # Android 15+ 16 KB page alignment
    target_link_options(digitoyclient PRIVATE
        -Wl,-z,max-page-size=16384
    )
else()
    add_executable(digitoyclient ${DC_APP_SRCS})
    target_compile_definitions(digitoyclient PRIVATE SOKOL_NO_ENTRY)
    target_link_libraries(digitoyclient PRIVATE dc_quickjs dc_yoga dc_msdfgen dc_platform)
endif()

set_target_properties(digitoyclient PROPERTIES CXX_STANDARD 20 CXX_STANDARD_REQUIRED ON)
target_include_directories(digitoyclient PRIVATE
    "${DC_ROOT}/src"
    "${DC_ROOT}/src/platform"
    "${DC_ROOT}/third_party"
    "${DC_ROOT}/third_party/sokol"
    "${DC_ROOT}/third_party/stb"
    "${DC_ROOT}/third_party/cgltf"
    "${DC_ROOT}/third_party/quickjs"
    "${DC_ROOT}/third_party/msdfgen"
    "${DC_ROOT}/third_party/msdfgen/core"
)
target_compile_options(digitoyclient PRIVATE -O2)
