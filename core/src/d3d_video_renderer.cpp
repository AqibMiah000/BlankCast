#include "d3d_video_renderer.h"

#include <gst/app/gstappsink.h>
#include <gst/video/video.h>
#include <windows.h>

#include <algorithm>
#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <cstring>

namespace blankcast {

namespace {

uint64_t SteadyNowNs() {
    return static_cast<uint64_t>(
        std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::steady_clock::now().time_since_epoch())
            .count());
}

const char* H264ByteStreamCaps = "video/x-h264,stream-format=(string)byte-stream,alignment=(string)au";
const char* H265ByteStreamCaps = "video/x-h265,stream-format=(string)byte-stream,alignment=(string)au";

} // namespace

D3DVideoRenderer::~D3DVideoRenderer() {
    Shutdown();
}

void D3DVideoRenderer::Log(int32_t level, const char* fmt, ...) const {
    if (!log_cb_) return;
    char buf[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    log_cb_(log_user_data_, level, buf);
}

bool D3DVideoRenderer::HasElementFactory(const char* factory_name) {
    if (!factory_name || !*factory_name) return false;
    GstElementFactory* factory = gst_element_factory_find(factory_name);
    if (!factory) return false;
    gst_object_unref(factory);
    return true;
}

bool D3DVideoRenderer::IsIdrOrParameterSet(const uint8_t* data, int32_t len, bool is_h265) {
    if (!data || len < 4) return false;

    int32_t i = 0;
    while (i + 3 < len) {
        int32_t start_code_len = 0;
        if (data[i] == 0x00 && data[i + 1] == 0x00 && data[i + 2] == 0x01) {
            start_code_len = 3;
        } else if (i + 4 < len && data[i] == 0x00 && data[i + 1] == 0x00 &&
                   data[i + 2] == 0x00 && data[i + 3] == 0x01) {
            start_code_len = 4;
        }

        if (start_code_len > 0) {
            int32_t nal_offset = i + start_code_len;
            if (nal_offset < len) {
                uint8_t header = data[nal_offset];
                if (!is_h265) {
                    uint8_t nal_type = header & 0x1Fu;
                    // 5 = IDR slice, 7 = SPS, 8 = PPS
                    if (nal_type == 5 || nal_type == 7 || nal_type == 8) {
                        return true;
                    }
                } else {
                    uint8_t nal_type = static_cast<uint8_t>((header >> 1) & 0x3Fu);
                    // 19 = IDR_W_RADL, 20 = IDR_N_LP, 21 = CRA_NUT, 32 = VPS, 33 = SPS, 34 = PPS
                    if (nal_type == 19 || nal_type == 20 || nal_type == 21 ||
                        nal_type == 32 || nal_type == 33 || nal_type == 34) {
                        return true;
                    }
                }
            }
            i += start_code_len + 1;
        } else {
            ++i;
        }
    }
    return false;
}

bool D3DVideoRenderer::Initialize(const bc_config_t& config, bc_log_callback_t log_cb, void* log_user_data) {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = config;
    log_cb_ = log_cb;
    log_user_data_ = log_user_data;
    window_handle_ = config.window_handle;
    return true;
}

void D3DVideoRenderer::Shutdown() {
    std::lock_guard<std::mutex> lock(mutex_);
    DestroyPipelineLocked();
}

D3DVideoRenderer::SelectedPipelineElements D3DVideoRenderer::SelectElements(bc_video_codec_t codec, bool force_software) const {
    SelectedPipelineElements sel{};
    const bool is_h265 = (codec == BC_CODEC_H265);
    sel.parser = is_h265 ? "h265parse" : "h264parse";

    const char* d3d12_dec = is_h265 ? "d3d12h265dec" : "d3d12h264dec";
    const char* d3d11_dec = is_h265 ? "d3d11h265dec" : "d3d11h264dec";
    const char* sw_dec    = is_h265 ? "avdec_h265"   : "avdec_h264";

    const bool has_d3d12_sink = HasElementFactory("d3d12videosink");
    const bool has_d3d11_sink = HasElementFactory("d3d11videosink");

    if (!force_software) {
        if (config_.decoder_pref == BC_DECODER_D3D12 && HasElementFactory(d3d12_dec) && (has_d3d12_sink || has_d3d11_sink)) {
            sel.decoder = d3d12_dec;
            sel.sink = has_d3d12_sink ? "d3d12videosink" : "d3d11videosink";
            sel.is_hardware = true;
            return sel;
        }

        if ((config_.decoder_pref == BC_DECODER_D3D11 || config_.decoder_pref == BC_DECODER_AUTO ||
             config_.decoder_pref == BC_DECODER_D3D12) &&
            HasElementFactory(d3d11_dec) && has_d3d11_sink) {
            sel.decoder = d3d11_dec;
            sel.sink = "d3d11videosink";
            sel.is_hardware = true;
            return sel;
        }
    }

    // Software decode fallback (still renders via Direct3D swapchain if available)
    sel.decoder = HasElementFactory(sw_dec) ? sw_dec : (is_h265 ? "avdec_h265" : "avdec_h264");
    sel.converter = "videoconvert";
    sel.sink = has_d3d11_sink ? "d3d11videosink" : "autovideosink";
    sel.is_hardware = false;
    return sel;
}

bool D3DVideoRenderer::BuildPipeline(bc_video_codec_t codec) {
    const SelectedPipelineElements primary = SelectElements(codec, false);
    if (BuildPipelineWithSelection(codec, primary)) {
        return true;
    }

    if (primary.is_hardware) {
        Log(1, "Hardware D3D pipeline failed to start; falling back to software decode + d3d11videosink");
        const SelectedPipelineElements fallback = SelectElements(codec, true);
        return BuildPipelineWithSelection(codec, fallback);
    }
    return false;
}

bool D3DVideoRenderer::BuildPipelineWithSelection(bc_video_codec_t codec, const SelectedPipelineElements& sel) {
    DestroyPipelineLocked();

    const bool is_h265 = (codec == BC_CODEC_H265);
    const char* caps_str = is_h265 ? H265ByteStreamCaps : H264ByteStreamCaps;

    // Zero-copy Direct3D pipeline: keep compressed NALs intact into the decoder DPB,
    // and place the bounded 2-frame leaky queue post-decode on D3D11Memory frames.
    std::string launch;
    launch.reserve(640);
    launch += "appsrc name=video_source is-live=true format=time stream-type=0 do-timestamp=false ! ";
    launch += "queue name=input_queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! ";
    launch += sel.parser + " ! ";
    launch += sel.decoder + " ! ";
    if (!sel.converter.empty()) {
        launch += sel.converter + " ! ";
    }
    launch += "queue name=video_queue max-size-buffers=2 max-size-bytes=0 max-size-time=0 leaky=downstream ! ";
    launch += sel.sink + " name=video_sink ";
    if (config_.low_latency_mode) {
        launch += "sync=false async=false qos=false enable-last-sample=true ";
    } else {
        launch += "sync=true async=false max-lateness=16000000 qos=false enable-last-sample=true ";
    }
    launch += (aspect_mode_ == BC_ASPECT_FIT) ? "force-aspect-ratio=true" : "force-aspect-ratio=false";

    Log(2, "Creating D3D video pipeline (%s): %s", sel.is_hardware ? "HW" : "SW", launch.c_str());

    GError* error = nullptr;
    pipeline_ = gst_parse_launch(launch.c_str(), &error);
    if (error) {
        Log(0, "gst_parse_launch error: %s", error->message);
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

    appsrc_ = gst_bin_get_by_name(GST_BIN(pipeline_), "video_source");
    input_queue_ = gst_bin_get_by_name(GST_BIN(pipeline_), "input_queue");
    queue_ = gst_bin_get_by_name(GST_BIN(pipeline_), "video_queue");
    videosink_ = gst_bin_get_by_name(GST_BIN(pipeline_), "video_sink");

    if (!appsrc_ || !input_queue_ || !queue_ || !videosink_) {
        Log(0, "Failed to retrieve pipeline elements (appsrc/input_queue/video_queue/videosink)");
        DestroyPipelineLocked();
        return false;
    }

    GstCaps* caps = gst_caps_from_string(caps_str);
    g_object_set(appsrc_, "caps", caps, nullptr);
    gst_caps_unref(caps);

    if (video_delay_ms_ > 0) {
        const guint64 min_time_ns = static_cast<guint64>(video_delay_ms_) * 1000000ULL;
        g_object_set(input_queue_, "min-threshold-time", min_time_ns, nullptr);
    }

    g_signal_connect(queue_, "overrun", G_CALLBACK(D3DVideoRenderer::OnQueueOverrun), this);

    bus_ = gst_pipeline_get_bus(GST_PIPELINE(pipeline_));
    if (bus_) {
        gst_bus_set_sync_handler(bus_, D3DVideoRenderer::BusSyncHandler, this, nullptr);
        bus_watch_id_ = gst_bus_add_watch(bus_, D3DVideoRenderer::BusAsyncHandler, this);
    }

    if (window_handle_ != 0 && GST_IS_VIDEO_OVERLAY(videosink_)) {
        gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(videosink_), static_cast<guintptr>(window_handle_));
    }

    active_codec_ = codec;
    active_decoder_name_ = sel.decoder + " -> " + sel.sink;
    first_frame_pushed_ = false;
    first_pts_ns_ = 0;
    awaiting_idr_ = false;
    queue_overrun_.store(false);

    GstStateChangeReturn ret = gst_element_set_state(pipeline_, GST_STATE_PLAYING);
    if (ret == GST_STATE_CHANGE_FAILURE) {
        Log(0, "Failed to set video pipeline to PLAYING");
        DestroyPipelineLocked();
        return false;
    }

    return true;
}

void D3DVideoRenderer::DestroyPipelineLocked() {
    if (bus_watch_id_ != 0) {
        g_source_remove(bus_watch_id_);
        bus_watch_id_ = 0;
    }
    if (bus_) {
        gst_bus_set_sync_handler(bus_, nullptr, nullptr, nullptr);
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
    if (input_queue_) {
        gst_object_unref(input_queue_);
        input_queue_ = nullptr;
    }
    if (queue_) {
        gst_object_unref(queue_);
        queue_ = nullptr;
    }
    if (videosink_) {
        gst_object_unref(videosink_);
        videosink_ = nullptr;
    }

    active_codec_ = BC_CODEC_UNKNOWN;
    first_frame_pushed_ = false;
    first_pts_ns_ = 0;
    awaiting_idr_ = false;
    awaiting_idr_since_ns_ = 0;
    queue_overrun_.store(false);
    last_queue_depth_.store(0);
}

bool D3DVideoRenderer::StartCodec(bc_video_codec_t codec,
                                  int32_t /*width*/,
                                  int32_t /*height*/,
                                  int32_t /*source_width*/,
                                  int32_t /*source_height*/) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (codec == BC_CODEC_UNKNOWN) {
        codec = BC_CODEC_H264;
    }
    if (pipeline_ && active_codec_ == codec) {
        gst_element_set_state(pipeline_, GST_STATE_PLAYING);
        return true;
    }
    return BuildPipeline(codec);
}

void D3DVideoRenderer::StopPipeline() {
    std::lock_guard<std::mutex> lock(mutex_);
    DestroyPipelineLocked();
}

void D3DVideoRenderer::Pause() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (pipeline_) {
        gst_element_set_state(pipeline_, GST_STATE_PAUSED);
    }
}

