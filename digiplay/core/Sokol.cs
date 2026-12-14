using System;
using System.Runtime.InteropServices;

namespace Digiplay;

// sokol_gfx uzerine INCE, DUZ-ARGUMANLI binding yuzeyi.
//
// Tasarim ilkesi: sokol'un buyuk '*_desc' struct'larini C# tarafinda birebir
// AYNALAMIYORUZ (hataya cok acik). Bunun yerine her metod duz skaler/pointer
// argumanlar alir; C shim (sokol_shim.c) bunlari sokol desc'ine cevirip TEK bir
// sokol cagrisi yapar. Batch/sort/state mantigi C# renderer'da; shim'de mantik yok.
//
// Handle'lar: sokol handle'lari { uint32_t id } yapisindadir. FFI'da struct-return
// ABI inceliklerinden kacinmak icin burada ham 'uint' id olarak tasinir; shim
// uint <-> sg_* donusumunu yapar. 0 = gecersiz/hicbir kaynak.
//
// BINDING: standart [DllImport] + EntryPoint kullaniyoruz.
//   - Gercek .NET host (editor/tool): platform native lib'inden (Lib) EntryPoint'i
//     dinamik yukler. Her platform icin bu lib (sokol_shim + sokol_gfx) derilir.
//   - langtest AOT: kutuphane adi YOK SAYILIR; sadece EntryPoint C sembol adi olarak
//     emit edilip sokol_shim.c ile statik linklenir. Mangling devreye girmez.
public static unsafe class Sokol
{
    // Gercek .NET host'ta yuklenecek platform native kutuphanesi (AOT'ta yok sayilir).
    const string Lib = "digiplay_native";

    // --- Per-frame cizim (SICAK YOL) ---

    // Verilen pipeline'i aktif eder (sg_apply_pipeline).
    [DllImport(Lib, EntryPoint = "de_sokol_apply_pipeline")]
    extern public static void ApplyPipeline(uint pip);

    // Cizim kaynaklarini baglar (sg_apply_bindings). sokol'da instance verisi 2. VERTEX
    // buffer slotudur (PER_INSTANCE), ayri bir "instance buffer" dizisi yoktur. Doku bir
    // VIEW olarak baglanir (sokol'un yeni view modeli). instanceOffset = AppendBuffer'in
    // dondurdugu bayt ofseti + item ofseti.
    [DllImport(Lib, EntryPoint = "de_sokol_apply_bindings")]
    extern public static void ApplyBindings(
        uint vertexBuffer,
        uint instanceBuffer, int instanceOffset,
        uint indexBuffer,
        uint textureView, uint sampler);

    // Uniform blogunu yukler (sg_apply_uniforms). data 'byteSize' uzunlugunda ham veri.
    [DllImport(Lib, EntryPoint = "de_sokol_apply_uniforms")]
    extern public static void ApplyUniforms(int slot, void* data, int byteSize);

    // Cizim cagrisi (sg_draw): index tamponundaki 'baseElement'ten 'numElements' index,
    // 'numInstances' ornek.
    [DllImport(Lib, EntryPoint = "de_sokol_draw")]
    extern public static void Draw(int baseElement, int numElements, int numInstances);

    // Stream tampona veri ekler (sg_append_buffer); dondurdugu bayt ofseti
    // ApplyBindings ofseti olarak kullanilir. Frame basi otomatik sifirlanir.
    [DllImport(Lib, EntryPoint = "de_sokol_append_buffer")]
    extern public static int AppendBuffer(uint buffer, void* data, int byteSize);

    // CommandBuffer akisini native decoder'da yurutur (frame'de bir kez, pass'ler
    // dahil tum komutlar akista). Akis formati RenderCmd enum ile birebir.
    [DllImport(Lib, EntryPoint = "de_sokol_render_execute")]
    extern public static void RenderExecute(byte* stream, int length);

    // Frame debugger replay'i: ilk maxDraws draw calisir (-1=hepsi); swapchain
    // pass'leri overrideColorView!=0 ise o RT attachment'larina yonlendirilir.
    [DllImport(Lib, EntryPoint = "de_sokol_render_execute_dbg")]
    extern public static void RenderExecuteDbg(byte* stream, int length, int maxDraws,
        uint overrideColorView, uint overrideDepthView);

