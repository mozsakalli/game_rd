@echo off
REM ===========================================================================
REM build.cmd - Digiplay Windows native DLL derleyici (digiplay_native.dll)
REM ===========================================================================
setlocal enabledelayedexpansion

set "HERE=%~dp0"
set "OUTDIR=%HERE%build"
set "OUT=%OUTDIR%\digiplay_native.dll"

set "CLANG=clang"
where clang >nul 2>nul
if errorlevel 1 (
    if exist "C:\Program Files\LLVM\bin\clang.exe" (
        set "CLANG=C:\Program Files\LLVM\bin\clang.exe"
    ) else if exist "C:\Program Files (x86)\LLVM\bin\clang.exe" (
        set "CLANG=C:\Program Files (x86)\LLVM\bin\clang.exe"
    ) else (
        echo [HATA] clang bulunamadi. LLVM kurun veya PATH'e ekleyin.
        exit /b 1
    )
)

if not exist "%OUTDIR%" mkdir "%OUTDIR%"

set "SOURCES="
set "SOURCES=%SOURCES% %HERE%sokol_shim.c"
set "SOURCES=%SOURCES% %HERE%de_fs.c"
set "SOURCES=%SOURCES% %HERE%de_async.c"
set "SOURCES=%SOURCES% %HERE%de_plugin.c"
set "SOURCES=%SOURCES% %HERE%de_net.c"
set "SOURCES=%SOURCES% %HERE%audio_shim.c"
set "SOURCES=%SOURCES% %HERE%de_image_write.c"
set "SOURCES=%SOURCES% %HERE%de_svg_compile.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\context.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\init.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\input.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\monitor.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\platform.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\vulkan.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\window.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_init.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_joystick.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_module.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_monitor.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_time.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_thread.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\win32_window.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\wgl_context.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\egl_context.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\osmesa_context.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\null_init.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\null_joystick.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\null_monitor.c"
set "SOURCES=%SOURCES% %HERE%glfw-master\src\null_window.c"

set "DEFINES=-DSOKOL_GLCORE -D_GLFW_WIN32 -D_GLFW_BUILD_DLL -DDE_BUILD_DLL -DSOKOL_IMPL"
set "INCLUDES=-I%HERE%"
set "LIBS=-lopengl32 -lgdi32 -luser32 -lkernel32 -lshell32 -lole32 -loleaut32 -lmfplat -lmfuuid -lwinhttp"

echo [digiplay/native] clang: %CLANG%
echo [digiplay/native] cikti: %OUT%

set "CXXOBJ=%OUTDIR%\obj_msdf"
if not exist "%CXXOBJ%" mkdir "%CXXOBJ%"
set "CXXOBJS="
for %%f in ("%HERE%msdf_shim.cpp" "%HERE%msdfgen\core\*.cpp") do (
    "%CLANG%" -O2 -w -std=c++17 -c -DMSDFGEN_PUBLIC= %INCLUDES% "%%~f" -o "%CXXOBJ%\%%~nf.o"
    if errorlevel 1 (
        echo [HATA] C++ derlemesi basarisiz: %%~nxf
        exit /b 1
    )
    set "CXXOBJS=!CXXOBJS! "%CXXOBJ%\%%~nf.o""
)

"%CLANG%" -O1 -w -shared %DEFINES% %INCLUDES% %SOURCES% %CXXOBJS% ^
    -Wl,-export-all-symbols %LIBS% -o "%OUT%"

if errorlevel 1 (
    echo [HATA] DLL derlemesi basarisiz.
    exit /b 1
)

echo [digiplay/native] OK -^> %OUT%
endlocal