void D3DVideoRenderer::Resume() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (pipeline_ && !audio_only_) {
        awaiting_idr_ = false;
        gst_element_set_state(pipeline_, GST_STATE_PLAYING);
    }
}

void D3DVideoRenderer::Flush() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!pipeline_) return;
    gst_element_send_event(pipeline_, gst_event_new_flush_start());
    gst_element_send_event(pipeline_, gst_event_new_flush_stop(TRUE));
    first_frame_pushed_ = false;
    awaiting_idr_ = false;
    queue_overrun_.store(false);
}

bool D3DVideoRenderer::PushNalUnit(const uint8_t* data,
                                   int32_t len,
                                   bool is_h265,
                                   uint64_t pts_ns) {
    if (!data || len <= 0) return false;

    std::lock_guard<std::mutex> lock(mutex_);
    if (audio_only_) {
        return true;
    }

    const bc_video_codec_t desired = is_h265 ? BC_CODEC_H265 : BC_CODEC_H264;
    if (!pipeline_ || active_codec_ != desired) {
        if (!BuildPipeline(desired)) {
            return false;
        }
    }

    frames_received_.fetch_add(1, std::memory_order_relaxed);

    guint post_decode_depth = 0;
    if (queue_) {
        g_object_get(queue_, "current-level-buffers", &post_decode_depth, nullptr);
        last_queue_depth_.store(static_cast<uint32_t>(post_decode_depth), std::memory_order_relaxed);
    }

    guint input_depth = 0;
    if (input_queue_) {
        g_object_get(input_queue_, "current-level-buffers", &input_depth, nullptr);
    }

    const uint64_t now_ns = SteadyNowNs();
    const bool is_idr = IsIdrOrParameterSet(data, len, is_h265);
    const bool overrun = queue_overrun_.exchange(false, std::memory_order_acq_rel);

    // When the post-decode 2-frame leaky queue drops a frame under GPU/VSYNC pressure,
    // send a throttled upstream force-key-unit event without dropping compressed P-frames.
    if (overrun && (now_ns - last_idr_request_ns_ > 250000000ULL)) {
        last_idr_request_ns_ = now_ns;
        idr_recovery_requests_.fetch_add(1, std::memory_order_relaxed);
        if (videosink_) {
            GstPad* sinkpad = gst_element_get_static_pad(videosink_, "sink");
            if (sinkpad) {
                GstEvent* fku = gst_video_event_new_upstream_force_key_unit(GST_CLOCK_TIME_NONE, TRUE, 0);
                gst_pad_send_event(sinkpad, fku);
                gst_object_unref(sinkpad);
            }
        }
    }

    // Only prune compressed packets under extreme Wi-Fi backlog (>= 30 frames + configured delay),
    // and auto-expire awaiting_idr_ after 150ms so a P-frame-only stream can never freeze.
    const guint prune_threshold = 30u + static_cast<guint>(std::max(0, video_delay_ms_) / 16);
    if (input_depth >= prune_threshold && !is_idr) {
        awaiting_idr_ = true;
        awaiting_idr_since_ns_ = now_ns;
        frames_dropped_pruned_.fetch_add(1, std::memory_order_relaxed);
        return true;
    }

    if (awaiting_idr_) {
        if (is_idr || (now_ns - awaiting_idr_since_ns_ > 150000000ULL)) {
            awaiting_idr_ = false;
        } else {
            frames_dropped_pruned_.fetch_add(1, std::memory_order_relaxed);
            return true;
        }
    }

    if (!first_frame_pushed_) {
        first_frame_pushed_ = true;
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
    if (flow != GST_FLOW_OK && flow != GST_FLOW_FLUSHING) {
        Log(1, "appsrc push_buffer returned %d", static_cast<int>(flow));
        return false;
    }

    // Update FPS estimate
    {
        std::lock_guard<std::mutex> fps_lock(fps_mutex_);
        const uint64_t now_ns = SteadyNowNs();
        if (fps_window_start_ns_ == 0) {
            fps_window_start_ns_ = now_ns;
        }
        ++fps_window_frames_;
        const uint64_t elapsed_ns = now_ns - fps_window_start_ns_;
        if (elapsed_ns >= 1000000000ULL) {
            estimated_fps_ = (static_cast<double>(fps_window_frames_) * 1e9) / static_cast<double>(elapsed_ns);
            fps_window_frames_ = 0;
            fps_window_start_ns_ = now_ns;
        }
    }

    return true;
}

void D3DVideoRenderer::SetWindowHandle(uintptr_t hwnd) {
    std::lock_guard<std::mutex> lock(mutex_);
    window_handle_ = hwnd;
    if (videosink_ && GST_IS_VIDEO_OVERLAY(videosink_)) {
        gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(videosink_), static_cast<guintptr>(hwnd));
        if (hwnd != 0) {
            gst_video_overlay_expose(GST_VIDEO_OVERLAY(videosink_));
        }
    }
}

