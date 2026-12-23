#include "platform/de_device_key.h"

#include <array>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <random>

#if defined(__ANDROID__)
#include <jni.h>
#endif

namespace fs = std::filesystem;

namespace dc {

namespace {

// ===== Saf C++ SHA-256 (0 harici kutuphane) =====
struct Sha256 {
    uint32_t h[8];
    uint64_t totalBytes = 0;
    uint8_t buf[64];
    size_t bufLen = 0;

    static constexpr uint32_t kK[64] = {
        0x428a2f98u,0x71374491u,0xb5c0fbcfu,0xe9b5dba5u,0x3956c25bu,0x59f111f1u,0x923f82a4u,0xab1c5ed5u,
        0xd807aa98u,0x12835b01u,0x243185beu,0x550c7dc3u,0x72be5d74u,0x80deb1feu,0x9bdc06a7u,0xc19bf174u,
        0xe49b69c1u,0xefbe4786u,0x0fc19dc6u,0x240ca1ccu,0x2de92c6fu,0x4a7484aau,0x5cb0a9dcu,0x76f988dau,
        0x983e5152u,0xa831c66du,0xb00327c8u,0xbf597fc7u,0xc6e00bf3u,0xd5a79147u,0x06ca6351u,0x14292967u,
        0x27b70a85u,0x2e1b2138u,0x4d2c6dfcu,0x53380d13u,0x650a7354u,0x766a0abbu,0x81c2c92eu,0x92722c85u,
        0xa2bfe8a1u,0xa81a664bu,0xc24b8b70u,0xc76c51a3u,0xd192e819u,0xd6990624u,0xf40e3585u,0x106aa070u,
        0x19a4c116u,0x1e376c08u,0x2748774cu,0x34b0bcb5u,0x391c0cb3u,0x4ed8aa4au,0x5b9cca4fu,0x682e6ff3u,
        0x748f82eeu,0x78a5636fu,0x84c87814u,0x8cc70208u,0x90befffau,0xa4506cebu,0xbef9a3f7u,0xc67178f2u
    };

    static inline uint32_t rotr(uint32_t x, uint32_t n) { return (x >> n) | (x << (32 - n)); }

    Sha256() {
        h[0]=0x6a09e667u; h[1]=0xbb67ae85u; h[2]=0x3c6ef372u; h[3]=0xa54ff53au;
        h[4]=0x510e527fu; h[5]=0x9b05688cu; h[6]=0x1f83d9abu; h[7]=0x5be0cd19u;
    }

    void compress(const uint8_t b[64]) {
        uint32_t w[64];
        for (int i = 0; i < 16; i++)
            w[i] = (uint32_t(b[i*4]) << 24) | (uint32_t(b[i*4+1]) << 16) | (uint32_t(b[i*4+2]) << 8) | uint32_t(b[i*4+3]);
        for (int i = 16; i < 64; i++) {
            uint32_t s0 = rotr(w[i-15], 7) ^ rotr(w[i-15], 18) ^ (w[i-15] >> 3);
            uint32_t s1 = rotr(w[i-2], 17) ^ rotr(w[i-2], 19) ^ (w[i-2] >> 10);
            w[i] = w[i-16] + s0 + w[i-7] + s1;
        }
        uint32_t a=h[0], bb=h[1], c=h[2], d=h[3], e=h[4], f=h[5], g=h[6], hh=h[7];
        for (int i = 0; i < 64; i++) {
            uint32_t S1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25);
            uint32_t ch = (e & f) ^ ((~e) & g);
            uint32_t t1 = hh + S1 + ch + kK[i] + w[i];
            uint32_t S0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22);
            uint32_t maj = (a & bb) ^ (a & c) ^ (bb & c);
            uint32_t t2 = S0 + maj;
            hh = g; g = f; f = e; e = d + t1;
            d = c; c = bb; bb = a; a = t1 + t2;
        }
        h[0]+=a; h[1]+=bb; h[2]+=c; h[3]+=d; h[4]+=e; h[5]+=f; h[6]+=g; h[7]+=hh;
    }

    void update(const uint8_t* data, size_t len) {
        totalBytes += len;
        size_t i = 0;
        if (bufLen > 0) {
            while (i < len && bufLen < 64) buf[bufLen++] = data[i++];
            if (bufLen == 64) { compress(buf); bufLen = 0; }
        }
        while (i + 64 <= len) { compress(data + i); i += 64; }
        while (i < len) buf[bufLen++] = data[i++];
    }

