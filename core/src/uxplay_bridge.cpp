#include "uxplay_bridge.h"
#include "d3d_video_renderer.h"
#include "wasapi_audio_renderer.h"

extern "C" {
#include "raop.h"
#include "dnssd.h"
#include "stream.h"
#include "raop_ntp.h"
const char* bc_dnssd_active_backend_name(const dnssd_t* dnssd_public);
}

#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#include <windows.h>
#include <mmsystem.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

struct bc_engine_s {
    bc_config_t config{};
    std::string server_name = "BlankCast";
    std::string pin_code;
    bc_callbacks_t callbacks{};

    blankcast::D3DVideoRenderer video;
    blankcast::WasapiAudioRenderer audio;

    raop_t* raop = nullptr;
    dnssd_t* dnssd = nullptr;

    std::atomic<bool> running{false};
    std::atomic<bool> stop_requested{false};
    std::atomic<int32_t> state{BC_STATE_STOPPED};
    std::atomic<int32_t> open_connections{0};
    std::atomic<bool> audio_only{false};
    std::atomic<bool> high_perf_acquired{false};
    std::atomic<int32_t> audio_offset_ms{0};

    std::mutex state_mutex;
    std::string connected_device_name;
    uint64_t remote_clock_offset = 0;
    double client_volume_db = 0.0;

    GMainLoop* glib_loop = nullptr;
    std::thread glib_thread;
    std::thread dnssd_poll_thread;
};

namespace {

std::once_flag g_gst_init_once;
bool g_gst_initialized = false;

std::string GetModuleDirectoryUtf8() {
    HMODULE hm = nullptr;
    if (!GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&GetModuleDirectoryUtf8),
            &hm)) {
        return {};
    }

    wchar_t wpath[MAX_PATH * 2]{};
    DWORD len = GetModuleFileNameW(hm, wpath, static_cast<DWORD>(std::size(wpath)));
    if (len == 0 || len >= std::size(wpath)) return {};

    wchar_t* slash = wcsrchr(wpath, L'\\');
    if (slash) *slash = L'\0';

    int utf8_len = WideCharToMultiByte(CP_UTF8, 0, wpath, -1, nullptr, 0, nullptr, nullptr);
    if (utf8_len <= 0) return {};
    std::string out(static_cast<size_t>(utf8_len - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wpath, -1, out.data(), utf8_len, nullptr, nullptr);
    return out;
}

void EnsureGStreamerInitialized() {
    std::call_once(g_gst_init_once, []() {
        const std::string dll_dir = GetModuleDirectoryUtf8();
        if (!dll_dir.empty()) {
            const std::string plugin_dir = dll_dir + "\\gstreamer-1.0";
            DWORD attrs = GetFileAttributesA(plugin_dir.c_str());
            if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY)) {
                const char* existing = std::getenv("GST_PLUGIN_PATH");
                std::string combined = plugin_dir;
                if (existing && *existing) {
                    combined += ";";
                    combined += existing;
                }
                SetEnvironmentVariableA("GST_PLUGIN_PATH", combined.c_str());
                SetEnvironmentVariableA("GST_PLUGIN_SYSTEM_PATH", plugin_dir.c_str());
            }
        }
        GError* err = nullptr;
        g_gst_initialized = (gst_init_check(nullptr, nullptr, &err) == TRUE);
        if (err) g_error_free(err);
    });
}

void EmitLog(bc_engine_t* engine, int32_t level, const char* msg) {
    if (engine && engine->callbacks.on_log && msg) {
        engine->callbacks.on_log(engine->callbacks.user_data, level, msg);
    }
}

void EmitState(bc_engine_t* engine, bc_connection_state_t new_state, const char* device, const char* detail) {
    if (!engine) return;
    engine->state.store(static_cast<int32_t>(new_state), std::memory_order_release);
    if (engine->callbacks.on_state_changed) {
        engine->callbacks.on_state_changed(
            engine->callbacks.user_data,
            new_state,
            device ? device : "",
            detail ? detail : "");
    }
}

void AcquireActiveSessionPerformance(bc_engine_t* engine) {
    if (!engine) return;
    if (!engine->high_perf_acquired.exchange(true)) {
        SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);
        SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
        timeBeginPeriod(1);
    }
}

void ReleaseActiveSessionPerformance(bc_engine_t* engine) {
    if (!engine) return;
    if (engine->high_perf_acquired.exchange(false)) {
        timeEndPeriod(1);
        SetThreadExecutionState(ES_CONTINUOUS);
    }
}

