#pragma once

#include <string>

namespace dc {

struct DeviceKeyInfo {
    std::string deviceKey;       // PersistentDeviceKey.Value (HMAC-SHA256 -> .NET Guid uppercase)
    std::string method;          // "wv" | "aid" | "guid" | "desktop"
    std::string legacyDeviceKey; // Android DeviceKey.CalculateVersion0 (MD5) veya ""
};

// core.upm PersistentDeviceKey.DeriveKey ile bit-esit: HMAC-SHA256 -> ilk 16 bayt -> .NET Guid(byte[16]) uppercase.
std::string derivePersistentDeviceKey(const std::string& rawId);

// Legacy Android DeviceKey MD5 yardimcisi (uppercase 32-hex).
std::string md5HexUpper(const std::string& input);

// Platform kimligini hesaplar ve bellek icinde cache'ler (Android: saf C++ JNI, Kotlin yok).
DeviceKeyInfo getDeviceKeyInfo(const std::string& dataRoot);

#if defined(__ANDROID__)
// MainActivity.nativeInit icinden applicationContext global ref'i kaydetmek icin.
void setAndroidDeviceKeyContext(void* vm, void* env, void* appContext);
#endif

} // namespace dc
