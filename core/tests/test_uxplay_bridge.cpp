#include "uxplay_bridge.h"

#include <winsock2.h>
#include <ws2tcpip.h>

#include <cassert>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

namespace {

int g_state_events = 0;

void BC_CALL TestStateCallback(void* /*user_data*/, bc_connection_state_t state, const char* device, const char* detail) {
    ++g_state_events;
    std::printf("[TEST STATE] state=%d device='%s' detail='%s'\n",
                static_cast<int>(state),
                device ? device : "",
                detail ? detail : "");
}

void BC_CALL TestLogCallback(void* /*user_data*/, int32_t level, const char* msg) {
    std::printf("[UXPLAY L%d] %s\n", level, msg ? msg : "");
}

std::string SendRtspRequest(uint16_t port, const char* request_text) {
    SOCKET sock = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    assert(sock != INVALID_SOCKET);

    DWORD timeout_ms = 3000;
    setsockopt(sock, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout_ms), sizeof(timeout_ms));

    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(port);
    inet_pton(AF_INET, "127.0.0.1", &addr.sin_addr);

    int conn_rc = connect(sock, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr));
    assert(conn_rc == 0);

    int sent = send(sock, request_text, static_cast<int>(std::strlen(request_text)), 0);
    assert(sent > 0);

    char buf[4096]{};
    int recvd = recv(sock, buf, sizeof(buf) - 1, 0);
    closesocket(sock);
    assert(recvd > 0);
    return std::string(buf, static_cast<size_t>(recvd));
}

} // namespace

int main() {
    std::printf("=== BlankCast Native Bridge Verification ===\n");

    // 1. Probe GStreamer Direct3D & WASAPI2 capabilities
    char caps_json[1024]{};
    int32_t probe_rc = bc_probe_gstreamer_capabilities(caps_json, sizeof(caps_json));
    assert(probe_rc == 0);
    std::printf("GStreamer Capabilities: %s\n", caps_json);

    std::string caps_str(caps_json);
    assert(caps_str.find("\"gst_init\":true") != std::string::npos);
    assert(caps_str.find("\"d3d11videosink\":true") != std::string::npos);
    assert(caps_str.find("\"d3d11h264dec\":true") != std::string::npos);
    assert(caps_str.find("\"wasapi2sink\":true") != std::string::npos);
    assert(caps_str.find("\"avdec_aac\":true") != std::string::npos);
    assert(caps_str.find("\"avdec_alac\":true") != std::string::npos);
    assert(caps_str.find("\"pngenc\":true") != std::string::npos);
    assert(caps_str.find("\"d3d11download\":true") != std::string::npos);

    // 2. Verify NAL IDR / parameter-set detection for adaptive queue pruning
    const uint8_t h264_idr[] = {0x00, 0x00, 0x00, 0x01, 0x65, 0x88, 0x84};
    const uint8_t h264_sps[] = {0x00, 0x00, 0x01, 0x67, 0x64, 0x00, 0x28};
    const uint8_t h264_non_idr[] = {0x00, 0x00, 0x00, 0x01, 0x41, 0x9A, 0x22};
    assert(bc_nal_is_idr_frame(h264_idr, sizeof(h264_idr), false) == true);
    assert(bc_nal_is_idr_frame(h264_sps, sizeof(h264_sps), false) == true);
    assert(bc_nal_is_idr_frame(h264_non_idr, sizeof(h264_non_idr), false) == false);

    // H.265 NAL header byte: (nal_type << 1)
    const uint8_t h265_idr[] = {0x00, 0x00, 0x00, 0x01, static_cast<uint8_t>(19 << 1), 0x01};
    const uint8_t h265_vps[] = {0x00, 0x00, 0x01, static_cast<uint8_t>(32 << 1), 0x01};
    const uint8_t h265_trail[] = {0x00, 0x00, 0x00, 0x01, static_cast<uint8_t>(1 << 1), 0x01};
    assert(bc_nal_is_idr_frame(h265_idr, sizeof(h265_idr), true) == true);
    assert(bc_nal_is_idr_frame(h265_vps, sizeof(h265_vps), true) == true);
    assert(bc_nal_is_idr_frame(h265_trail, sizeof(h265_trail), true) == false);

    // 3. Engine lifecycle + RTSP /info & /feedback regression test
    bc_config_t cfg{};
    cfg.abi_version = BC_ABI_VERSION;
    cfg.server_name = "BlankCast-Test";
    cfg.pin_code = nullptr;
    cfg.max_width = 0;
    cfg.max_height = 0;
    cfg.target_fps = 60;
    cfg.decoder_pref = BC_DECODER_D3D11;
    cfg.low_latency_mode = true;
    cfg.h265_enabled = true;
    cfg.audio_enabled = true;
    cfg.raop_port = 17000;
    cfg.airplay_port = 17001;
    cfg.window_handle = 0;

    bc_callbacks_t cbs{};
    cbs.on_state_changed = TestStateCallback;
    cbs.on_log = TestLogCallback;

    bc_engine_t* engine = bc_engine_create(&cfg, &cbs);
    assert(engine != nullptr);

    int32_t start_rc = bc_engine_start(engine);
    assert(start_rc == 0);

    // Regression test: exercises callbacks.audio_set_client_volume + callbacks.conn_feedback
    std::string info_resp = SendRtspRequest(
        17000,
        "GET /info RTSP/1.0\r\nCSeq: 1\r\nUser-Agent: AirPlay/740.1\r\n\r\n");
    std::printf("RTSP GET /info status line: %.40s\n", info_resp.c_str());
    assert(info_resp.find("200 OK") != std::string::npos);

    std::string fb_resp = SendRtspRequest(
        17000,
        "POST /feedback RTSP/1.0\r\nCSeq: 2\r\nUser-Agent: AirPlay/740.1\r\n\r\n");
    std::printf("RTSP POST /feedback status line: %.40s\n", fb_resp.c_str());
    assert(fb_resp.find("200 OK") != std::string::npos);

    bc_engine_set_aspect_mode(engine, BC_ASPECT_FILL);
    bc_engine_set_aspect_mode(engine, BC_ASPECT_FIT);
    bc_engine_set_audio_only(engine, true);
    bc_engine_set_audio_only(engine, false);
    bc_engine_set_volume(engine, 0.85);
    bc_engine_set_audio_offset_ms(engine, 50);
    bc_engine_set_audio_offset_ms(engine, -50);
    bc_engine_set_audio_offset_ms(engine, 0);
    assert(bc_engine_save_screenshot_png(engine, "unused.png") != 0);

    bc_telemetry_t telem{};
    assert(bc_engine_get_telemetry(engine, &telem) == 0);
    std::printf("Telemetry: received=%llu pruned=%llu idr_req=%llu depth=%u\n",
                static_cast<unsigned long long>(telem.frames_received),
                static_cast<unsigned long long>(telem.frames_dropped_pruned),
                static_cast<unsigned long long>(telem.idr_recovery_requests),
                telem.current_queue_depth);

    bc_engine_stop(engine);
    bc_engine_destroy(engine);

    assert(g_state_events >= 2);
    std::printf("All native bridge assertions PASSED.\n");
    return 0;
}
