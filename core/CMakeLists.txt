cmake_minimum_required(VERSION 3.20)

project(BlankCastNative LANGUAGES C CXX)

set(CMAKE_C_STANDARD 99)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS ON)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

option(BLANKCAST_USE_BONJOUR_SDK "Use Apple Bonjour SDK dnssd.lib if present instead of UxPlay built-in mdnsd" OFF)
set(NO_MARCH_NATIVE ON CACHE BOOL "Build portable x64 binaries without -march=native" FORCE)

set(UXPLAY_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/third_party/UxPlay")
if(NOT EXISTS "${UXPLAY_ROOT}/CMakeLists.txt")
    message(FATAL_ERROR "FDH2/UxPlay not found at ${UXPLAY_ROOT}. Run scripts/setup_windows_deps.ps1 first.")
endif()

# Detect Apple Bonjour SDK only if requested AND both header and import lib exist
set(_USE_EXTERNAL_DNSSD OFF)
if(BLANKCAST_USE_BONJOUR_SDK)
    if(DEFINED ENV{BONJOUR_SDK_HOME})
        set(_BONJOUR_DIR "$ENV{BONJOUR_SDK_HOME}")
    else()
        set(_BONJOUR_DIR "C:/Program Files/Bonjour SDK")
    endif()
    if(EXISTS "${_BONJOUR_DIR}/Include/dns_sd.h" AND EXISTS "${_BONJOUR_DIR}/Lib/x64/dnssd.lib")
        set(_USE_EXTERNAL_DNSSD ON)
        message(STATUS "BlankCast: Using Apple Bonjour SDK from ${_BONJOUR_DIR}")
    else()
        message(STATUS "BlankCast: Apple Bonjour SDK not found; falling back to UxPlay built-in lib/mdnsd")
    endif()
endif()

if(_USE_EXTERNAL_DNSSD)
    add_definitions(-DEXTERNAL_DNS_SD)
    add_subdirectory("${UXPLAY_ROOT}/lib/dns_sd" uxplay_dnssd)
else()
    message(STATUS "BlankCast: Using hybrid Windows DNS-SD (Apple Bonjour dnssd.dll with lib/mdnsd fallback)")
    add_library(dnssd STATIC
        "${UXPLAY_ROOT}/lib/mdnsd/mdnsd.c"
        "src/dnssd_win_hybrid.c"
    )
    target_include_directories(dnssd PRIVATE
        "${UXPLAY_ROOT}/lib"
        "${UXPLAY_ROOT}/lib/mdnsd"
    )
    target_link_libraries(dnssd PRIVATE ws2_32 iphlpapi)
endif()

add_subdirectory("${UXPLAY_ROOT}/lib/llhttp" uxplay_llhttp)
add_subdirectory("${UXPLAY_ROOT}/lib/playfair" uxplay_playfair)
add_subdirectory("${UXPLAY_ROOT}/lib/fairplay_v2" uxplay_fairplay_v2)
add_subdirectory("${UXPLAY_ROOT}/lib" uxplay_airplay)

find_package(OpenSSL 1.1.1 REQUIRED)
find_package(PkgConfig REQUIRED)
pkg_check_modules(GST REQUIRED IMPORTED_TARGET
    gstreamer-1.0>=1.18
    gstreamer-video-1.0>=1.18
    gstreamer-app-1.0>=1.18
    glib-2.0>=2.60
)

add_library(uxplay_core SHARED
    src/uxplay_bridge.cpp
    src/d3d_video_renderer.cpp
    src/wasapi_audio_renderer.cpp
)

set_target_properties(uxplay_core PROPERTIES
    PREFIX ""
    OUTPUT_NAME "uxplay_core"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
    LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
    ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib"
)

target_compile_definitions(uxplay_core PRIVATE
    UXPLAY_CORE_EXPORTS
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    OPENSSL_API_COMPAT=0x10101000L
)

target_include_directories(uxplay_core
    PUBLIC
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src"
        "${UXPLAY_ROOT}/lib"
)

target_link_libraries(uxplay_core PRIVATE
    airplay
    dnssd
    OpenSSL::Crypto
    PkgConfig::GST
    ws2_32
    iphlpapi
    winmm
    user32
    ole32
)

if(MINGW)
    target_compile_options(uxplay_core PRIVATE -Wall -Wextra -Wno-unused-parameter)
endif()

add_executable(test_uxplay_bridge
    tests/test_uxplay_bridge.cpp
)

set_target_properties(test_uxplay_bridge PROPERTIES
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
)

target_include_directories(test_uxplay_bridge PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
)

target_link_libraries(test_uxplay_bridge PRIVATE
    uxplay_core
    ws2_32
)