    // --- Async asset IO (worker thread native'de; managed tek thread kalir). Sonuc de_async -> NativeAsync. ---

    [DllImport(Lib, EntryPoint = "de_asset_load")]
    extern public static int AssetLoad([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    // Pak icinden aralik: [offset, offset+length) worker'da okunur; rawLength!=length
    // ise aralik zlib'li, once inflate sonra decode.
    [DllImport(Lib, EntryPoint = "de_asset_load_range")]
    extern public static int AssetLoadRange([MarshalAs(UnmanagedType.LPUTF8Str)] string path, long offset, long length, long rawLength);

    // --- Raster glyph (UI text; fontstash modeli) ---

    [DllImport(Lib, EntryPoint = "de_font_glyph")]
    extern public static int FontGlyph(byte* ttf, float pixelHeight, int codepoint,
        byte* buffer, int bufferSize, float* metrics);

    [DllImport(Lib, EntryPoint = "de_font_vmetrics")]
    extern public static int FontVMetrics(byte* ttf, float pixelHeight, float* out3);

    // --- Viewport / scissor ---

    [DllImport(Lib, EntryPoint = "de_sokol_apply_viewport")]
    extern public static void ApplyViewport(int x, int y, int width, int height, bool originTopLeft);

    [DllImport(Lib, EntryPoint = "de_sokol_apply_scissor_rect")]
    extern public static void ApplyScissorRect(int x, int y, int width, int height, bool originTopLeft);

    // --- Frame / pass ---

    // Swapchain pass'i baslatir; tum alanlar C#'tan. clear* bayraklari 0/1, renk/derinlik
    // degerleri 0..1. framebuffer=0 => GL varsayilan ekran, !=0 => offscreen fbo.
    [DllImport(Lib, EntryPoint = "de_sokol_begin_pass")]
    extern public static void BeginPass(
        bool clearColor, float clearR, float clearG, float clearB, float clearA,
        bool clearDepth, float depthValue,
        int width, int height, int sampleCount, uint framebuffer);

    [DllImport(Lib, EntryPoint = "de_sokol_end_pass")]
    extern public static void EndPass();

    // Offscreen pass: hedef attachment view'lar (MakeView color/depth). depthView=0 => derinliksiz.
    [DllImport(Lib, EntryPoint = "de_sokol_begin_pass_offscreen")]
    extern public static void BeginPassOffscreen(
        bool clearColor, float clearR, float clearG, float clearB, float clearA,
        bool clearDepth, float depthValue,
        uint colorView, uint depthView);

    // SDF font atlasi baker'i (stb_truetype; parametreler shim'de sabit).
    // glyphOut: 224*9 float, kernOut: 224*224 short, metricsOut: 5 float.
    [DllImport(Lib, EntryPoint = "de_font_bake")]
    extern public static int FontBake(
        byte* ttf, byte* atlas, int atlasSize,
        float* glyphOut, short* kernOut, float* metricsOut);

    // --- Glyph-bazli SDF baker (FontImporter; codepoint listesi + SDF boyu serbest) ---
    // P/Invoke'ta handle void* (C ile ayni genislik; wasm32'de IntPtr=i64 imza uyusmazligi olurdu); yuzey IntPtr.

    [DllImport(Lib, EntryPoint = "de_sdf_font_open")]
    extern static void* de_sdf_font_open(byte* ttf, int length);
    public static IntPtr SdfFontOpen(byte* ttf, int length) => (IntPtr)de_sdf_font_open(ttf, length);

    [DllImport(Lib, EntryPoint = "de_sdf_font_close")]
    extern static void de_sdf_font_close(void* handle);
    public static void SdfFontClose(IntPtr handle) => de_sdf_font_close((void*)handle);

    // out5 = ascent, descent, lineHeight (SDF px), kernScale, sdfSize.
    [DllImport(Lib, EntryPoint = "de_sdf_font_metrics")]
    extern static int de_sdf_font_metrics(void* handle, float sdfSize, float* out5);
    public static int SdfFontMetrics(IntPtr handle, float sdfSize, float* out5) => de_sdf_font_metrics((void*)handle, sdfSize, out5);

    // out5 = advance, xoff, yoff, w, h; buffer'a w*h SDF bayti (satir 0 ustte).
    [DllImport(Lib, EntryPoint = "de_sdf_font_glyph")]
    extern static int de_sdf_font_glyph(void* handle, int codepoint, float sdfSize, byte* buffer, int bufferSize, float* out5);
    public static int SdfFontGlyph(IntPtr handle, int codepoint, float sdfSize, byte* buffer, int bufferSize, float* out5)
        => de_sdf_font_glyph((void*)handle, codepoint, sdfSize, buffer, bufferSize, out5);

    // codepoints[count] icin count*count int16 kerning (font-unit).
    [DllImport(Lib, EntryPoint = "de_sdf_font_kern_table")]
    extern static int de_sdf_font_kern_table(void* handle, int* codepoints, int count, short* outTable);
    public static int SdfFontKernTable(IntPtr handle, int* codepoints, int count, short* outTable) => de_sdf_font_kern_table((void*)handle, codepoints, count, outTable);

#if !DE_AOT // msdfgen/image_encode/svg_compile yalniz build/dev native'inde; AOT player kaynak listesinde yok
    [DllImport(Lib, EntryPoint = "de_msdf_font_open")]
    extern static void* de_msdf_font_open(byte* ttf, int length);
    public static IntPtr MsdfFontOpen(byte* ttf, int length) => (IntPtr)de_msdf_font_open(ttf, length);

    [DllImport(Lib, EntryPoint = "de_msdf_font_close")]
    extern static void de_msdf_font_close(void* handle);
    public static void MsdfFontClose(IntPtr handle) => de_msdf_font_close((void*)handle);

    [DllImport(Lib, EntryPoint = "de_msdf_font_has_glyph")]
    extern static int de_msdf_font_has_glyph(void* handle, int codepoint);
    public static bool MsdfFontHasGlyph(IntPtr handle, int codepoint) => de_msdf_font_has_glyph((void*)handle, codepoint) != 0;

    // MTSDF glyph: out5 = advance, xoff, yoff, w, h (de_sdf_font_glyph ile ayni kutu);
    // buffer'a w*h*4 RGBA bayti (rgb msdf, a sdf; satir 0 ustte). pixelDistScale ve pad
    // stbtt ile ayni anlam; angleThreshold kose esigi (radyan, 3.0 onerilir).
    [DllImport(Lib, EntryPoint = "de_msdf_font_glyph")]
    extern static int de_msdf_font_glyph(void* handle, int codepoint, float sdfSize, int pad, float pixelDistScale,
        double angleThreshold, byte* buffer, int bufferSize, float* out5);
    public static int MsdfFontGlyph(IntPtr handle, int codepoint, float sdfSize, int pad, float pixelDistScale,
        double angleThreshold, byte* buffer, int bufferSize, float* out5)
        => de_msdf_font_glyph((void*)handle, codepoint, sdfSize, pad, pixelDistScale, angleThreshold, buffer, bufferSize, out5);

    // SVG metni -> MTSDF ozel glyph (FontImporter customGlyphs; msdf_shim.cpp + nanosvg). viewBox yuksekligi*scale
    // = 1 em (sdfSize px), baseline viewBox alt kenari, off* em; advanceEm < 0 = SVG genisligi.
    // Donus 1 ok, 2 gorunur fill yok (bosluk), 0 hata. out5 = advance, xoff, yoff, w, h.
    [DllImport(Lib, EntryPoint = "de_msdf_svg_glyph")]
    extern static int de_msdf_svg_glyph(byte* svg, int svgLen, float sdfSize, float scale, float advanceEm,
        float offXEm, float offYEm, int pad, float pixelDistScale, double angleThreshold, byte* buffer, int bufferSize, float* out5);
    public static int MsdfSvgGlyph(byte* svg, int svgLen, float sdfSize, float scale, float advanceEm,
        float offXEm, float offYEm, int pad, float pixelDistScale, double angleThreshold, byte* buffer, int bufferSize, float* out5)
        => de_msdf_svg_glyph(svg, svgLen, sdfSize, scale, advanceEm, offXEm, offYEm, pad, pixelDistScale, angleThreshold, buffer, bufferSize, out5);

    // Piksel encoder (de_image_write.c, editor-only): kind 0 = PNG, 1 = JPG. flip: dosyaya satirlar ters
    // yazilir (yukleme flip'iyle bellek duzeni birebir doner). Donus yonetilen kopya; hata = null.
    [DllImport(Lib, EntryPoint = "de_image_encode")]
    extern static byte* de_image_encode(byte* pixels, int w, int h, int comp, int kind, int quality, int flip, int* outLen);
    [DllImport(Lib, EntryPoint = "de_image_free")]
    extern static void de_image_free(void* p);

    public static byte[] ImageEncode(ReadOnlySpan<byte> pixels, int w, int h, int comp, bool jpg, int quality, bool flip)
    {
        int len;
        byte* p;
        fixed (byte* px = pixels)
            p = de_image_encode(px, w, h, comp, jpg ? 1 : 0, quality, flip ? 1 : 0, &len);
        if (p == null)
            return null;
        var r = new byte[len];
        new ReadOnlySpan<byte>(p, len).CopyTo(r);
        de_image_free(p);
        return r;
    }

    // SVG -> DVEC derleyici (de_svg_compile.c, editor-only). scale: dogal px'e carpan; maxSize: kenar ust siniri
    // (0 = 4096). Donus yonetilen kopya + hedef w/h; hata = null. Runtime bu blob'u PNG gibi decode eder (de_vector.h).
    [DllImport(Lib, EntryPoint = "de_svg_compile")]
    extern static byte* de_svg_compile(byte* svg, int svgLen, float scale, int maxSize, int* outLen, int* outW, int* outH);
    [DllImport(Lib, EntryPoint = "de_svg_free")]
    extern static void de_svg_free(void* p);

    public static byte[] SvgCompile(ReadOnlySpan<byte> svgUtf8, float scale, int maxSize, out int w, out int h)
    {
        int len, ow, oh;
        byte* p;
        fixed (byte* s = svgUtf8)
            p = de_svg_compile(s, svgUtf8.Length, scale, maxSize, &len, &ow, &oh);
        w = ow; h = oh;
        if (p == null)
            return null;
        var r = new byte[len];
        new ReadOnlySpan<byte>(p, len).CopyTo(r);
        de_svg_free(p);
        return r;
    }
#endif

    [DllImport(Lib, EntryPoint = "de_sokol_commit")]
    extern public static void Commit();

    // --- Stream tampon olusturma (per-frame degil; init'te bir kez) ---

    // Bos, dinamik (STREAM) tampon; her frame append edilir. isIndex=true index tamponu.
    [DllImport(Lib, EntryPoint = "de_sokol_make_stream_buffer")]
    extern public static uint MakeStreamBuffer(int byteSize, bool isIndex);

    [DllImport(Lib, EntryPoint = "de_sokol_destroy_buffer")]
    extern static void de_destroy_buffer(uint buffer);
    public static void DestroyBuffer(uint buffer)
    {
        if (buffer == 0) return;
        LiveBuffers--;
        de_destroy_buffer(buffer);
    }

    // --- Kurulum / durum ---

    // GL context AKTIF olduktan sonra cagrilir; sokol GL fonksiyonlarini kendi yukler.
    [DllImport(Lib, EntryPoint = "de_sokol_setup")]
    extern static void de_setup();
    public static void Setup()
    {
        de_setup();
        ReadPoolSizes();
    }

    // macOS/iOS (Metal): ana pencereye CAMetalLayer takar + MTLDevice kurar.
    // Setup'tan ONCE, GLFW penceresi (GLFW_NO_API) olusturulduktan SONRA cagrilir.
    // Yalniz Metal native lib'inde export edilir; sadece macOS/iOS'ta cagirin.
    [DllImport(Lib, EntryPoint = "de_metal_init_window")]
    extern public static void MetalInitWindow(IntPtr glfwWindow);

    // Ikincil (tear-off/floating) pencereye CAMetalLayer takar; handle (>0) doner,
    // basarisizsa -1. Yalniz Metal native lib'inde export edilir.
    [DllImport(Lib, EntryPoint = "de_metal_create_window")]
    extern public static int MetalCreateWindow(IntPtr glfwWindow);

    // Ikincil pencere kapatilirken slot'u serbest birakir.
    [DllImport(Lib, EntryPoint = "de_metal_destroy_window")]
    extern public static void MetalDestroyWindow(int handle);

    [DllImport(Lib, EntryPoint = "de_sokol_shutdown")]
    extern public static void Shutdown();

    [DllImport(Lib, EntryPoint = "de_sokol_is_valid")]
    extern public static bool IsValid();

    [DllImport(Lib, EntryPoint = "de_sokol_reset_state_cache")]
    extern public static void ResetStateCache();

    // sg_backend enum degeri.
    [DllImport(Lib, EntryPoint = "de_sokol_query_backend")]
    extern public static int QueryBackend();

    // Hata ayiklama grubu (name null-sonlu UTF8).
    [DllImport(Lib, EntryPoint = "de_sokol_push_debug_group")]
    extern public static void PushDebugGroup(byte* name);

    [DllImport(Lib, EntryPoint = "de_sokol_pop_debug_group")]
    extern public static void PopDebugGroup();

    // --- Viewport / scissor (float) + ek cizim ---

    [DllImport(Lib, EntryPoint = "de_sokol_apply_viewportf")]
    extern public static void ApplyViewportf(float x, float y, float width, float height, bool originTopLeft);

    [DllImport(Lib, EntryPoint = "de_sokol_apply_scissor_rectf")]
    extern public static void ApplyScissorRectf(float x, float y, float width, float height, bool originTopLeft);

    [DllImport(Lib, EntryPoint = "de_sokol_draw_ex")]
    extern public static void DrawEx(int baseElement, int numElements, int numInstances, int baseVertex, int baseInstance);

    [DllImport(Lib, EntryPoint = "de_sokol_dispatch")]
    extern public static void Dispatch(int numGroupsX, int numGroupsY, int numGroupsZ);

    // --- Kaynak olustur / guncelle / yok et ---
    // Ham extern'ler ozel; public sarmalayicilar canli sayaci tutar, havuz tukenmesini (id == 0) YAKALAR
    // (sokol assert/bozuk cizim yerine: kaynak atlanir + tek seferlik hata) ve havuz dolmaya yaklasinca
    // toplama planlar. Cagiran kod imza degismeden ayni adlari kullanir.

    public static int LiveImages, LiveViews, LiveBuffers;
    public static int ImagePool = 128, ViewPool = 256, BufferPool = 128; // Setup'ta shim'den okunur
    public static Action<string> LogError; // host baglar (editor: Console; player: stdout)
    static int _failLogFrame = -1000;
    static uint _seenErrCount;

    static void Fail(string what, int live, int pool)
    {
        if (Time.frameCount - _failLogFrame < 120)
            return; // seli engelle
        _failLogFrame = Time.frameCount;
        string detail = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(LastError());
        LogError?.Invoke($"[gpu] {what} olusturulamadi (canli {live}/{pool}) — kaynak atlandi. {detail}");
    }

    // Host frame basinda cagirir: sokol ERROR sayaci degistiyse son mesaji loglar (validation/havuz hatalari sessiz kalmaz).
    public static void PollErrors()
    {
        uint n = ErrorCount();
        if (n == _seenErrCount)
            return;
        uint delta = n - _seenErrCount;
        _seenErrCount = n;
        string detail = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(LastError());
        string prev = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)de_sokol_prev_error());
        if (!string.IsNullOrEmpty(prev) && prev != detail)
            detail = prev + " | " + detail; // validation: madde mesaji + genel "VALIDATION_FAILED"
        LogError?.Invoke($"[gpu] sokol hata ({delta} yeni, toplam {n}): {detail}");
    }

