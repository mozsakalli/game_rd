@echo off
REM ===========================================================================
REM build.cmd - DigitoyClient Windows native binary derleyici (bagimsiz, 0 harici ref)
REM Sokol + QuickJS-ng + Facebook C++ Yoga + msdfgen -> build\digitoyclient.exe
REM ===========================================================================
setlocal enabledelayedexpansion

set "HERE=%~dp0"
set "OUTDIR=%HERE%build"
set "OBJ=%OUTDIR%\obj"
set "OUT=%OUTDIR%\digitoyclient.exe"

set "CLANG=C:\Program Files\LLVM\bin\clang.exe"
set "CLANGXX=C:\Program Files\LLVM\bin\clang++.exe"
if not exist "%CLANG%" (
    set "CLANG=clang"
    set "CLANGXX=clang++"
)

if not exist "%OBJ%\qjs" mkdir "%OBJ%\qjs"
if not exist "%OBJ%\yoga" mkdir "%OBJ%\yoga"
if not exist "%OBJ%\msdf" mkdir "%OBJ%\msdf"
if not exist "%OBJ%\platform" mkdir "%OBJ%\platform"
if not exist "%OBJ%\app" mkdir "%OBJ%\app"

set "INCS=-I%HERE%src -I%HERE%src\platform -I%HERE%third_party -I%HERE%third_party\sokol -I%HERE%third_party\stb -I%HERE%third_party\cgltf -I%HERE%third_party\quickjs -I%HERE%third_party\msdfgen -I%HERE%third_party\msdfgen\core"

REM 1) QuickJS-ng (C11, bir kez derlenir — obj varsa atlanir)
set "OBJS="
for %%f in (quickjs.c dtoa.c libregexp.c libunicode.c) do (
    set "O=%OBJ%\qjs\%%~nf.o"
    if not exist "!O!" (
        echo [qjs] %%f
        "%CLANG%" -O2 -w -std=c11 -D_GNU_SOURCE -c "%HERE%third_party\quickjs\%%f" -o "!O!"
        if errorlevel 1 exit /b 1
    )
    set "OBJS=!OBJS! "!O!""
)

REM 2) Facebook C++ Yoga (C++20, bir kez derlenir)
for /r "%HERE%third_party\yoga" %%f in (*.cpp) do (
    set "REL=%%~nf"
    set "O=%OBJ%\yoga\%%~nf.o"
    if not exist "!O!" (
        echo [yoga] %%~nxf
        "%CLANGXX%" -O2 -w -std=c++20 -c -I"%HERE%third_party" "%%~f" -o "!O!"
        if errorlevel 1 exit /b 1
    )
    set "OBJS=!OBJS! "!O!""
)

REM 3) msdfgen core (C++17, bir kez derlenir)
for %%f in ("%HERE%third_party\msdfgen\core\*.cpp") do (
    set "O=%OBJ%\msdf\%%~nf.o"
    if not exist "!O!" (
        echo [msdf] %%~nxf
        "%CLANGXX%" -O2 -w -std=c++17 -DMSDFGEN_PUBLIC= -c -I"%HERE%third_party\msdfgen" "%%~f" -o "!O!"
        if errorlevel 1 exit /b 1
    )
    set "OBJS=!OBJS! "!O!""
)

REM 3b) Cross-platform native katmani (de_async, de_net, de_fs, de_music)
for %%f in (de_async.c de_net.c de_fs.c de_music.c) do (
    set "O=%OBJ%\platform\%%~nf.o"
    if not exist "!O!" (
        echo [platform] %%f
        "%CLANG%" -O2 -w -std=c11 -c %INCS% "%HERE%src\platform\%%f" -o "!O!"
        if errorlevel 1 exit /b 1
    )
    set "OBJS=!OBJS! "!O!""
)

REM 4) DigitoyClient uygulama kaynaklari
for %%f in ("%HERE%src\render\SokolImpl.cpp" "%HERE%src\main.cpp" "%HERE%src\platform\de_device_key.cpp" "%HERE%src\pak\PakArchive.cpp" "%HERE%src\pak\PakBuilder.cpp" "%HERE%src\js\JsRuntime.cpp" "%HERE%src\js\NetBindings.cpp" "%HERE%src\js\AudioBindings.cpp" "%HERE%src\js\DomBindings.cpp" "%HERE%src\dom\Node.cpp" "%HERE%src\dom\HtmlParser.cpp" "%HERE%src\dom\CssEngine.cpp" "%HERE%src\style\AnimEngine.cpp" "%HERE%src\render\UiPieces.cpp" "%HERE%src\render\Shader.cpp" "%HERE%src\render\MtsdfFont.cpp" "%HERE%src\render\TextureCache.cpp" "%HERE%src\render\ModelRenderer.cpp" "%HERE%src\render\Renderer.cpp") do (
    set "O=%OBJ%\app\%%~nf.o"
    echo [app] %%~nxf
    "%CLANGXX%" -O1 -std=c++20 -DSOKOL_NO_ENTRY -DMSDFGEN_PUBLIC= -c %INCS% "%%~f" -o "!O!"
    if errorlevel 1 exit /b 1
    set "OBJS=!OBJS! "!O!""
)

echo [link] %OUT%
"%CLANGXX%" %OBJS% -lopengl32 -lgdi32 -luser32 -lkernel32 -lshell32 -lole32 -loleaut32 -lwinhttp -lmfplat -lmfuuid -o "%OUT%"
if errorlevel 1 exit /b 1

echo [build] OK -^> %OUT%
endlocal