void D3DVideoRenderer::NotifyWindowResized(int32_t /*width*/, int32_t /*height*/) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (videosink_ && GST_IS_VIDEO_OVERLAY(videosink_) && window_handle_ != 0) {
        gst_video_overlay_expose(GST_VIDEO_OVERLAY(videosink_));
    }
}

void D3DVideoRenderer::SetAspectMode(bc_aspect_mode_t mode) {
    std::lock_guard<std::mutex> lock(mutex_);
    aspect_mode_ = mode;
    if (videosink_) {
        const gboolean force_ar = (mode == BC_ASPECT_FIT) ? TRUE : FALSE;
        if (g_object_class_find_property(G_OBJECT_GET_CLASS(videosink_), "force-aspect-ratio")) {
            g_object_set(videosink_, "force-aspect-ratio", force_ar, nullptr);
        }
        if (GST_IS_VIDEO_OVERLAY(videosink_) && window_handle_ != 0) {
            gst_video_overlay_expose(GST_VIDEO_OVERLAY(videosink_));
        }
    }
}

void D3DVideoRenderer::SetAudioOnly(bool audio_only) {
    std::lock_guard<std::mutex> lock(mutex_);
    audio_only_ = audio_only;
    if (audio_only && pipeline_) {
        gst_element_set_state(pipeline_, GST_STATE_PAUSED);
    } else if (!audio_only && pipeline_) {
        awaiting_idr_ = false;
        gst_element_set_state(pipeline_, GST_STATE_PLAYING);
    }
}