    [DllImport(Lib, EntryPoint = "de_sokol_prev_error")]
    extern static unsafe byte* de_sokol_prev_error();

    internal static void ReadPoolSizes()
    {
        int i = 0, v = 0, b = 0;
        de_sokol_pool_sizes(&i, &v, &b);
        if (i > 0) ImagePool = i;
        if (v > 0) ViewPool = v;
        if (b > 0) BufferPool = b;
    }

    [DllImport(Lib, EntryPoint = "de_sokol_pool_sizes")]
    extern static void de_sokol_pool_sizes(int* images, int* views, int* buffers);
    [DllImport(Lib, EntryPoint = "de_sokol_error_count")]
    extern static uint ErrorCount();

    // bufferType: 0=vertex,1=index. dynamism: 0=immutable(data), 1=dynamic, 2=stream.
    [DllImport(Lib, EntryPoint = "de_sokol_make_buffer")]
    extern static uint de_make_buffer(void* data, int size, int bufferType, int dynamism);
    public static uint MakeBuffer(void* data, int size, int bufferType, int dynamism)
    {
        uint id = de_make_buffer(data, size, bufferType, dynamism);
        if (id == 0) { Fail("buffer", LiveBuffers, BufferPool); return 0; }
        LiveBuffers++;
        return id;
    }

