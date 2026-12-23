#include "de_music.h"

#include <stdatomic.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define DE_MUSIC_MAX 16

#if defined(_WIN32)
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objidl.h>
#include <mfapi.h>
#include <mfmediaengine.h>
#include <mferror.h>

#if defined(__MINGW32__)
HRESULT WINAPI MFCreateMFByteStreamOnStream(IStream *pStream, IMFByteStream **ppByteStream);
#endif

typedef struct {
    IStreamVtbl *lpVtbl;
    LONG ref;
    HANDLE file;
    LONGLONG base, len, pos;
    CRITICAL_SECTION lock;
} de_range_stream_t;

static HRESULT STDMETHODCALLTYPE rs_QueryInterface(IStream *This, REFIID riid, void **ppv) {
    if (IsEqualIID(riid, &IID_IUnknown) || IsEqualIID(riid, &IID_ISequentialStream) || IsEqualIID(riid, &IID_IStream)) {
        *ppv = This;
        IStream_AddRef(This);
        return S_OK;
    }
    *ppv = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE rs_AddRef(IStream *This) { return (ULONG)InterlockedIncrement(&((de_range_stream_t *)This)->ref); }
static ULONG STDMETHODCALLTYPE rs_Release(IStream *This) {
    de_range_stream_t *s = (de_range_stream_t *)This;
    LONG r = InterlockedDecrement(&s->ref);
    if (r == 0) {
        if (s->file != INVALID_HANDLE_VALUE) CloseHandle(s->file);
        DeleteCriticalSection(&s->lock);
        free(s);
    }
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE rs_Read(IStream *This, void *pv, ULONG cb, ULONG *pcbRead) {
    de_range_stream_t *s = (de_range_stream_t *)This;
    EnterCriticalSection(&s->lock);
    LONGLONG remain = s->len - s->pos;
    if (remain < 0) remain = 0;
    ULONG want = (ULONG)(cb < (ULONGLONG)remain ? cb : (ULONG)remain);
    DWORD got = 0;
    if (want > 0) {
        LARGE_INTEGER li;
        li.QuadPart = s->base + s->pos;
        if (SetFilePointerEx(s->file, li, NULL, FILE_BEGIN))
            ReadFile(s->file, pv, want, &got, NULL);
        s->pos += got;
    }
    LeaveCriticalSection(&s->lock);
    if (pcbRead) *pcbRead = got;
    return got == cb ? S_OK : S_FALSE;
}
static HRESULT STDMETHODCALLTYPE rs_Write(IStream *This, const void *pv, ULONG cb, ULONG *pcbWritten) {
    (void)This; (void)pv; (void)cb; if (pcbWritten) *pcbWritten = 0;
    return STG_E_ACCESSDENIED;
}
static HRESULT STDMETHODCALLTYPE rs_Seek(IStream *This, LARGE_INTEGER dlibMove, DWORD dwOrigin, ULARGE_INTEGER *plibNewPosition) {
    de_range_stream_t *s = (de_range_stream_t *)This;
    EnterCriticalSection(&s->lock);
    LONGLONG np = dwOrigin == STREAM_SEEK_SET ? dlibMove.QuadPart
                : dwOrigin == STREAM_SEEK_CUR ? s->pos + dlibMove.QuadPart
                                              : s->len + dlibMove.QuadPart;
    if (np < 0) np = 0;
    if (np > s->len) np = s->len;
    s->pos = np;
    LeaveCriticalSection(&s->lock);
    if (plibNewPosition) plibNewPosition->QuadPart = (ULONGLONG)np;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE rs_SetSize(IStream *This, ULARGE_INTEGER n) { (void)This; (void)n; return E_NOTIMPL; }
static HRESULT STDMETHODCALLTYPE rs_CopyTo(IStream *This, IStream *d, ULARGE_INTEGER cb, ULARGE_INTEGER *r, ULARGE_INTEGER *w) {
    (void)This; (void)d; (void)cb; (void)r; (void)w; return E_NOTIMPL;
}
static HRESULT STDMETHODCALLTYPE rs_Commit(IStream *This, DWORD f) { (void)This; (void)f; return S_OK; }
static HRESULT STDMETHODCALLTYPE rs_Revert(IStream *This) { (void)This; return S_OK; }
static HRESULT STDMETHODCALLTYPE rs_LockRegion(IStream *This, ULARGE_INTEGER o, ULARGE_INTEGER c, DWORD t) { (void)This; (void)o; (void)c; (void)t; return E_NOTIMPL; }
static HRESULT STDMETHODCALLTYPE rs_UnlockRegion(IStream *This, ULARGE_INTEGER o, ULARGE_INTEGER c, DWORD t) { (void)This; (void)o; (void)c; (void)t; return E_NOTIMPL; }
static HRESULT STDMETHODCALLTYPE rs_Stat(IStream *This, STATSTG *st, DWORD flag) {
    (void)flag;
    de_range_stream_t *s = (de_range_stream_t *)This;
    memset(st, 0, sizeof(*st));
    st->type = STGTY_STREAM;
    st->cbSize.QuadPart = (ULONGLONG)s->len;
    st->grfMode = STGM_READ;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE rs_Clone(IStream *This, IStream **pp) { (void)This; *pp = NULL; return E_NOTIMPL; }

static IStreamVtbl de_range_stream_vtbl = {
    rs_QueryInterface, rs_AddRef, rs_Release, rs_Read, rs_Write, rs_Seek, rs_SetSize,
    rs_CopyTo, rs_Commit, rs_Revert, rs_LockRegion, rs_UnlockRegion, rs_Stat, rs_Clone,
};

static IStream *de_range_stream_open(const char *path, LONGLONG offset, LONGLONG length) {
    int wn = MultiByteToWideChar(CP_UTF8, 0, path, -1, NULL, 0);
    if (wn <= 0) return NULL;
    WCHAR *wpath = (WCHAR *)malloc((size_t)wn * sizeof(WCHAR));
    MultiByteToWideChar(CP_UTF8, 0, path, -1, wpath, wn);
    HANDLE h = CreateFileW(wpath, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    free(wpath);
    if (h == INVALID_HANDLE_VALUE) return NULL;
    LARGE_INTEGER sz;
    if (!GetFileSizeEx(h, &sz)) { CloseHandle(h); return NULL; }
    if (length <= 0 || offset + length > sz.QuadPart)
        length = sz.QuadPart - offset;
    if (offset < 0 || length <= 0) { CloseHandle(h); return NULL; }
    de_range_stream_t *s = (de_range_stream_t *)calloc(1, sizeof(*s));
    s->lpVtbl = &de_range_stream_vtbl;
    s->ref = 1;
    s->file = h;
    s->base = offset;
    s->len = length;
    InitializeCriticalSection(&s->lock);
    return (IStream *)s;
}

typedef struct de_music_s de_music_t;
typedef struct {
    IMFMediaEngineNotifyVtbl *lpVtbl;
    LONG ref;
    de_music_t *owner;
} de_notify_t;

struct de_music_s {
    IMFMediaEngine *engine;
    de_notify_t *notify;
    IStream *stream;
    IMFByteStream *bytestream;
    _Atomic int state; // 0 opening, 1 ready/paused, 2 playing, 3 ended, -1 error
    int alive;
    int loop;
    float volume;
};

static de_music_t de_music[DE_MUSIC_MAX];
static int de_mf_started;

static HRESULT STDMETHODCALLTYPE nt_QueryInterface(IMFMediaEngineNotify *This, REFIID riid, void **ppv) {
    if (IsEqualIID(riid, &IID_IUnknown) || IsEqualIID(riid, &IID_IMFMediaEngineNotify)) {
        *ppv = This;
        IMFMediaEngineNotify_AddRef(This);
        return S_OK;
    }
    *ppv = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE nt_AddRef(IMFMediaEngineNotify *This) { return (ULONG)InterlockedIncrement(&((de_notify_t *)This)->ref); }
static ULONG STDMETHODCALLTYPE nt_Release(IMFMediaEngineNotify *This) {
    de_notify_t *n = (de_notify_t *)This;
    LONG r = InterlockedDecrement(&n->ref);
    if (r == 0) free(n);
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE nt_EventNotify(IMFMediaEngineNotify *This, DWORD ev, DWORD_PTR p1, DWORD p2) {
    (void)p1; (void)p2;
    de_music_t *m = ((de_notify_t *)This)->owner;
    if (!m) return S_OK;
    switch (ev) {
    case MF_MEDIA_ENGINE_EVENT_CANPLAY:
    case MF_MEDIA_ENGINE_EVENT_LOADEDMETADATA:
        if (atomic_load(&m->state) == 0) atomic_store(&m->state, 1);
        break;
    case MF_MEDIA_ENGINE_EVENT_PLAYING:
        atomic_store(&m->state, 2);
        break;
    case MF_MEDIA_ENGINE_EVENT_PAUSE:
        if (atomic_load(&m->state) == 2) atomic_store(&m->state, 1);
        break;
    case MF_MEDIA_ENGINE_EVENT_ENDED:
        atomic_store(&m->state, 3);
        break;
    case MF_MEDIA_ENGINE_EVENT_ERROR:
        atomic_store(&m->state, -1);
        break;
    }
    return S_OK;
}
static IMFMediaEngineNotifyVtbl de_notify_vtbl = { nt_QueryInterface, nt_AddRef, nt_Release, nt_EventNotify };

static int de_mf_ensure(void) {
    if (de_mf_started) return 1;
    HRESULT hr = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    if (FAILED(hr) && hr != RPC_E_CHANGED_MODE) return 0;
    if (FAILED(MFStartup(MF_VERSION, MFSTARTUP_FULL))) return 0;
    de_mf_started = 1;
    return 1;
}

static BSTR de_bstr_utf8(const char *s) {
    int wn = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (wn <= 0) return NULL;
    WCHAR *w = (WCHAR *)malloc((size_t)wn * sizeof(WCHAR));
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w, wn);
    BSTR b = SysAllocString(w);
    free(w);
    return b;
}

static void de_music_free(de_music_t *m) {
    if (m->engine) { IMFMediaEngine_Shutdown(m->engine); IMFMediaEngine_Release(m->engine); m->engine = NULL; }
    if (m->notify) { m->notify->owner = NULL; IMFMediaEngineNotify_Release((IMFMediaEngineNotify *)m->notify); m->notify = NULL; }
    if (m->bytestream) { IMFByteStream_Release(m->bytestream); m->bytestream = NULL; }
    if (m->stream) { IStream_Release(m->stream); m->stream = NULL; }
    m->alive = 0;
}

int de_music_open(const char *pathOrUrl, long long offset, long long length) {
    if (!pathOrUrl || !de_mf_ensure()) return -1;
    int slot = -1;
    for (int i = 0; i < DE_MUSIC_MAX; i++)
        if (!de_music[i].alive) { slot = i; break; }
    if (slot < 0) return -1;
    de_music_t *m = &de_music[slot];
    memset(m, 0, sizeof(*m));
    m->alive = 1;
    m->volume = 1.0f;
    atomic_store(&m->state, 0);

    IMFMediaEngineClassFactory *factory = NULL;
    IMFAttributes *attr = NULL;
    HRESULT hr = CoCreateInstance(&CLSID_MFMediaEngineClassFactory, NULL, CLSCTX_INPROC_SERVER,
                                  &IID_IMFMediaEngineClassFactory, (void **)&factory);
    if (FAILED(hr)) goto fail;
    m->notify = (de_notify_t *)calloc(1, sizeof(de_notify_t));
    m->notify->lpVtbl = &de_notify_vtbl;
    m->notify->ref = 1;
    m->notify->owner = m;
    if (FAILED(MFCreateAttributes(&attr, 2))) goto fail;
    IMFAttributes_SetUnknown(attr, &MF_MEDIA_ENGINE_CALLBACK, (IUnknown *)m->notify);
    hr = IMFMediaEngineClassFactory_CreateInstance(factory, MF_MEDIA_ENGINE_AUDIOONLY, attr, &m->engine);
    if (FAILED(hr)) goto fail;

    int isUrl = _strnicmp(pathOrUrl, "http://", 7) == 0 || _strnicmp(pathOrUrl, "https://", 8) == 0;
    BSTR url = de_bstr_utf8(pathOrUrl);
    if (isUrl) {
        hr = IMFMediaEngine_SetSource(m->engine, url);
    } else {
        m->stream = de_range_stream_open(pathOrUrl, offset, length);
        if (!m->stream || FAILED(MFCreateMFByteStreamOnStream(m->stream, &m->bytestream))) {
            SysFreeString(url);
            goto fail;
        }
        IMFMediaEngineEx *ex = NULL;
        hr = IMFMediaEngine_QueryInterface(m->engine, &IID_IMFMediaEngineEx, (void **)&ex);
        if (SUCCEEDED(hr)) {
            hr = IMFMediaEngineEx_SetSourceFromByteStream(ex, m->bytestream, url);
            IMFMediaEngineEx_Release(ex);
        }
    }
    SysFreeString(url);
    if (FAILED(hr)) goto fail;
    IMFMediaEngine_SetVolume(m->engine, 1.0);
    IMFAttributes_Release(attr);
    IMFMediaEngineClassFactory_Release(factory);
    return slot;

fail:
    if (attr) IMFAttributes_Release(attr);
    if (factory) IMFMediaEngineClassFactory_Release(factory);
    de_music_free(m);
    return -1;
}

static de_music_t *de_music_get(int h) { return (h >= 0 && h < DE_MUSIC_MAX && de_music[h].alive) ? &de_music[h] : NULL; }

void de_music_close(int h) { de_music_t *m = de_music_get(h); if (m) de_music_free(m); }
void de_music_play(int h) {
    de_music_t *m = de_music_get(h);
    if (m && m->engine) {
        if (atomic_load(&m->state) == 3) IMFMediaEngine_SetCurrentTime(m->engine, 0.0);
        IMFMediaEngine_Play(m->engine);
    }
}
void de_music_pause(int h) { de_music_t *m = de_music_get(h); if (m && m->engine) IMFMediaEngine_Pause(m->engine); }
void de_music_set_volume(int h, float v) {
    de_music_t *m = de_music_get(h);
    if (!m) return;
    m->volume = v < 0 ? 0 : (v > 1 ? 1 : v);
    if (m->engine) IMFMediaEngine_SetVolume(m->engine, m->volume);
}
void de_music_set_loop(int h, int loop) {
    de_music_t *m = de_music_get(h);
    if (!m) return;
    m->loop = loop;
    if (m->engine) IMFMediaEngine_SetLoop(m->engine, loop ? TRUE : FALSE);
}
int de_music_state(int h) { de_music_t *m = de_music_get(h); return m ? atomic_load(&m->state) : -1; }
double de_music_position(int h) { de_music_t *m = de_music_get(h); return (m && m->engine) ? IMFMediaEngine_GetCurrentTime(m->engine) : 0.0; }
double de_music_duration(int h) {
    de_music_t *m = de_music_get(h);
    if (!m || !m->engine) return 0.0;
    double d = IMFMediaEngine_GetDuration(m->engine);
    return (d != d || d > 1e12) ? -1.0 : d;
}
void de_music_seek(int h, double sec) { de_music_t *m = de_music_get(h); if (m && m->engine) IMFMediaEngine_SetCurrentTime(m->engine, sec); }
void de_music_shutdown(void) {
    for (int i = 0; i < DE_MUSIC_MAX; i++)
        if (de_music[i].alive) de_music_free(&de_music[i]);
    if (de_mf_started) { MFShutdown(); de_mf_started = 0; }
}

#elif defined(__ANDROID__)
#include <jni.h>

static JavaVM *de_jvm;
static jclass de_music_cls;
static jmethodID de_jm_open, de_jm_close, de_jm_play, de_jm_pause, de_jm_volume, de_jm_loop,
    de_jm_state, de_jm_position, de_jm_duration, de_jm_seek, de_jm_shutdown;

void de_android_music_bind(void *vm, void *env_, void *cls_) {
    JNIEnv *env = (JNIEnv *)env_;
    jclass cls = (jclass)cls_;
    de_jvm = (JavaVM *)vm;
    de_music_cls = (jclass)(*env)->NewGlobalRef(env, cls);
    de_jm_open = (*env)->GetStaticMethodID(env, cls, "open", "(Ljava/lang/String;JJ)I");
    de_jm_close = (*env)->GetStaticMethodID(env, cls, "close", "(I)V");
    de_jm_play = (*env)->GetStaticMethodID(env, cls, "play", "(I)V");
    de_jm_pause = (*env)->GetStaticMethodID(env, cls, "pause", "(I)V");
    de_jm_volume = (*env)->GetStaticMethodID(env, cls, "setVolume", "(IF)V");
    de_jm_loop = (*env)->GetStaticMethodID(env, cls, "setLoop", "(IZ)V");
    de_jm_state = (*env)->GetStaticMethodID(env, cls, "state", "(I)I");
    de_jm_position = (*env)->GetStaticMethodID(env, cls, "position", "(I)D");
    de_jm_duration = (*env)->GetStaticMethodID(env, cls, "duration", "(I)D");
    de_jm_seek = (*env)->GetStaticMethodID(env, cls, "seek", "(ID)V");
    de_jm_shutdown = (*env)->GetStaticMethodID(env, cls, "shutdown", "()V");
    if ((*env)->ExceptionCheck(env)) { (*env)->ExceptionClear(env); de_music_cls = NULL; }
}

static JNIEnv *de_jni_env(void) {
    if (!de_jvm || !de_music_cls) return NULL;
    JNIEnv *env = NULL;
    if ((*de_jvm)->GetEnv(de_jvm, (void **)&env, JNI_VERSION_1_6) == JNI_OK) return env;
    return (*de_jvm)->AttachCurrentThread(de_jvm, &env, NULL) == JNI_OK ? env : NULL;
}
static void de_jni_clear(JNIEnv *env) { if ((*env)->ExceptionCheck(env)) (*env)->ExceptionClear(env); }

int de_music_open(const char *pathOrUrl, long long offset, long long length) {
    JNIEnv *env = de_jni_env();
    if (!env || !pathOrUrl) return -1;
    jstring js = (*env)->NewStringUTF(env, pathOrUrl);
    if (!js) { de_jni_clear(env); return -1; }
    jint h = (*env)->CallStaticIntMethod(env, de_music_cls, de_jm_open, js, (jlong)offset, (jlong)length);
    (*env)->DeleteLocalRef(env, js);
    de_jni_clear(env);
    return h;
}
#define DE_JNI_VOID(mid, ...) do { JNIEnv *env = de_jni_env(); if (!env) return; (*env)->CallStaticVoidMethod(env, de_music_cls, mid, ##__VA_ARGS__); de_jni_clear(env); } while (0)
void de_music_close(int h) { DE_JNI_VOID(de_jm_close, (jint)h); }
void de_music_play(int h) { DE_JNI_VOID(de_jm_play, (jint)h); }
void de_music_pause(int h) { DE_JNI_VOID(de_jm_pause, (jint)h); }
void de_music_set_volume(int h, float v) { DE_JNI_VOID(de_jm_volume, (jint)h, (jfloat)v); }
void de_music_set_loop(int h, int loop) { DE_JNI_VOID(de_jm_loop, (jint)h, (jboolean)(loop ? JNI_TRUE : JNI_FALSE)); }
void de_music_seek(int h, double sec) { DE_JNI_VOID(de_jm_seek, (jint)h, (jdouble)sec); }
void de_music_shutdown(void) { DE_JNI_VOID(de_jm_shutdown); }
int de_music_state(int h) {
    JNIEnv *env = de_jni_env(); if (!env) return -1;
    jint s = (*env)->CallStaticIntMethod(env, de_music_cls, de_jm_state, (jint)h);
    de_jni_clear(env); return s;
}
double de_music_position(int h) {
    JNIEnv *env = de_jni_env(); if (!env) return 0.0;
    jdouble d = (*env)->CallStaticDoubleMethod(env, de_music_cls, de_jm_position, (jint)h);
    de_jni_clear(env); return d;
}
double de_music_duration(int h) {
    JNIEnv *env = de_jni_env(); if (!env) return 0.0;
    jdouble d = (*env)->CallStaticDoubleMethod(env, de_music_cls, de_jm_duration, (jint)h);
    de_jni_clear(env); return d;
}

#else
int de_music_open(const char *p, long long o, long long l) { (void)p; (void)o; (void)l; return -1; }
void de_music_close(int h) { (void)h; }
void de_music_play(int h) { (void)h; }
void de_music_pause(int h) { (void)h; }
void de_music_set_volume(int h, float v) { (void)h; (void)v; }
void de_music_set_loop(int h, int l) { (void)h; (void)l; }
int de_music_state(int h) { (void)h; return -1; }
double de_music_position(int h) { (void)h; return 0.0; }
double de_music_duration(int h) { (void)h; return 0.0; }
void de_music_seek(int h, double s) { (void)h; (void)s; }
void de_music_shutdown(void) {}
#endif