std::string FindHardwareMacAddress(std::vector<char>& out_hw_bytes) {
    out_hw_bytes.assign(6, 0);
    ULONG buf_len = 16384;
    std::vector<uint8_t> buf(buf_len);
    auto* addrs = reinterpret_cast<IP_ADAPTER_ADDRESSES*>(buf.data());

    ULONG ret = GetAdaptersAddresses(AF_UNSPEC, GAA_FLAG_INCLUDE_PREFIX, nullptr, addrs, &buf_len);
    if (ret == ERROR_BUFFER_OVERFLOW) {
        buf.resize(buf_len);
        addrs = reinterpret_cast<IP_ADAPTER_ADDRESSES*>(buf.data());
        ret = GetAdaptersAddresses(AF_UNSPEC, GAA_FLAG_INCLUDE_PREFIX, nullptr, addrs, &buf_len);
    }

    if (ret == NO_ERROR) {
        for (IP_ADAPTER_ADDRESSES* cur = addrs; cur != nullptr; cur = cur->Next) {
            if (cur->IfType == IF_TYPE_SOFTWARE_LOOPBACK) continue;
            if (cur->OperStatus != IfOperStatusUp) continue;
            if (cur->PhysicalAddressLength == 6) {
                bool nonzero = false;
                for (ULONG i = 0; i < 6; ++i) {
                    if (cur->PhysicalAddress[i] != 0) nonzero = true;
                    out_hw_bytes[i] = static_cast<char>(cur->PhysicalAddress[i]);
                }
                if (nonzero) {
                    char mac_str[32]{};
                    std::snprintf(mac_str, sizeof(mac_str), "%02X:%02X:%02X:%02X:%02X:%02X",
                                  static_cast<unsigned char>(out_hw_bytes[0]),
                                  static_cast<unsigned char>(out_hw_bytes[1]),
                                  static_cast<unsigned char>(out_hw_bytes[2]),
                                  static_cast<unsigned char>(out_hw_bytes[3]),
                                  static_cast<unsigned char>(out_hw_bytes[4]),
                                  static_cast<unsigned char>(out_hw_bytes[5]));
                    return mac_str;
                }
            }
        }
    }

    // Deterministic fallback locally-administered MAC derived from computer name
    char comp[MAX_COMPUTERNAME_LENGTH + 1]{};
    DWORD comp_len = sizeof(comp);
    GetComputerNameA(comp, &comp_len);
    uint32_t hash = 2166136261u;
    for (DWORD i = 0; i < comp_len; ++i) {
        hash ^= static_cast<uint8_t>(comp[i]);
        hash *= 16777619u;
    }
    out_hw_bytes[0] = static_cast<char>(0x02);
    out_hw_bytes[1] = static_cast<char>((hash >> 24) & 0xFF);
    out_hw_bytes[2] = static_cast<char>((hash >> 16) & 0xFF);
    out_hw_bytes[3] = static_cast<char>((hash >> 8) & 0xFF);
    out_hw_bytes[4] = static_cast<char>(hash & 0xFF);
    out_hw_bytes[5] = static_cast<char>(0x42);

    char mac_str[32]{};
    std::snprintf(mac_str, sizeof(mac_str), "%02X:%02X:%02X:%02X:%02X:%02X",
                  static_cast<unsigned char>(out_hw_bytes[0]),
                  static_cast<unsigned char>(out_hw_bytes[1]),
                  static_cast<unsigned char>(out_hw_bytes[2]),
                  static_cast<unsigned char>(out_hw_bytes[3]),
                  static_cast<unsigned char>(out_hw_bytes[4]),
                  static_cast<unsigned char>(out_hw_bytes[5]));
    return mac_str;
}

std::string GetKeyFilePath() {
    char appdata[MAX_PATH]{};
    DWORD len = GetEnvironmentVariableA("LOCALAPPDATA", appdata, MAX_PATH);
    if (len > 0 && len < MAX_PATH) {
        std::string dir = std::string(appdata) + "\\BlankCast";
        CreateDirectoryA(dir.c_str(), nullptr);
        return dir + "\\airplay_device.key";
    }
    return "blankcast_device.key";
}

// --- UxPlay RAOP C callbacks ---

extern "C" void cb_raop_log(void* cls, int level, const char* msg) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!msg) return;
    if (level <= 6) {
        EmitLog(engine, level, msg);
        return;
    }
    if (level == 7 && !std::strstr(msg, "/feedback") &&
        (std::strstr(msg, "Handling request") ||
         std::strstr(msg, "SETUP") ||
         std::strstr(msg, "type =") ||
         std::strstr(msg, "raop_rtp_mirror") ||
         std::strstr(msg, "width_source"))) {
        EmitLog(engine, 6, msg);
    }
}

extern "C" void cb_conn_init(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return;
    int32_t count = engine->open_connections.fetch_add(1) + 1;
    if (count == 1) {
        AcquireActiveSessionPerformance(engine);
        std::string dev;
        {
            std::lock_guard<std::mutex> lock(engine->state_mutex);
            dev = engine->connected_device_name;
        }
        EmitState(engine, BC_STATE_CONNECTING, dev.c_str(), "AirPlay session initialized");
    }
}