    [DllImport(Lib, EntryPoint = "de_sokol_update_buffer")]
    extern public static void UpdateBuffer(uint buffer, void* data, int size);

    [DllImport(Lib, EntryPoint = "de_sokol_query_buffer_overflow")]
    extern public static bool QueryBufferOverflow(uint buffer);

    // usage: 0=immutable(data), 1=dynamic, 2=color_attachment, 3=depth_stencil_attachment.
    [DllImport(Lib, EntryPoint = "de_sokol_make_image")]
    extern static uint de_make_image(
        int width, int height, int pixelFormat, int numMipmaps, int sampleCount,
        int usage, void* data, int dataSize);
    public static uint MakeImage(
        int width, int height, int pixelFormat, int numMipmaps, int sampleCount,
        int usage, void* data, int dataSize)
    {
        if (LiveImages >= ImagePool * 3 / 4)
            Resources.ScheduleCollect(1); // butce: kullanilmayan geri-yuklenebilir dokular sonraki frame basinda birakilir
        uint id = de_make_image(width, height, pixelFormat, numMipmaps, sampleCount, usage, data, dataSize);
        if (id == 0) { Fail("image", LiveImages, ImagePool); return 0; }
        LiveImages++;
        return id;
    }

    // Immutable RGBA8 + tam mip zinciri (data ardisik seviyeler; bkz. shim).
    [DllImport(Lib, EntryPoint = "de_sokol_make_image_mips")]
    extern static uint de_make_image_mips(int width, int height, int numMipmaps, void* data, int dataSize);
    public static uint MakeImageMips(int width, int height, int numMipmaps, void* data, int dataSize)
    {
        if (LiveImages >= ImagePool * 3 / 4)
            Resources.ScheduleCollect(1);
        uint id = de_make_image_mips(width, height, numMipmaps, data, dataSize);
        if (id == 0) { Fail("image", LiveImages, ImagePool); return 0; }
        LiveImages++;
        return id;
    }