    void finish(uint8_t out[32]) {
        uint64_t bits = totalBytes * 8ULL;
        uint8_t pad = 0x80;
        update(&pad, 1);
        uint8_t zero = 0;
        while (bufLen != 56) update(&zero, 1);
        uint8_t lenBe[8];
        for (int i = 0; i < 8; i++) lenBe[i] = static_cast<uint8_t>((bits >> (56 - i * 8)) & 0xFF);
        update(lenBe, 8);
        for (int i = 0; i < 8; i++) {
            out[i*4+0] = static_cast<uint8_t>(h[i] >> 24);
            out[i*4+1] = static_cast<uint8_t>(h[i] >> 16);
            out[i*4+2] = static_cast<uint8_t>(h[i] >> 8);
            out[i*4+3] = static_cast<uint8_t>(h[i]);
        }
    }
};

void hmacSha256(const uint8_t* key, size_t keyLen, const uint8_t* msg, size_t msgLen, uint8_t out[32]) {
    uint8_t kBlock[64];
    std::memset(kBlock, 0, sizeof(kBlock));
    if (keyLen > 64) {
        Sha256 s; s.update(key, keyLen); s.finish(kBlock);
    } else {
        std::memcpy(kBlock, key, keyLen);
    }
    uint8_t ipad[64], opad[64];
    for (int i = 0; i < 64; i++) { ipad[i] = kBlock[i] ^ 0x36; opad[i] = kBlock[i] ^ 0x5c; }
    uint8_t inner[32];
    Sha256 s1; s1.update(ipad, 64); s1.update(msg, msgLen); s1.finish(inner);
    Sha256 s2; s2.update(opad, 64); s2.update(inner, 32); s2.finish(out);
}

// ===== Saf C++ MD5 (legacy Android DeviceKey.CalculateVersion0 paritesi icin) =====
void md5Compute(const uint8_t* msg, size_t len, uint8_t out[16]) {
    static constexpr uint32_t s[64] = {
        7,12,17,22,7,12,17,22,7,12,17,22,7,12,17,22,
        5,9,14,20,5,9,14,20,5,9,14,20,5,9,14,20,
        4,11,16,23,4,11,16,23,4,11,16,23,4,11,16,23,
        6,10,15,21,6,10,15,21,6,10,15,21,6,10,15,21
    };
    static constexpr uint32_t K[64] = {
        0xd76aa478u,0xe8c7b756u,0x242070dbu,0xc1bdceeeu,0xf57c0fafu,0x4787c62au,0xa8304613u,0xfd469501u,
        0x698098d8u,0x8b44f7afu,0xffff5bb1u,0x895cd7beu,0x6b901122u,0xfd987193u,0xa679438eu,0x49b40821u,
        0xf61e2562u,0xc040b340u,0x265e5a51u,0xe9b6c7aau,0xd62f105du,0x02441453u,0xd8a1e681u,0xe7d3fbc8u,
        0x21e1cde6u,0xc33707d6u,0xf4d50d87u,0x455a14edu,0xa9e3e905u,0xfcefa3f8u,0x676f02d9u,0x8d2a4c8au,
        0xfffa3942u,0x8771f681u,0x6d9d6122u,0xfde5380cu,0xa4beea44u,0x4bdecfa9u,0xf6bb4b60u,0xbebfbc70u,
        0x289b7ec6u,0xeaa127fau,0xd4ef3085u,0x04881d05u,0xd9d4d039u,0xe6db99e5u,0x1fa27cf8u,0xc4ac5665u,
        0xf4292244u,0x432aff97u,0xab9423a7u,0xfc93a039u,0x655b59c3u,0x8f0ccc92u,0xffeff47du,0x85845dd1u,
        0x6fa87e4fu,0xfe2ce6e0u,0xa3014314u,0x4e0811a1u,0xf7537e82u,0xbd3af235u,0x2ad7d2bbu,0xeb86d391u
    };
    uint32_t a0 = 0x67452301u, b0 = 0xefcdab89u, c0 = 0x98badcfeu, d0 = 0x10325476u;
    size_t paddedLen = ((len + 8) / 64 + 1) * 64;
    std::vector<uint8_t> buf(paddedLen, 0);
    if (len > 0) std::memcpy(buf.data(), msg, len);
    buf[len] = 0x80;
    uint64_t bitLen = static_cast<uint64_t>(len) * 8ULL;
    std::memcpy(buf.data() + paddedLen - 8, &bitLen, 8);

    for (size_t off = 0; off < paddedLen; off += 64) {
        uint32_t M[16];
        std::memcpy(M, buf.data() + off, 64);
        uint32_t A = a0, B = b0, C = c0, D = d0;
        for (int i = 0; i < 64; i++) {
            uint32_t F = 0; int g = 0;
            if (i < 16) { F = (B & C) | ((~B) & D); g = i; }
            else if (i < 32) { F = (D & B) | ((~D) & C); g = (5 * i + 1) & 15; }
            else if (i < 48) { F = B ^ C ^ D; g = (3 * i + 5) & 15; }
            else { F = C ^ (B | (~D)); g = (7 * i) & 15; }
            uint32_t tmp = D;
            D = C; C = B;
            uint32_t x = A + F + K[i] + M[g];
            B = B + ((x << s[i]) | (x >> (32 - s[i])));
            A = tmp;
        }
        a0 += A; b0 += B; c0 += C; d0 += D;
    }
    std::memcpy(out + 0, &a0, 4); std::memcpy(out + 4, &b0, 4);
    std::memcpy(out + 8, &c0, 4); std::memcpy(out + 12, &d0, 4);
}

