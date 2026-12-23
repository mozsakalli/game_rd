#pragma once

#ifdef __cplusplus
extern "C" {
#endif

// Platform native OS audio player (sokol_audio / agir mixer YOK; donanim MP3/AAC decode).
// Windows: Media Foundation IMFMediaEngine | Android: MediaPlayer (Music.kt) | Apple: AVPlayer.
// Durum kodlari: 0 aciliyor, 1 hazir/duraklatilmis, 2 caliyor, 3 bitti, -1 hata.
int de_music_open(const char* pathOrUrl, long long offset, long long length);
void de_music_close(int h);
void de_music_play(int h);
void de_music_pause(int h);
void de_music_set_volume(int h, float v);
void de_music_set_loop(int h, int loop);
int de_music_state(int h);
double de_music_position(int h);
double de_music_duration(int h);
void de_music_seek(int h, double sec);
void de_music_shutdown(void);

#if defined(__ANDROID__)
void de_android_music_bind(void* vm, void* env, void* cls);
#endif

#ifdef __cplusplus
}
#endif