    [DllImport(Lib, EntryPoint = "de_sokol_update_image")]
    extern static void de_update_image(uint image, void* data, int size);
    public static void UpdateImage(uint image, void* data, int size)
    {
        if (image != 0)
            de_update_image(image, data, size);
    }

    [DllImport(Lib, EntryPoint = "de_sokol_make_sampler")]
    extern public static uint MakeSampler(
        int minFilter, int magFilter, int mipmapFilter,
        int wrapU, int wrapV, int wrapW, int compare);

    // viewType: 0=texture, 1=color_attachment, 2=depth_stencil_attachment.
    [DllImport(Lib, EntryPoint = "de_sokol_make_view")]
    extern static uint de_make_view(uint imageId, int viewType);
    public static uint MakeView(uint imageId, int viewType)
    {
        if (imageId == 0)
            return 0; // image olusmadi: view denemesi assert'e duser
        uint id = de_make_view(imageId, viewType);
        if (id == 0) { Fail("view", LiveViews, ViewPool); return 0; }
        LiveViews++;
        return id;
    }

    [DllImport(Lib, EntryPoint = "de_sokol_destroy_image")]
    extern static void de_destroy_image(uint id);
    public static void DestroyImage(uint id)
    {
        if (id == 0) return;
        LiveImages--;
        de_destroy_image(id);
    }
    [DllImport(Lib, EntryPoint = "de_sokol_destroy_sampler")]
    extern public static void DestroySampler(uint id);
    [DllImport(Lib, EntryPoint = "de_sokol_destroy_shader")]
    extern public static void DestroyShader(uint id);