std::string randomUuidString() {
    std::random_device rd;
    uint8_t b[16];
    for (int i = 0; i < 16; i += 4) {
        uint32_t v = rd();
        std::memcpy(b + i, &v, 4);
    }
    b[6] = (b[6] & 0x0F) | 0x40;
    b[8] = (b[8] & 0x3F) | 0x80;
    char out[40];
    std::snprintf(out, sizeof(out),
        "%02x%02x%02x%02x-%02x%02x-%02x%02x-%02x%02x-%02x%02x%02x%02x%02x%02x",
        b[0],b[1],b[2],b[3],b[4],b[5],b[6],b[7],b[8],b[9],b[10],b[11],b[12],b[13],b[14],b[15]);
    return out;
}

#if defined(__ANDROID__)
JavaVM* g_dkVm = nullptr;
jobject g_dkCtx = nullptr; // GlobalRef -> applicationContext

std::string jstrToStd(JNIEnv* env, jstring js) {
    if (!js) return {};
    const char* s = env->GetStringUTFChars(js, nullptr);
    std::string out = s ? s : "";
    if (s) env->ReleaseStringUTFChars(js, s);
    env->DeleteLocalRef(js);
    return out;
}

// Saf C++ JNI: MediaDrm(Widevine UUID).getPropertyByteArray("deviceUniqueId") -> lowercase hex
std::string jniGetWidevineId(JNIEnv* env) {
    jclass uuidCls = env->FindClass("java/util/UUID");
    jclass drmCls  = env->FindClass("android/media/MediaDrm");
    if (!uuidCls || !drmCls) { env->ExceptionClear(); return {}; }

    jmethodID mFromStr = env->GetStaticMethodID(uuidCls, "fromString", "(Ljava/lang/String;)Ljava/util/UUID;");
    jmethodID mDrmInit = env->GetMethodID(drmCls, "<init>", "(Ljava/util/UUID;)V");
    jmethodID mGetProp = env->GetMethodID(drmCls, "getPropertyByteArray", "(Ljava/lang/String;)[B");
    jmethodID mRelease = env->GetMethodID(drmCls, "release", "()V");
    if (!mFromStr || !mDrmInit || !mGetProp || !mRelease) { env->ExceptionClear(); return {}; }

    jstring jUuidStr = env->NewStringUTF("edef8ba9-79d6-4ace-a3c8-27dcd51d21ed");
    jobject jUuid = env->CallStaticObjectMethod(uuidCls, mFromStr, jUuidStr);
    env->DeleteLocalRef(jUuidStr);
    if (env->ExceptionCheck() || !jUuid) { env->ExceptionClear(); return {}; }

    jobject jDrm = env->NewObject(drmCls, mDrmInit, jUuid);
    env->DeleteLocalRef(jUuid);
    if (env->ExceptionCheck() || !jDrm) { env->ExceptionClear(); return {}; }

    jstring jKey = env->NewStringUTF("deviceUniqueId");
    auto jArr = static_cast<jbyteArray>(env->CallObjectMethod(jDrm, mGetProp, jKey));
    env->DeleteLocalRef(jKey);
    env->CallVoidMethod(jDrm, mRelease);
    env->DeleteLocalRef(jDrm);
    if (env->ExceptionCheck() || !jArr) { env->ExceptionClear(); return {}; }

    jsize len = env->GetArrayLength(jArr);
    std::string hex;
    if (len > 0) {
        std::vector<jbyte> raw(static_cast<size_t>(len));
        env->GetByteArrayRegion(jArr, 0, len, raw.data());
        hex.reserve(static_cast<size_t>(len) * 2);
        static const char kHex[] = "0123456789abcdef";
        for (jbyte b : raw) {
            uint8_t u = static_cast<uint8_t>(b);
            hex.push_back(kHex[u >> 4]);
            hex.push_back(kHex[u & 0x0F]);
        }
    }
    env->DeleteLocalRef(jArr);
    return hex;
}