void D3DVideoRenderer::SetVideoDelayMs(int32_t delay_ms) {
    std::lock_guard<std::mutex> lock(mutex_);
    video_delay_ms_ = std::clamp(delay_ms, 0, 250);
    if (input_queue_) {
        const guint64 min_time_ns = static_cast<guint64>(video_delay_ms_) * 1000000ULL;
        g_object_set(input_queue_, "min-threshold-time", min_time_ns, nullptr);
    }
}

int32_t D3DVideoRenderer::SaveScreenshotPng(const char* output_path_utf8) {
    if (!output_path_utf8 || !*output_path_utf8) {
        return -1;
    }

    GstSample* sample = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!videosink_) {
            return -2;
        }
        g_object_get(videosink_, "last-sample", &sample, nullptr);
    }

    if (!sample) {
        return -2;
    }

    GstBuffer* in_buf = gst_sample_get_buffer(sample);
    GstCaps* in_caps = gst_sample_get_caps(sample);
    if (!in_buf || !in_caps) {
        gst_sample_unref(sample);
        return -3;
    }

    std::string download_stage;
    GstCapsFeatures* features = gst_caps_get_features(in_caps, 0);
    if (features) {
        if (gst_caps_features_contains(features, "memory:D3D11Memory") && HasElementFactory("d3d11download")) {
            download_stage = "d3d11download ! ";
        } else if (gst_caps_features_contains(features, "memory:D3D12Memory") && HasElementFactory("d3d12download")) {
            download_stage = "d3d12download ! ";
        }
    }

    const std::string launch =
        "appsrc name=src format=time ! " + download_stage +
        "videoconvert ! pngenc compression-level=3 ! appsink name=sink sync=false max-buffers=1";

    GError* error = nullptr;
    GstElement* enc_pipe = gst_parse_launch(launch.c_str(), &error);
    if (error) {
        Log(0, "Screenshot gst_parse_launch error: %s", error->message);
        g_clear_error(&error);
    }
    if (!enc_pipe) {
        gst_sample_unref(sample);
        return -4;
    }

    GstElement* src = gst_bin_get_by_name(GST_BIN(enc_pipe), "src");
    GstElement* sink = gst_bin_get_by_name(GST_BIN(enc_pipe), "sink");
    if (!src || !sink) {
        if (src) gst_object_unref(src);
        if (sink) gst_object_unref(sink);
        gst_object_unref(enc_pipe);
        gst_sample_unref(sample);
        return -5;
    }

    g_object_set(src, "caps", in_caps, nullptr);
    if (gst_element_set_state(enc_pipe, GST_STATE_PLAYING) == GST_STATE_CHANGE_FAILURE) {
        gst_object_unref(src);
        gst_object_unref(sink);
        gst_element_set_state(enc_pipe, GST_STATE_NULL);
        gst_object_unref(enc_pipe);
        gst_sample_unref(sample);
        return -6;
    }

    GstBuffer* pushed = gst_buffer_ref(in_buf);
    GstFlowReturn flow = gst_app_src_push_buffer(GST_APP_SRC(src), pushed);
    gst_app_src_end_of_stream(GST_APP_SRC(src));

    GstSample* png_sample = (flow == GST_FLOW_OK)
        ? gst_app_sink_try_pull_sample(GST_APP_SINK(sink), 3 * GST_SECOND)
        : nullptr;

    int32_t rc = -7;
    if (png_sample) {
        GstBuffer* png_buf = gst_sample_get_buffer(png_sample);
        GstMapInfo map{};
        if (png_buf && gst_buffer_map(png_buf, &map, GST_MAP_READ)) {
            int wlen = MultiByteToWideChar(CP_UTF8, 0, output_path_utf8, -1, nullptr, 0);
            if (wlen > 0) {
                std::wstring wpath(static_cast<size_t>(wlen), L'\0');
                MultiByteToWideChar(CP_UTF8, 0, output_path_utf8, -1, wpath.data(), wlen);
                FILE* fp = _wfopen(wpath.c_str(), L"wb");
                if (fp) {
                    const size_t written = std::fwrite(map.data, 1, map.size, fp);
                    std::fclose(fp);
                    rc = (written == map.size) ? 0 : -8;
                } else {
                    rc = -9;
                }
            }
            gst_buffer_unmap(png_buf, &map);
        }
        gst_sample_unref(png_sample);
    }

    gst_element_set_state(enc_pipe, GST_STATE_NULL);
    gst_object_unref(src);
    gst_object_unref(sink);
    gst_object_unref(enc_pipe);
    gst_sample_unref(sample);
    return rc;
}