    // 1 = VALID; enum degeri bilerek sizdirilmiyor (sokol surumleri arasinda kayar).
    [DllImport(Lib, EntryPoint = "de_sokol_shader_valid")]
    extern public static int ShaderValid(uint id);

    // C'de const char*; IntPtr degil pointer (wasm32'de IntPtr=i64 imza uyusmazligi). Managed yuzey IntPtr kalir.
    [DllImport(Lib, EntryPoint = "de_sokol_last_error")]
    extern static unsafe byte* de_sokol_last_error();
    public static unsafe IntPtr LastError() => (IntPtr)de_sokol_last_error();
    [DllImport(Lib, EntryPoint = "de_sokol_destroy_pipeline")]
    extern public static void DestroyPipeline(uint id);
    [DllImport(Lib, EntryPoint = "de_sokol_destroy_view")]
    extern static void de_destroy_view(uint id);
    public static void DestroyView(uint id)
    {
        if (id == 0) return;
        LiveViews--;
        de_destroy_view(id);
    }

    // --- Shader builder (artimli; string'ler null-sonlu UTF8 byte*) ---

    [DllImport(Lib, EntryPoint = "de_sokol_shader_begin")]
    extern public static void ShaderBegin();
    [DllImport(Lib, EntryPoint = "de_sokol_shader_vertex_source")]
    extern public static void ShaderVertexSource(byte* src);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_fragment_source")]
    extern public static void ShaderFragmentSource(byte* src);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_vertex_entry")]
    extern public static void ShaderVertexEntry(byte* entry);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_fragment_entry")]
    extern public static void ShaderFragmentEntry(byte* entry);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_attr")]
    extern public static void ShaderAttr(int index, byte* glslName, int baseType);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_uniform_block")]
    extern public static void ShaderUniformBlock(int slot, int stage, int size, int layout);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_uniform")]
    extern public static void ShaderUniform(int blockSlot, int index, int type, byte* glslName);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_texture_view")]
    extern public static void ShaderTextureView(int slot, int stage, int imageType, int sampleType);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_sampler")]
    extern public static void ShaderSampler(int slot, int stage, int samplerType);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_texture_sampler_pair")]
    extern public static void ShaderTextureSamplerPair(int slot, int stage, int viewSlot, int samplerSlot, byte* glslName);
    [DllImport(Lib, EntryPoint = "de_sokol_shader_end")]
    extern public static uint ShaderEnd();

    // --- Pipeline builder (artimli) ---

    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_begin")]
    extern public static void PipelineBegin();
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_shader")]
    extern public static void PipelineShader(uint shader);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_index_type")]
    extern public static void PipelineIndexType(int indexType);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_primitive_type")]
    extern public static void PipelinePrimitiveType(int primitiveType);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_cull_mode")]
    extern public static void PipelineCullMode(int cullMode);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_face_winding")]
    extern public static void PipelineFaceWinding(int faceWinding);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_depth")]
    extern public static void PipelineDepth(int compare, bool writeEnabled);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_color_count")]
    extern public static void PipelineColorCount(int count);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_buffer")]
    extern public static void PipelineBuffer(int bufferIndex, int stride, int stepFunc);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_attr")]
    extern public static void PipelineAttr(int attrIndex, int bufferIndex, int offset, int format);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_color_blend")]
    extern public static void PipelineColorBlend(
        int colorIndex, bool enabled,
        int srcRgb, int dstRgb, int opRgb, int srcAlpha, int dstAlpha, int opAlpha);
    [DllImport(Lib, EntryPoint = "de_sokol_pipeline_end")]
    extern public static uint PipelineEnd();
}