extern "C" void cb_conn_destroy(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return;
    int32_t prev = engine->open_connections.fetch_sub(1);
    if (prev <= 1) {
        engine->open_connections.store(0);
        {
            std::lock_guard<std::mutex> lock(engine->state_mutex);
            engine->remote_clock_offset = 0;
            engine->connected_device_name.clear();
        }
        engine->video.StopPipeline();
        engine->audio.StopPipeline();
        ReleaseActiveSessionPerformance(engine);
        if (engine->running.load()) {
            EmitState(engine, BC_STATE_IDLE, "", "Client disconnected");
        }
    }
}

extern "C" void cb_conn_reset(void* cls, int reason) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return;
    char buf[128];
    std::snprintf(buf, sizeof(buf), "Connection reset (reason=%d)", reason);
    EmitLog(engine, 1, buf);
    engine->video.Flush();
    engine->audio.Flush();
}

extern "C" void cb_report_client_request(void* cls, char* deviceid, char* model, char* name, bool* admit) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (admit) *admit = true;
    if (!engine) return;
    {
        std::lock_guard<std::mutex> lock(engine->state_mutex);
        engine->connected_device_name = (name && *name) ? name : ((model && *model) ? model : "iPhone");
    }
    char buf[256];
    std::snprintf(buf, sizeof(buf), "Client request: %s (%s) [%s]",
                  name ? name : "unknown",
                  model ? model : "unknown",
                  deviceid ? deviceid : "no-id");
    EmitLog(engine, 2, buf);
}

extern "C" int cb_video_set_codec_and_size(void* cls,
                                           video_codec_t codec,
                                           unsigned short width_source,
                                           unsigned short height_source,
                                           unsigned short /*x_offset*/,
                                           unsigned short /*y_offset*/,
                                           unsigned short width,
                                           unsigned short height) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return 0;

    bc_video_codec_t bc_codec = BC_CODEC_H264;
    if (codec == VIDEO_CODEC_H265) bc_codec = BC_CODEC_H265;

    if (!engine->video.StartCodec(bc_codec, width, height, width_source, height_source)) {
        EmitLog(engine, 0, "Failed to initialize video renderer pipeline");
        return -1;
    }

    char vfmt_log[160];
    std::snprintf(vfmt_log, sizeof(vfmt_log), "Video stream started: %s %ux%u (source %ux%u)",
                  (bc_codec == BC_CODEC_H265) ? "H.265" : "H.264",
                  width, height, width_source, height_source);
    EmitLog(engine, 2, vfmt_log);

    if (engine->callbacks.on_video_format_changed) {
        bc_video_format_t fmt{};
        fmt.width = width;
        fmt.height = height;
        fmt.source_width = width_source;
        fmt.source_height = height_source;
        fmt.rotation_degrees = (width > height) ? 90 : 0;
        fmt.codec = bc_codec;
        engine->callbacks.on_video_format_changed(engine->callbacks.user_data, &fmt);
    }

    std::string dev;
    {
        std::lock_guard<std::mutex> lock(engine->state_mutex);
        dev = engine->connected_device_name;
    }
    EmitState(engine,
              engine->audio_only.load() ? BC_STATE_AUDIO_ONLY : BC_STATE_MIRRORING,
              dev.c_str(),
              (bc_codec == BC_CODEC_H265) ? "HEVC active" : "H.264 active");
    return 0;
}

extern "C" void cb_video_process(void* cls, raop_ntp_t* /*ntp*/, video_decode_struct* data) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine || !data || !data->data || data->data_len <= 0) return;

    uint64_t pts_ns = data->ntp_time_remote;
    {
        std::lock_guard<std::mutex> lock(engine->state_mutex);
        if (engine->remote_clock_offset == 0) {
            uint64_t local_time = data->ntp_time_local ? data->ntp_time_local : get_local_time();
            engine->remote_clock_offset = local_time - data->ntp_time_remote;
        }
        pts_ns = data->ntp_time_remote + engine->remote_clock_offset;
    }

    engine->video.PushNalUnit(data->data, data->data_len, data->is_h265, pts_ns);
}

