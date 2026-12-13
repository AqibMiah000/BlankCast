#include "wasapi_audio_renderer.h"
#include "d3d_video_renderer.h"

#include <algorithm>
#include <cstdarg>
#include <cstdio>
#include <cstring>

namespace blankcast {

namespace {

// AirPlay RAOP audio compression types (ct) matching FDH2/UxPlay
constexpr uint8_t CT_LPCM    = 1;
constexpr uint8_t CT_ALAC    = 2;
constexpr uint8_t CT_AAC_LC  = 4;
constexpr uint8_t CT_AAC_ELD = 8;

const char* LpcmCaps =
    "audio/x-raw,rate=(int)44100,channels=(int)2,format=S16LE,layout=interleaved";
const char* AlacCaps =
    "audio/x-alac,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,"
    "codec_data=(buffer)00000024616c616300000000000001600010280a0e0200ff00000000000000000000ac44";
const char* AacLcCaps =
    "audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)1210";
const char* AacEldCaps =
    "audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)f8e85000";

} // namespace

WasapiAudioRenderer::~WasapiAudioRenderer() {
    Shutdown();
}

void WasapiAudioRenderer::Log(int32_t level, const char* fmt, ...) const {
    if (!log_cb_) return;
    char buf[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    log_cb_(log_user_data_, level, buf);
}

bool WasapiAudioRenderer::Initialize(const bc_config_t& config, bc_log_callback_t log_cb, void* log_user_data) {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = config;
    log_cb_ = log_cb;
    log_user_data_ = log_user_data;
    return true;
}

void WasapiAudioRenderer::Shutdown() {
    std::lock_guard<std::mutex> lock(mutex_);
    DestroyPipelineLocked();
}

std::string WasapiAudioRenderer::SelectAudioSink(std::string& out_sink_props) const {
    if (D3DVideoRenderer::HasElementFactory("wasapi2sink")) {
        out_sink_props = "low-latency=true sync=false";
        return "wasapi2sink";
    }
    if (D3DVideoRenderer::HasElementFactory("wasapisink")) {
        out_sink_props = "low-latency=true sync=false";
        return "wasapisink";
    }
    out_sink_props = "sync=false";
    return "autoaudiosink";
}

bool WasapiAudioRenderer::BuildPipeline(uint8_t compression_type) {
    DestroyPipelineLocked();

    const char* caps_str = nullptr;
    std::string decoder_chain;

    switch (compression_type) {
    case CT_LPCM:
        caps_str = LpcmCaps;
        decoder_chain = "";
        break;
    case CT_ALAC:
        caps_str = AlacCaps;
        decoder_chain = "avdec_alac ! ";
        break;
    case CT_AAC_LC:
        caps_str = AacLcCaps;
        decoder_chain = "avdec_aac ! ";
        break;
    case CT_AAC_ELD:
        caps_str = AacEldCaps;
        decoder_chain = "avdec_aac ! ";
        break;
    default:
        Log(1, "Unsupported AirPlay audio compression_type=%u; defaulting to AAC-LC", compression_type);
        caps_str = AacLcCaps;
        decoder_chain = "avdec_aac ! ";
        break;
    }

    std::string sink_props;
    std::string sink = SelectAudioSink(sink_props);

    std::string launch;
    launch.reserve(512);
    launch += "appsrc name=audio_source is-live=true format=time stream-type=0 do-timestamp=false ! ";
    launch += "queue name=audio_queue ! ";
    launch += decoder_chain;
    launch += "audioconvert ! audioresample quality=10 ! ";
    launch += "volume name=audio_volume ! ";
    launch += sink + " name=audio_sink " + sink_props;

    Log(2, "Creating WASAPI audio pipeline (ct=%u): %s", compression_type, launch.c_str());

    GError* error = nullptr;
    pipeline_ = gst_parse_launch(launch.c_str(), &error);
    if (error) {
        Log(0, "Audio gst_parse_launch error: %s", error->message);
        g_clear_error(&error);
    }
    if (!pipeline_) {
        return false;
    }

    GstClock* sys_clock = gst_system_clock_obtain();
    if (sys_clock) {
        g_object_set(sys_clock, "clock-type", GST_CLOCK_TYPE_REALTIME, nullptr);
        gst_pipeline_use_clock(GST_PIPELINE(pipeline_), sys_clock);
        gst_object_unref(sys_clock);
    }

    appsrc_ = gst_bin_get_by_name(GST_BIN(pipeline_), "audio_source");
    queue_ = gst_bin_get_by_name(GST_BIN(pipeline_), "audio_queue");
    volume_ = gst_bin_get_by_name(GST_BIN(pipeline_), "audio_volume");
    if (!appsrc_) {
        DestroyPipelineLocked();
        return false;
    }

    GstCaps* caps = gst_caps_from_string(caps_str);
    g_object_set(appsrc_, "caps", caps, nullptr);
    gst_caps_unref(caps);

    if (queue_ && audio_delay_ms_ > 0) {
        const guint64 min_time_ns = static_cast<guint64>(audio_delay_ms_) * 1000000ULL;
        g_object_set(queue_, "min-threshold-time", min_time_ns, nullptr);
    }

    if (volume_) {
        g_object_set(volume_, "volume", volume_level_, nullptr);
    }

    bus_ = gst_pipeline_get_bus(GST_PIPELINE(pipeline_));
    if (bus_) {
        bus_watch_id_ = gst_bus_add_watch(bus_, WasapiAudioRenderer::BusAsyncHandler, this);
    }

    active_ct_ = compression_type;
    active_sink_name_ = sink;
    first_packet_pushed_ = false;
    first_pts_ns_ = 0;

    GstStateChangeReturn ret = gst_element_set_state(pipeline_, GST_STATE_PLAYING);
    if (ret == GST_STATE_CHANGE_FAILURE) {
        Log(0, "Failed to set audio pipeline to PLAYING");
        DestroyPipelineLocked();
        return false;
    }

    return true;
}

void WasapiAudioRenderer::DestroyPipelineLocked() {
    if (bus_watch_id_ != 0) {
        g_source_remove(bus_watch_id_);
        bus_watch_id_ = 0;
    }
    if (bus_) {
        gst_object_unref(bus_);
        bus_ = nullptr;
    }
    if (pipeline_) {
        gst_element_set_state(pipeline_, GST_STATE_NULL);
        gst_object_unref(pipeline_);
        pipeline_ = nullptr;
    }
    if (appsrc_) {
        gst_object_unref(appsrc_);
        appsrc_ = nullptr;
    }
    if (queue_) {
        gst_object_unref(queue_);
        queue_ = nullptr;
    }
    if (volume_) {
        gst_object_unref(volume_);
        volume_ = nullptr;
    }

    active_ct_ = 0;
    first_packet_pushed_ = false;
    first_pts_ns_ = 0;
}

bool WasapiAudioRenderer::StartFormat(uint8_t compression_type) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!config_.audio_enabled) return true;
    if (pipeline_ && active_ct_ == compression_type) {
        gst_element_set_state(pipeline_, GST_STATE_PLAYING);
        return true;
    }
    return BuildPipeline(compression_type);
}