void D3DVideoRenderer::FillTelemetry(bc_telemetry_t& out) const {
    out.frames_received = frames_received_.load(std::memory_order_relaxed);
    out.frames_dropped_pruned = frames_dropped_pruned_.load(std::memory_order_relaxed);
    out.idr_recovery_requests = idr_recovery_requests_.load(std::memory_order_relaxed);
    out.current_queue_depth = last_queue_depth_.load(std::memory_order_relaxed);

    {
        std::lock_guard<std::mutex> fps_lock(fps_mutex_);
        out.estimated_fps = estimated_fps_;
    }

    std::lock_guard<std::mutex> lock(mutex_);
    std::snprintf(out.active_decoder, sizeof(out.active_decoder), "%s", active_decoder_name_.c_str());
}

std::string D3DVideoRenderer::ActiveDecoderName() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return active_decoder_name_;
}

GstBusSyncReply D3DVideoRenderer::BusSyncHandler(GstBus* /*bus*/, GstMessage* message, gpointer user_data) {
    auto* self = static_cast<D3DVideoRenderer*>(user_data);
    if (!self) return GST_BUS_PASS;

    if (gst_is_video_overlay_prepare_window_handle_message(message)) {
        if (self->window_handle_ != 0) {
            GstElement* sink = GST_ELEMENT(GST_MESSAGE_SRC(message));
            gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(sink), static_cast<guintptr>(self->window_handle_));
        }
        gst_message_unref(message);
        return GST_BUS_DROP;
    }
    return GST_BUS_PASS;
}

