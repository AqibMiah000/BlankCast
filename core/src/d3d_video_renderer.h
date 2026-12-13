#pragma once

#include "uxplay_bridge.h"

#include <gst/gst.h>
#include <gst/app/gstappsrc.h>
#include <gst/video/videooverlay.h>

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>

namespace blankcast {

class D3DVideoRenderer {
public:
    D3DVideoRenderer() = default;
    ~D3DVideoRenderer();

    D3DVideoRenderer(const D3DVideoRenderer&) = delete;
    D3DVideoRenderer& operator=(const D3DVideoRenderer&) = delete;

    bool Initialize(const bc_config_t& config, bc_log_callback_t log_cb, void* log_user_data);
    void Shutdown();

    bool StartCodec(bc_video_codec_t codec,
                    int32_t width,
                    int32_t height,
                    int32_t source_width,
                    int32_t source_height);
    void StopPipeline();
    void Pause();
    void Resume();
    void Flush();

    bool PushNalUnit(const uint8_t* data,
                     int32_t len,
                     bool is_h265,
                     uint64_t pts_ns);

    void SetWindowHandle(uintptr_t hwnd);
    void NotifyWindowResized(int32_t width, int32_t height);
    void SetAspectMode(bc_aspect_mode_t mode);
    void SetAudioOnly(bool audio_only);
    void SetVideoDelayMs(int32_t delay_ms);
    int32_t SaveScreenshotPng(const char* output_path_utf8);

    void FillTelemetry(bc_telemetry_t& out) const;
    std::string ActiveDecoderName() const;

    static bool IsIdrOrParameterSet(const uint8_t* data, int32_t len, bool is_h265);
    static bool HasElementFactory(const char* factory_name);

private:
    struct SelectedPipelineElements {
        std::string parser;
        std::string decoder;
        std::string converter;
        std::string sink;
        bool        is_hardware = false;
    };

    SelectedPipelineElements SelectElements(bc_video_codec_t codec, bool force_software) const;
    bool BuildPipeline(bc_video_codec_t codec);
    bool BuildPipelineWithSelection(bc_video_codec_t codec, const SelectedPipelineElements& sel);
    void DestroyPipelineLocked();

    static GstBusSyncReply BusSyncHandler(GstBus* bus, GstMessage* message, gpointer user_data);
    static gboolean BusAsyncHandler(GstBus* bus, GstMessage* message, gpointer user_data);
    static void OnQueueOverrun(GstElement* queue, gpointer user_data);

    void Log(int32_t level, const char* fmt, ...) const;

    mutable std::mutex mutex_;
    bc_config_t config_{};
    bc_log_callback_t log_cb_ = nullptr;
    void* log_user_data_ = nullptr;

    GstElement* pipeline_ = nullptr;
    GstElement* appsrc_ = nullptr;
    GstElement* input_queue_ = nullptr;
    GstElement* queue_ = nullptr;
    GstElement* videosink_ = nullptr;
    GstBus* bus_ = nullptr;
    guint bus_watch_id_ = 0;

    bc_video_codec_t active_codec_ = BC_CODEC_UNKNOWN;
    std::string active_decoder_name_ = "none";
    uintptr_t window_handle_ = 0;
    bc_aspect_mode_t aspect_mode_ = BC_ASPECT_FIT;
    bool audio_only_ = false;
    int32_t video_delay_ms_ = 0;
    bool first_frame_pushed_ = false;
    uint64_t first_pts_ns_ = 0;

    std::atomic<bool> queue_overrun_{false};
    bool awaiting_idr_ = false;
    uint64_t awaiting_idr_since_ns_ = 0;
    uint64_t last_idr_request_ns_ = 0;

    std::atomic<uint64_t> frames_received_{0};
    std::atomic<uint64_t> frames_dropped_pruned_{0};
    std::atomic<uint64_t> idr_recovery_requests_{0};
    std::atomic<uint32_t> last_queue_depth_{0};

    // FPS estimator (sliding 1-second window)
    mutable std::mutex fps_mutex_;
    uint64_t fps_window_start_ns_ = 0;
    uint32_t fps_window_frames_ = 0;
    double estimated_fps_ = 0.0;
};

} // namespace blankcast