void WasapiAudioRenderer::StopPipeline() {
    std::lock_guard<std::mutex> lock(mutex_);
    DestroyPipelineLocked();
}

void WasapiAudioRenderer::Flush() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!pipeline_) return;
    gst_element_send_event(pipeline_, gst_event_new_flush_start());
    gst_element_send_event(pipeline_, gst_event_new_flush_stop(TRUE));
    first_packet_pushed_ = false;
}

bool WasapiAudioRenderer::PushAudioPacket(const uint8_t* data, int32_t len, uint8_t compression_type, uint64_t pts_ns) {
    if (!data || len <= 0) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    if (!config_.audio_enabled) return true;

    if (!pipeline_ || active_ct_ != compression_type) {
        if (!BuildPipeline(compression_type)) {
            return false;
        }
    }

    if (!first_packet_pushed_) {
        first_packet_pushed_ = true;
        first_pts_ns_ = pts_ns;
    }

    GstBuffer* buffer = gst_buffer_new_and_alloc(static_cast<gsize>(len));
    if (!buffer) return false;

    GstMapInfo map{};
    if (gst_buffer_map(buffer, &map, GST_MAP_WRITE)) {
        std::memcpy(map.data, data, static_cast<size_t>(len));
        gst_buffer_unmap(buffer, &map);
    }

    const GstClockTime rel_pts = (pts_ns >= first_pts_ns_)
        ? static_cast<GstClockTime>(pts_ns - first_pts_ns_)
        : GST_CLOCK_TIME_NONE;
    GST_BUFFER_PTS(buffer) = rel_pts;
    GST_BUFFER_DTS(buffer) = rel_pts;

    GstFlowReturn flow = gst_app_src_push_buffer(GST_APP_SRC(appsrc_), buffer);
    return (flow == GST_FLOW_OK || flow == GST_FLOW_FLUSHING);
}

void WasapiAudioRenderer::SetVolume(double volume_0_to_1) {
    std::lock_guard<std::mutex> lock(mutex_);
    volume_level_ = std::clamp(volume_0_to_1, 0.0, 1.0);
    if (volume_) {
        g_object_set(volume_, "volume", volume_level_, nullptr);
    }
}

void WasapiAudioRenderer::SetAudioDelayMs(int32_t delay_ms) {
    std::lock_guard<std::mutex> lock(mutex_);
    audio_delay_ms_ = std::clamp(delay_ms, 0, 250);
    if (queue_) {
        const guint64 min_time_ns = static_cast<guint64>(audio_delay_ms_) * 1000000ULL;
        g_object_set(queue_, "min-threshold-time", min_time_ns, nullptr);
    }
}

std::string WasapiAudioRenderer::ActiveSinkName() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return active_sink_name_;
}

gboolean WasapiAudioRenderer::BusAsyncHandler(GstBus* /*bus*/, GstMessage* message, gpointer user_data) {
    auto* self = static_cast<WasapiAudioRenderer*>(user_data);
    if (!self || !message) return TRUE;

    if (GST_MESSAGE_TYPE(message) == GST_MESSAGE_ERROR) {
        GError* err = nullptr;
        gchar* dbg = nullptr;
        gst_message_parse_error(message, &err, &dbg);
        self->Log(0, "Audio GStreamer error: %s", err ? err->message : "unknown");
        if (err) g_error_free(err);
        if (dbg) g_free(dbg);
    }
    return TRUE;
}

} // namespace blankcast
