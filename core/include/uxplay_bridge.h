#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef _WIN32
  #ifdef UXPLAY_CORE_EXPORTS
    #define BC_API __declspec(dllexport)
  #else
    #define BC_API __declspec(dllimport)
  #endif
  #define BC_CALL __cdecl
#else
  #define BC_API
  #define BC_CALL
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define BC_ABI_VERSION 1

typedef enum bc_connection_state_e {
    BC_STATE_STOPPED    = 0,
    BC_STATE_IDLE       = 1,
    BC_STATE_CONNECTING = 2,
    BC_STATE_MIRRORING  = 3,
    BC_STATE_AUDIO_ONLY = 4,
    BC_STATE_ERROR      = 5
} bc_connection_state_t;

typedef enum bc_decoder_pref_e {
    BC_DECODER_D3D11 = 0,
    BC_DECODER_D3D12 = 1,
    BC_DECODER_AUTO  = 2
} bc_decoder_pref_t;

typedef enum bc_aspect_mode_e {
    BC_ASPECT_FIT  = 0,
    BC_ASPECT_FILL = 1
} bc_aspect_mode_t;

typedef enum bc_video_codec_e {
    BC_CODEC_UNKNOWN = 0,
    BC_CODEC_H264    = 1,
    BC_CODEC_H265    = 2
} bc_video_codec_t;

typedef struct bc_config_s {
    uint32_t          abi_version;
    const char*       server_name;
    const char*       pin_code;        /* NULL or "" = disabled; 4-digit numeric PIN otherwise */
    int32_t           max_width;       /* 0 = Native, 2560 = 1440p, 1920 = 1080p */
    int32_t           max_height;      /* 0 = Native, 1440, 1080 */
    int32_t           target_fps;      /* 60 or 30 */
    bc_decoder_pref_t decoder_pref;
    bool              low_latency_mode;
    bool              h265_enabled;
    bool              audio_enabled;
    uint16_t          raop_port;       /* 0 = auto */
    uint16_t          airplay_port;    /* 0 = auto */
    uintptr_t         window_handle;
} bc_config_t;

typedef struct bc_video_format_s {
    int32_t          width;
    int32_t          height;
    int32_t          source_width;
    int32_t          source_height;
    int32_t          rotation_degrees; /* 0, 90, 180, 270 */
    bc_video_codec_t codec;
} bc_video_format_t;

typedef struct bc_telemetry_s {
    uint64_t frames_received;
    uint64_t frames_dropped_pruned;
    uint64_t idr_recovery_requests;
    uint32_t current_queue_depth;
    double   estimated_fps;
    char     active_decoder[64];
    char     active_audio_sink[64];
} bc_telemetry_t;

typedef void (BC_CALL *bc_state_callback_t)(void* user_data, bc_connection_state_t state, const char* device_name, const char* detail);
typedef void (BC_CALL *bc_video_format_callback_t)(void* user_data, const bc_video_format_t* format);
typedef void (BC_CALL *bc_pin_callback_t)(void* user_data, const char* pin_code);
typedef void (BC_CALL *bc_log_callback_t)(void* user_data, int32_t level, const char* message);

typedef struct bc_callbacks_s {
    void*                       user_data;
    bc_state_callback_t         on_state_changed;
    bc_video_format_callback_t  on_video_format_changed;
    bc_pin_callback_t           on_pin_required;
    bc_log_callback_t           on_log;
} bc_callbacks_t;

typedef struct bc_engine_s bc_engine_t;

BC_API bc_engine_t* BC_CALL bc_engine_create(const bc_config_t* config, const bc_callbacks_t* callbacks);
BC_API int32_t      BC_CALL bc_engine_start(bc_engine_t* engine);
BC_API void         BC_CALL bc_engine_stop(bc_engine_t* engine);
BC_API void         BC_CALL bc_engine_destroy(bc_engine_t* engine);

BC_API void         BC_CALL bc_engine_set_window_handle(bc_engine_t* engine, uintptr_t hwnd);
BC_API void         BC_CALL bc_engine_set_aspect_mode(bc_engine_t* engine, bc_aspect_mode_t mode);
BC_API void         BC_CALL bc_engine_set_audio_only(bc_engine_t* engine, bool audio_only);
BC_API void         BC_CALL bc_engine_set_volume(bc_engine_t* engine, double volume_0_to_1);
BC_API void         BC_CALL bc_engine_set_audio_offset_ms(bc_engine_t* engine, int32_t offset_ms);
BC_API int32_t      BC_CALL bc_engine_save_screenshot_png(bc_engine_t* engine, const char* output_path_utf8);
BC_API void         BC_CALL bc_engine_disconnect_client(bc_engine_t* engine);
BC_API void         BC_CALL bc_engine_notify_window_resized(bc_engine_t* engine, int32_t width, int32_t height);
BC_API int32_t      BC_CALL bc_engine_get_telemetry(bc_engine_t* engine, bc_telemetry_t* out_telemetry);

BC_API int32_t      BC_CALL bc_probe_gstreamer_capabilities(char* out_json, int32_t capacity);
BC_API bool         BC_CALL bc_nal_is_idr_frame(const uint8_t* data, int32_t len, bool is_h265);

#ifdef __cplusplus
}
#endif