extern "C" void cb_audio_get_format(void* cls,
                                    unsigned char* ct,
                                    unsigned short* spf,
                                    bool* usingScreen,
                                    bool* isMedia,
                                    uint64_t* audioFormat) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine || !ct) return;

    const bool screen_active = (usingScreen && *usingScreen);
    char msg[160];
    std::snprintf(msg, sizeof(msg),
                  "Audio format negotiated: ct=%u spf=%u usingScreen=%d isMedia=%d fmt=0x%llx",
                  *ct,
                  spf ? *spf : 0,
                  screen_active ? 1 : 0,
                  (isMedia && *isMedia) ? 1 : 0,
                  audioFormat ? static_cast<unsigned long long>(*audioFormat) : 0ULL);
    EmitLog(engine, 2, msg);

    engine->audio.StartFormat(*ct);

    if (!screen_active && engine->state.load(std::memory_order_acquire) != BC_STATE_MIRRORING) {
        std::string dev;
        {
            std::lock_guard<std::mutex> lock(engine->state_mutex);
            dev = engine->connected_device_name;
        }
        EmitState(engine, BC_STATE_AUDIO_ONLY, dev.c_str(), "AirPlay Audio streaming");
    }
}

extern "C" void cb_audio_process(void* cls, raop_ntp_t* /*ntp*/, audio_decode_struct* data) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine || !data || !data->data || data->data_len <= 0) return;

    uint64_t pts_ns = data->ntp_time_remote;
    {
        std::lock_guard<std::mutex> lock(engine->state_mutex);
        if (engine->remote_clock_offset == 0) {
            uint64_t local_time = data->ntp_time_local ? data->ntp_time_local : get_local_time();
            engine->remote_clock_offset = local_time - data->ntp_time_remote;
        }
        pts_ns = data->ntp_time_remote + engine->remote_clock_offset;
    }

    engine->audio.PushAudioPacket(data->data, data->data_len, data->ct, pts_ns);
}

extern "C" void cb_video_flush(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine) engine->video.Flush();
}

extern "C" void cb_audio_flush(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine) engine->audio.Flush();
}

extern "C" void cb_video_reset(void* cls, reset_type_t /*type*/) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine) engine->video.StopPipeline();
}

extern "C" void cb_audio_set_volume(void* cls, float volume) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return;
    engine->client_volume_db = static_cast<double>(volume);
    // AirPlay volume is dB in [-30, 0] or -144 for mute
    double frac = 1.0;
    if (volume <= -144.0f || volume <= -30.0f) {
        frac = 0.0;
    } else if (volume >= 0.0f) {
        frac = 1.0;
    } else {
        frac = std::pow(10.0, static_cast<double>(volume) / 20.0);
        if (frac < 0.0) frac = 0.0;
        if (frac > 1.0) frac = 1.0;
    }
    engine->audio.SetVolume(frac);
}

extern "C" double cb_audio_set_client_volume(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    return engine ? engine->client_volume_db : 0.0;
}

extern "C" void cb_conn_feedback(void* /*cls*/) {
}

extern "C" void cb_video_pause(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine) engine->video.Pause();
}

extern "C" void cb_video_resume(void* cls) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine) engine->video.Resume();
}

extern "C" void cb_audio_set_metadata(void* /*cls*/, const void* /*buffer*/, int /*buflen*/) {
}

extern "C" void cb_audio_set_coverart(void* /*cls*/, const void* /*buffer*/, int /*buflen*/) {
}

extern "C" void cb_audio_stop_coverart_rendering(void* /*cls*/) {
}

extern "C" void cb_audio_remote_control_id(void* /*cls*/, const char* /*dacp_id*/, const char* /*active_remote_header*/) {
}

extern "C" void cb_audio_set_progress(void* /*cls*/, uint32_t* /*start*/, uint32_t* /*curr*/, uint32_t* /*end*/) {
}

extern "C" void cb_export_dacp(void* /*cls*/, const char* /*active_remote*/, const char* /*dacp_id*/) {
}

extern "C" void cb_on_video_play(void* /*cls*/, const char* /*location*/, const float /*start_position*/) {
}

extern "C" void cb_on_video_scrub(void* /*cls*/, const float /*position*/) {
}

extern "C" void cb_on_video_rate(void* /*cls*/, const float /*rate*/) {
}

extern "C" void cb_on_video_stop(void* /*cls*/) {
}

extern "C" void cb_on_video_acquire_playback_info(void* /*cls*/, playback_info_t* playback_video) {
    if (playback_video) {
        std::memset(playback_video, 0, sizeof(*playback_video));
    }
}

extern "C" float cb_on_video_playlist_remove(void* /*cls*/) {
    return 0.0f;
}

extern "C" void cb_get_custom_profile(void* /*cls*/, const char** custom_profile) {
    if (custom_profile) *custom_profile = nullptr;
}

extern "C" void cb_mirror_video_running(void* cls, bool is_running) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!engine) return;
    std::string dev;
    {
        std::lock_guard<std::mutex> lock(engine->state_mutex);
        dev = engine->connected_device_name;
    }
    if (is_running) {
        EmitLog(engine, 2, "Mirroring RTP receiver thread started");
        EmitState(engine,
                  engine->audio_only.load() ? BC_STATE_AUDIO_ONLY : BC_STATE_MIRRORING,
                  dev.c_str(),
                  "Mirroring stream running");
    }
}