// Saf C++ JNI: Settings.Secure.getString(context.getContentResolver(), "android_id")
std::string jniGetAndroidId(JNIEnv* env) {
    if (!g_dkCtx) return {};
    jclass ctxCls = env->GetObjectClass(g_dkCtx);
    jmethodID mGetCr = env->GetMethodID(ctxCls, "getContentResolver", "()Landroid/content/ContentResolver;");
    jobject cr = mGetCr ? env->CallObjectMethod(g_dkCtx, mGetCr) : nullptr;
    env->DeleteLocalRef(ctxCls);
    if (env->ExceptionCheck() || !cr) { env->ExceptionClear(); return {}; }

    jclass secCls = env->FindClass("android/provider/Settings$Secure");
    jmethodID mGetStr = secCls ? env->GetStaticMethodID(secCls, "getString",
        "(Landroid/content/ContentResolver;Ljava/lang/String;)Ljava/lang/String;") : nullptr;
    jstring jName = env->NewStringUTF("android_id");
    auto jRes = mGetStr ? static_cast<jstring>(env->CallStaticObjectMethod(secCls, mGetStr, cr, jName)) : nullptr;
    env->DeleteLocalRef(jName);
    env->DeleteLocalRef(cr);
    if (secCls) env->DeleteLocalRef(secCls);
    if (env->ExceptionCheck()) { env->ExceptionClear(); return {}; }
    return jstrToStd(env, jRes);
}

// Saf C++ JNI: legacy DeviceKey.Android.cs CalculateVersion0 (MD5)
std::string jniGetLegacyAndroidDeviceKey(JNIEnv* env, const std::string& androidId) {
    jclass bCls = env->FindClass("android/os/Build");
    if (!bCls) { env->ExceptionClear(); return {}; }
    auto getStrField = [&](const char* name) -> std::string {
        jfieldID fid = env->GetStaticFieldID(bCls, name, "Ljava/lang/String;");
        if (!fid || env->ExceptionCheck()) { env->ExceptionClear(); return {}; }
        auto js = static_cast<jstring>(env->GetStaticObjectField(bCls, fid));
        return jstrToStd(env, js);
    };
    std::string serial = getStrField("SERIAL");
    std::string cpu    = getStrField("CPU_ABI");
    std::string board  = getStrField("BOARD");
    std::string disp   = getStrField("DISPLAY");
    std::string id     = getStrField("ID");
    std::string model  = getStrField("MODEL");
    std::string tags   = getStrField("TAGS");
    std::string user   = getStrField("USER");
    std::string brand  = getStrField("BRAND");
    std::string dev    = getStrField("DEVICE");
    std::string host   = getStrField("HOST");
    std::string man    = getStrField("MANUFACTURER");
    std::string prod   = getStrField("PRODUCT");
    std::string type   = getStrField("TYPE");
    env->DeleteLocalRef(bCls);

    std::string shortId = "35";
    auto d = [](const std::string& s) { return static_cast<char>('0' + (s.size() % 10)); };
    shortId.push_back(d(board)); shortId.push_back(d(brand)); shortId.push_back(d(cpu));
    shortId.push_back(d(dev));   shortId.push_back(d(disp));  shortId.push_back(d(host));
    shortId.push_back(d(id));    shortId.push_back(d(man));   shortId.push_back(d(model));
    shortId.push_back(d(prod));  shortId.push_back(d(tags));  shortId.push_back(d(type));
    shortId.push_back(d(user));

    std::string mac = "00:00:00:00:00:00";
    std::string longId = serial + shortId + androidId + mac;
    return md5HexUpper(longId);
}
#endif

