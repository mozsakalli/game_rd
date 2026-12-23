#define SOKOL_IMPL
#if defined(_WIN32)
#ifndef SOKOL_GLCORE
#define SOKOL_GLCORE
#endif
#elif defined(__APPLE__)
#ifndef SOKOL_METAL
#define SOKOL_METAL
#endif
#else
#ifndef SOKOL_GLES3
#define SOKOL_GLES3
#endif
#endif

#include "sokol_gfx.h"
#if !defined(__ANDROID__)
#include "sokol_app.h"
#include "sokol_glue.h"
#endif
#include "sokol_log.h"
#include "sokol_time.h"