extern "C" void cb_display_pin(void* cls, char* pin) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (engine && engine->callbacks.on_pin_required && pin) {
        engine->callbacks.on_pin_required(engine->callbacks.user_data, pin);
    }
}

extern "C" const char* cb_passwd(void* cls, int* len) {
    auto* engine = static_cast<bc_engine_t*>(cls);
    if (!len) return nullptr;
    if (engine && !engine->pin_code.empty()) {
        *len = -2; // UxPlay PIN mode
    } else {
        *len = 0;  // Open AirPlay receiver
    }
    return nullptr;
}

extern "C" void cb_register_client(void* /*cls*/, const char* /*device_id*/, const char* /*pk_str*/, const char* /*name*/) {
}

extern "C" bool cb_check_register(void* /*cls*/, const char* /*pk_str*/) {
    return true;
}

} // namespace

extern "C" {

BC_API bc_engine_t* BC_CALL bc_engine_create(const bc_config_t* config, const bc_callbacks_t* callbacks) {
    if (!config || config->abi_version != BC_ABI_VERSION) {
        return nullptr;
    }

    WSADATA wsa{};
    WSAStartup(MAKEWORD(2, 2), &wsa);
    EnsureGStreamerInitialized();
    ntp_global_init();

    auto* engine = new bc_engine_t();
    engine->config = *config;
    if (config->server_name && *config->server_name) {
        engine->server_name = config->server_name;
    }
    if (config->pin_code && *config->pin_code) {
        engine->pin_code = config->pin_code;
    }
    engine->config.server_name = engine->server_name.c_str();
    engine->config.pin_code = engine->pin_code.empty() ? nullptr : engine->pin_code.c_str();

    if (callbacks) {
        engine->callbacks = *callbacks;
    }

    engine->video.Initialize(engine->config, engine->callbacks.on_log, engine->callbacks.user_data);
    engine->audio.Initialize(engine->config, engine->callbacks.on_log, engine->callbacks.user_data);
    return engine;
}

BC_API int32_t BC_CALL bc_engine_start(bc_engine_t* engine) {
    if (!engine) return -1;
    if (engine->running.load()) return 0;

    engine->stop_requested.store(false);

    // Start dedicated GLib main loop thread for GStreamer bus watches
    engine->glib_loop = g_main_loop_new(nullptr, FALSE);
    engine->glib_thread = std::thread([engine]() {
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
        if (engine->glib_loop) {
            g_main_loop_run(engine->glib_loop);
        }
    });

    raop_callbacks_t cbs{};
    std::memset(&cbs, 0, sizeof(cbs));
    cbs.cls = engine;
    cbs.audio_process = cb_audio_process;
    cbs.video_process = cb_video_process;
    cbs.video_pause = cb_video_pause;
    cbs.video_resume = cb_video_resume;
    cbs.conn_feedback = cb_conn_feedback;
    cbs.conn_reset = cb_conn_reset;
    cbs.video_reset = cb_video_reset;
    cbs.video_set_codec_and_size = cb_video_set_codec_and_size;
    cbs.conn_init = cb_conn_init;
    cbs.conn_destroy = cb_conn_destroy;
    cbs.audio_flush = cb_audio_flush;
    cbs.video_flush = cb_video_flush;
    cbs.audio_set_client_volume = cb_audio_set_client_volume;
    cbs.audio_set_volume = cb_audio_set_volume;
    cbs.audio_set_metadata = cb_audio_set_metadata;
    cbs.audio_set_coverart = cb_audio_set_coverart;
    cbs.audio_stop_coverart_rendering = cb_audio_stop_coverart_rendering;
    cbs.audio_remote_control_id = cb_audio_remote_control_id;
    cbs.audio_set_progress = cb_audio_set_progress;
    cbs.audio_get_format = cb_audio_get_format;
    cbs.mirror_video_running = cb_mirror_video_running;
    cbs.report_client_request = cb_report_client_request;
    cbs.display_pin = cb_display_pin;
    cbs.register_client = cb_register_client;
    cbs.check_register = cb_check_register;
    cbs.passwd = cb_passwd;
    cbs.export_dacp = cb_export_dacp;
    cbs.on_video_play = cb_on_video_play;
    cbs.on_video_scrub = cb_on_video_scrub;
    cbs.on_video_rate = cb_on_video_rate;
    cbs.on_video_stop = cb_on_video_stop;
    cbs.on_video_acquire_playback_info = cb_on_video_acquire_playback_info;
    cbs.on_video_playlist_remove = cb_on_video_playlist_remove;
    cbs.get_custom_profile = cb_get_custom_profile;

    engine->raop = raop_init(&cbs);
    if (!engine->raop) {
        EmitState(engine, BC_STATE_ERROR, "", "raop_init failed");
        bc_engine_stop(engine);
        return -2;
    }

    raop_set_log_callback(engine->raop, cb_raop_log, engine);
    raop_set_log_level(engine->raop, 7); // LOGGER_DEBUG filtered in cb_raop_log

    std::vector<char> hw_addr;
    std::string mac_str = FindHardwareMacAddress(hw_addr);
    std::string keyfile = GetKeyFilePath();

    if (raop_init2(engine->raop, /*nohold=*/1, mac_str.c_str(), keyfile.c_str()) != 0) {
        EmitState(engine, BC_STATE_ERROR, "", "raop_init2 failed");
        bc_engine_stop(engine);
        return -3;
    }

    int32_t req_w = engine->config.max_width;
    int32_t req_h = engine->config.max_height;
    if (req_w <= 0 || req_h <= 0) {
        if (engine->config.h265_enabled) {
            req_w = 3840;
            req_h = 2160;
        } else {
            req_w = 2560;
            req_h = 1440;
        }
    }
    const int32_t fps = (engine->config.target_fps == 30) ? 30 : 60;

    raop_set_plist(engine->raop, "width", req_w);
    raop_set_plist(engine->raop, "height", req_h);
    raop_set_plist(engine->raop, "refreshRate", fps);
    raop_set_plist(engine->raop, "maxFPS", fps);
    raop_set_plist(engine->raop, "overscanned", 0);

    const unsigned char pin_pw = engine->pin_code.empty() ? 0 : 1;
    if (pin_pw == 1) {
        int pin_val = std::atoi(engine->pin_code.c_str());
        raop_set_plist(engine->raop, "pin", pin_val);
    }

    uint16_t raop_port = engine->config.raop_port;
    uint16_t airplay_port = engine->config.airplay_port;
    if (raop_port == 0) {
        raop_port = 7000;
    }

    int httpd_rc = raop_start_httpd(engine->raop, &raop_port);
    if (httpd_rc < 0) {
        // Retry with OS-assigned ephemeral port
        raop_port = 0;
        httpd_rc = raop_start_httpd(engine->raop, &raop_port);
        if (httpd_rc <= 0) {
            EmitState(engine, BC_STATE_ERROR, "", "raop_start_httpd failed");
            bc_engine_stop(engine);
            return -4;
        }
    }
    raop_set_port(engine->raop, raop_port);
    if (airplay_port == 0) {
        airplay_port = raop_port;
    }

    int dnssd_err = 0;
    engine->dnssd = dnssd_init(
        engine->server_name.c_str(),
        static_cast<int>(engine->server_name.size()),
        hw_addr.data(),
        static_cast<int>(hw_addr.size()),
        pin_pw,
        &dnssd_err);

    if (!engine->dnssd || dnssd_err != 0) {
        EmitState(engine, BC_STATE_ERROR, "", "dnssd_init failed");
        bc_engine_stop(engine);
        return -5;
    }

    dnssd_set_airplay_features(engine->dnssd, 0, 0);
    dnssd_set_airplay_features(engine->dnssd, 4, 0);
    dnssd_set_airplay_features(engine->dnssd, 42, engine->config.h265_enabled ? 1 : 0);

    raop_set_dnssd(engine->raop, engine->dnssd);

    if (dnssd_register_raop(engine->dnssd, raop_port) != 0) {
        EmitLog(engine, 1, "Warning: dnssd_register_raop returned non-zero");
    }
    if (dnssd_register_airplay(engine->dnssd, airplay_port) != 0) {
        EmitLog(engine, 1, "Warning: dnssd_register_airplay returned non-zero");
    }

    engine->running.store(true);

    // Start fd polling thread only if active DNS-SD backend (Bonjour) exposes socket FDs
    if (dnssd_get_service_fd(engine->dnssd, DNSSD_SERVICE_RAOP) >= 0 ||
        dnssd_get_service_fd(engine->dnssd, DNSSD_SERVICE_AIRPLAY) >= 0) {
        engine->dnssd_poll_thread = std::thread([engine]() {
            while (!engine->stop_requested.load()) {
                if (engine->dnssd) {
                    const int fd_raop = dnssd_get_service_fd(engine->dnssd, DNSSD_SERVICE_RAOP);
                    const int fd_ap = dnssd_get_service_fd(engine->dnssd, DNSSD_SERVICE_AIRPLAY);
                    if (fd_raop < 0 && fd_ap < 0) {
                        Sleep(250);
                        continue;
                    }
                    fd_set readfds;
                    FD_ZERO(&readfds);
                    int maxfd = 0;
                    if (fd_raop >= 0) {
                        FD_SET(static_cast<SOCKET>(fd_raop), &readfds);
                        if (fd_raop > maxfd) maxfd = fd_raop;
                    }
                    if (fd_ap >= 0) {
                        FD_SET(static_cast<SOCKET>(fd_ap), &readfds);
                        if (fd_ap > maxfd) maxfd = fd_ap;
                    }
                    timeval tv{0, 200000};
                    int sel = select(maxfd + 1, &readfds, nullptr, nullptr, &tv);
                    if (sel > 0) {
                        if (fd_raop >= 0 && FD_ISSET(static_cast<SOCKET>(fd_raop), &readfds)) {
                            dnssd_process_service(engine->dnssd, DNSSD_SERVICE_RAOP);
                        }
                        if (fd_ap >= 0 && FD_ISSET(static_cast<SOCKET>(fd_ap), &readfds)) {
                            dnssd_process_service(engine->dnssd, DNSSD_SERVICE_AIRPLAY);
                        }
                    }
                } else {
                    Sleep(200);
                }
            }
        });
    }

    char info[192];
    std::snprintf(info, sizeof(info), "Advertising '%s' on RAOP:%u AirPlay:%u via %s",
                  engine->server_name.c_str(),
                  raop_port,
                  airplay_port,
                  bc_dnssd_active_backend_name(engine->dnssd));
    EmitLog(engine, 2, info);
    EmitState(engine, BC_STATE_IDLE, "", info);
    return 0;
}

BC_API void BC_CALL bc_engine_stop(bc_engine_t* engine) {
    if (!engine) return;
    engine->stop_requested.store(true);
    engine->running.store(false);

    if (engine->dnssd_poll_thread.joinable()) {
        engine->dnssd_poll_thread.join();
    }

    if (engine->dnssd) {
        dnssd_unregister_raop(engine->dnssd);
        dnssd_unregister_airplay(engine->dnssd);
    }
    if (engine->raop) {
        raop_stop_httpd(engine->raop);
        raop_destroy(engine->raop);
        engine->raop = nullptr;
    }
    if (engine->dnssd) {
        dnssd_destroy(engine->dnssd);
        engine->dnssd = nullptr;
    }

    engine->video.Shutdown();
    engine->audio.Shutdown();
    ReleaseActiveSessionPerformance(engine);

    if (engine->glib_loop) {
        g_main_loop_quit(engine->glib_loop);
    }
    if (engine->glib_thread.joinable()) {
        engine->glib_thread.join();
    }
    if (engine->glib_loop) {
        g_main_loop_unref(engine->glib_loop);
        engine->glib_loop = nullptr;
    }

    EmitState(engine, BC_STATE_STOPPED, "", "Engine stopped");
}

BC_API void BC_CALL bc_engine_destroy(bc_engine_t* engine) {
    if (!engine) return;
    bc_engine_stop(engine);
    delete engine;
}

BC_API void BC_CALL bc_engine_set_window_handle(bc_engine_t* engine, uintptr_t hwnd) {
    if (!engine) return;
    engine->config.window_handle = hwnd;
    engine->video.SetWindowHandle(hwnd);
}

BC_API void BC_CALL bc_engine_set_aspect_mode(bc_engine_t* engine, bc_aspect_mode_t mode) {
    if (!engine) return;
    engine->video.SetAspectMode(mode);
}

BC_API void BC_CALL bc_engine_set_audio_only(bc_engine_t* engine, bool audio_only) {
    if (!engine) return;
    engine->audio_only.store(audio_only);
    engine->video.SetAudioOnly(audio_only);
    if (engine->open_connections.load() > 0) {
        std::string dev;
        {
            std::lock_guard<std::mutex> lock(engine->state_mutex);
            dev = engine->connected_device_name;
        }
        EmitState(engine,
                  audio_only ? BC_STATE_AUDIO_ONLY : BC_STATE_MIRRORING,
                  dev.c_str(),
                  audio_only ? "Audio-only OLED clock mode" : "Mirroring resumed");
    }
}

BC_API void BC_CALL bc_engine_set_volume(bc_engine_t* engine, double volume_0_to_1) {
    if (!engine) return;
    engine->audio.SetVolume(volume_0_to_1);
}

BC_API void BC_CALL bc_engine_set_audio_offset_ms(bc_engine_t* engine, int32_t offset_ms) {
    if (!engine) return;
    const int32_t clamped = std::clamp(offset_ms, -250, 250);
    engine->audio_offset_ms.store(clamped, std::memory_order_release);
    if (clamped >= 0) {
        engine->audio.SetAudioDelayMs(clamped);
        engine->video.SetVideoDelayMs(0);
        if (engine->raop) {
            raop_set_plist(engine->raop, "audio_delay_micros", clamped * 1000);
        }
    } else {
        engine->audio.SetAudioDelayMs(0);
        engine->video.SetVideoDelayMs(-clamped);
        if (engine->raop) {
            raop_set_plist(engine->raop, "audio_delay_micros", 0);
        }
    }
}

BC_API int32_t BC_CALL bc_engine_save_screenshot_png(bc_engine_t* engine, const char* output_path_utf8) {
    if (!engine || !output_path_utf8) return -1;
    return engine->video.SaveScreenshotPng(output_path_utf8);
}

BC_API void BC_CALL bc_engine_disconnect_client(bc_engine_t* engine) {
    if (!engine || !engine->raop) return;
    raop_remove_known_connections(engine->raop);
    engine->video.StopPipeline();
    engine->audio.StopPipeline();
    ReleaseActiveSessionPerformance(engine);
    EmitState(engine, BC_STATE_IDLE, "", "Disconnected client");
}

BC_API void BC_CALL bc_engine_notify_window_resized(bc_engine_t* engine, int32_t width, int32_t height) {
    if (!engine) return;
    engine->video.NotifyWindowResized(width, height);
}

BC_API int32_t BC_CALL bc_engine_get_telemetry(bc_engine_t* engine, bc_telemetry_t* out_telemetry) {
    if (!engine || !out_telemetry) return -1;
    std::memset(out_telemetry, 0, sizeof(*out_telemetry));
    engine->video.FillTelemetry(*out_telemetry);
    std::string sink = engine->audio.ActiveSinkName();
    std::snprintf(out_telemetry->active_audio_sink, sizeof(out_telemetry->active_audio_sink), "%s", sink.c_str());
    return 0;
}

BC_API int32_t BC_CALL bc_probe_gstreamer_capabilities(char* out_json, int32_t capacity) {
    if (!out_json || capacity <= 0) return -1;
    EnsureGStreamerInitialized();

    const bool d3d11_dec_264 = blankcast::D3DVideoRenderer::HasElementFactory("d3d11h264dec");
    const bool d3d11_dec_265 = blankcast::D3DVideoRenderer::HasElementFactory("d3d11h265dec");
    const bool d3d11_sink = blankcast::D3DVideoRenderer::HasElementFactory("d3d11videosink");
    const bool d3d12_dec_264 = blankcast::D3DVideoRenderer::HasElementFactory("d3d12h264dec");
    const bool d3d12_dec_265 = blankcast::D3DVideoRenderer::HasElementFactory("d3d12h265dec");
    const bool d3d12_sink = blankcast::D3DVideoRenderer::HasElementFactory("d3d12videosink");
    const bool wasapi2 = blankcast::D3DVideoRenderer::HasElementFactory("wasapi2sink");
    const bool wasapi = blankcast::D3DVideoRenderer::HasElementFactory("wasapisink");
    const bool aac = blankcast::D3DVideoRenderer::HasElementFactory("avdec_aac");
    const bool alac = blankcast::D3DVideoRenderer::HasElementFactory("avdec_alac");
    const bool pngenc = blankcast::D3DVideoRenderer::HasElementFactory("pngenc");
    const bool d3d11dl = blankcast::D3DVideoRenderer::HasElementFactory("d3d11download");

    int written = std::snprintf(
        out_json,
        static_cast<size_t>(capacity),
        "{\"gst_init\":%s,\"d3d11h264dec\":%s,\"d3d11h265dec\":%s,\"d3d11videosink\":%s,"
        "\"d3d12h264dec\":%s,\"d3d12h265dec\":%s,\"d3d12videosink\":%s,"
        "\"wasapi2sink\":%s,\"wasapisink\":%s,\"avdec_aac\":%s,\"avdec_alac\":%s,"
        "\"pngenc\":%s,\"d3d11download\":%s}",
        g_gst_initialized ? "true" : "false",
        d3d11_dec_264 ? "true" : "false",
        d3d11_dec_265 ? "true" : "false",
        d3d11_sink ? "true" : "false",
        d3d12_dec_264 ? "true" : "false",
        d3d12_dec_265 ? "true" : "false",
        d3d12_sink ? "true" : "false",
        wasapi2 ? "true" : "false",
        wasapi ? "true" : "false",
        aac ? "true" : "false",
        alac ? "true" : "false",
        pngenc ? "true" : "false",
        d3d11dl ? "true" : "false");

    return (written > 0 && written < capacity) ? 0 : -2;
}

BC_API bool BC_CALL bc_nal_is_idr_frame(const uint8_t* data, int32_t len, bool is_h265) {
    return blankcast::D3DVideoRenderer::IsIdrOrParameterSet(data, len, is_h265);
}

} // extern "C"
