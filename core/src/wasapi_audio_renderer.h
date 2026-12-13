#pragma once

#include "uxplay_bridge.h"

#include <gst/gst.h>
#include <gst/app/gstappsrc.h>

#include <cstdint>
#include <mutex>
#include <string>

namespace blankcast {

class WasapiAudioRenderer {
public:
    WasapiAudioRenderer() = default;
    ~WasapiAudioRenderer();

    WasapiAudioRenderer(const WasapiAudioRenderer&) = delete;
    WasapiAudioRenderer& operator=(const WasapiAudioRenderer&) = delete;

    bool Initialize(const bc_config_t& config, bc_log_callback_t log_cb, void* log_user_data);
    void Shutdown();

    bool StartFormat(uint8_t compression_type);
    void StopPipeline();
    void Flush();

    bool PushAudioPacket(const uint8_t* data, int32_t len, uint8_t compression_type, uint64_t pts_ns);
    void SetVolume(double volume_0_to_1);
    void SetAudioDelayMs(int32_t delay_ms);
    std::string ActiveSinkName() const;

private:
    bool BuildPipeline(uint8_t compression_type);
    void DestroyPipelineLocked();
    std::string SelectAudioSink(std::string& out_sink_props) const;
    void Log(int32_t level, const char* fmt, ...) const;

    static gboolean BusAsyncHandler(GstBus* bus, GstMessage* message, gpointer user_data);

    mutable std::mutex mutex_;
    bc_config_t config_{};
    bc_log_callback_t log_cb_ = nullptr;
    void* log_user_data_ = nullptr;

    GstElement* pipeline_ = nullptr;
    GstElement* appsrc_ = nullptr;
    GstElement* queue_ = nullptr;
    GstElement* volume_ = nullptr;
    GstBus* bus_ = nullptr;
    guint bus_watch_id_ = 0;

    uint8_t active_ct_ = 0;
    std::string active_sink_name_ = "none";
    double volume_level_ = 1.0;
    int32_t audio_delay_ms_ = 0;
    bool first_packet_pushed_ = false;
    uint64_t first_pts_ns_ = 0;
};

} // namespace blankcast