gboolean D3DVideoRenderer::BusAsyncHandler(GstBus* /*bus*/, GstMessage* message, gpointer user_data) {
    auto* self = static_cast<D3DVideoRenderer*>(user_data);
    if (!self || !message) return TRUE;

    switch (GST_MESSAGE_TYPE(message)) {
    case GST_MESSAGE_ERROR: {
        GError* err = nullptr;
        gchar* dbg = nullptr;
        gst_message_parse_error(message, &err, &dbg);
        self->Log(0, "Video GStreamer error: %s (%s)",
                  err ? err->message : "unknown",
                  dbg ? dbg : "");
        if (err) g_error_free(err);
        if (dbg) g_free(dbg);
        break;
    }
    case GST_MESSAGE_WARNING: {
        GError* err = nullptr;
        gchar* dbg = nullptr;
        gst_message_parse_warning(message, &err, &dbg);
        self->Log(1, "Video GStreamer warning: %s", err ? err->message : "unknown");
        if (err) g_error_free(err);
        if (dbg) g_free(dbg);
        break;
    }
    default:
        break;
    }
    return TRUE;
}

void D3DVideoRenderer::OnQueueOverrun(GstElement* /*queue*/, gpointer user_data) {
    auto* self = static_cast<D3DVideoRenderer*>(user_data);
    if (self) {
        self->queue_overrun_.store(true, std::memory_order_release);
        self->frames_dropped_pruned_.fetch_add(1, std::memory_order_relaxed);
    }
}

} // namespace blankcast