DeviceKeyInfo g_cachedInfo;
bool g_hasCachedInfo = false;

} // namespace

std::string derivePersistentDeviceKey(const std::string& rawId) {
    // core.upm PersistentDeviceKey._k (XOR 0x5A maskeli — .rodata'da duz metin durmaz!)
    static constexpr uint8_t kMask = 0x5A;
    static constexpr uint8_t kEnc[14] = {
        0x64 ^ kMask, 0x39 ^ kMask, 0x74 ^ kMask, 0x6F ^ kMask, 0x79 ^ kMask,
        0x5F ^ kMask, 0x70 ^ kMask, 0x64 ^ kMask, 0x6B ^ kMask, 0x5F ^ kMask,
        0x73 ^ kMask, 0x31 ^ kMask, 0x67 ^ kMask, 0x6E ^ kMask
    };
    uint8_t key[14];
    for (int i = 0; i < 14; i++) key[i] = kEnc[i] ^ kMask;

    uint8_t h[32];
    hmacSha256(key, sizeof(key), reinterpret_cast<const uint8_t*>(rawId.data()), rawId.size(), h);
    std::memset(key, 0, sizeof(key));

    // .NET new Guid(byte[16]).ToString("D").ToUpperInvariant() — ilk 3 grup little-endian!
    char out[40];
    std::snprintf(out, sizeof(out),
        "%02X%02X%02X%02X-%02X%02X-%02X%02X-%02X%02X-%02X%02X%02X%02X%02X%02X",
        h[3], h[2], h[1], h[0],
        h[5], h[4],
        h[7], h[6],
        h[8], h[9],
        h[10], h[11], h[12], h[13], h[14], h[15]);
    return out;
}

std::string md5HexUpper(const std::string& input) {
    uint8_t dig[16];
    md5Compute(reinterpret_cast<const uint8_t*>(input.data()), input.size(), dig);
    char out[33];
    for (int i = 0; i < 16; i++)
        std::snprintf(out + i * 2, 3, "%02X", dig[i]);
    out[32] = '\0';
    return out;
}

#if defined(__ANDROID__)
void setAndroidDeviceKeyContext(void* vm, void* env_, void* appContext) {
    g_dkVm = static_cast<JavaVM*>(vm);
    auto* env = static_cast<JNIEnv*>(env_);
    if (g_dkCtx && env) { env->DeleteGlobalRef(g_dkCtx); g_dkCtx = nullptr; }
    if (appContext && env) g_dkCtx = env->NewGlobalRef(static_cast<jobject>(appContext));
    g_hasCachedInfo = false;
}
#endif

DeviceKeyInfo getDeviceKeyInfo(const std::string& dataRoot) {
    if (g_hasCachedInfo) return g_cachedInfo;

    DeviceKeyInfo info{};
#if defined(__ANDROID__)
    JNIEnv* env = nullptr;
    if (g_dkVm && g_dkVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) == JNI_OK && env) {
        std::string wv = jniGetWidevineId(env);
        std::string aid = jniGetAndroidId(env);
        info.legacyDeviceKey = jniGetLegacyAndroidDeviceKey(env, aid);
        if (!wv.empty()) {
            info.deviceKey = derivePersistentDeviceKey("widevine_" + wv);
            info.method = "wv";
        } else if (!aid.empty() && aid != "9774d56d682e549c") {
            info.deviceKey = derivePersistentDeviceKey("android_" + aid);
            info.method = "aid";
        }
    }
#endif

    if (info.deviceKey.empty()) {
        // Desktop / Emulator fallback: dataRoot/device_id.dat icinde kalici GUID
        fs::path idFile = dataRoot.empty() ? fs::path("device_id.dat") : (fs::path(dataRoot) / "device_id.dat");
        std::string raw;
        {
            std::ifstream in(idFile);
            if (in) std::getline(in, raw);
        }
        if (raw.empty()) {
            raw = randomUuidString();
            std::ofstream out(idFile);
            if (out) out << raw;
        }
        info.deviceKey = derivePersistentDeviceKey(raw);
        info.method = "guid";
    }

    g_cachedInfo = info;
    g_hasCachedInfo = true;
    return g_cachedInfo;
}

} // namespace dc
