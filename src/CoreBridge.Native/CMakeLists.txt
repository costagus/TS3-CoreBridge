cmake_minimum_required(VERSION 3.20)
if(POLICY CMP0141)
    cmake_policy(SET CMP0141 NEW)
    set(CMAKE_MSVC_DEBUG_INFORMATION_FORMAT "Embedded" CACHE STRING "" FORCE)
endif()
project(CoreBridgeNative LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(NOT CMAKE_SIZEOF_VOID_P EQUAL 4)
    message(FATAL_ERROR "CoreBridge.Native must be configured for Win32 (32-bit x86). CMAKE_SIZEOF_VOID_P=${CMAKE_SIZEOF_VOID_P}")
endif()

option(COREBRIDGE_USE_FETCHCONTENT "Allow FetchContent download of MinHook when local MinHook is absent" OFF)
set(COREBRIDGE_MINHOOK_DIR "${CMAKE_CURRENT_SOURCE_DIR}/third_party/minhook" CACHE PATH "Path to local MinHook source directory")

set(COREBRIDGE_HAS_EXTERNAL_MINHOOK OFF)
if(EXISTS "${COREBRIDGE_MINHOOK_DIR}/include/MinHook.h" AND EXISTS "${COREBRIDGE_MINHOOK_DIR}/src/hook.c")
    message(STATUS "Using local MinHook at ${COREBRIDGE_MINHOOK_DIR}")
    set(COREBRIDGE_HAS_EXTERNAL_MINHOOK ON)
    add_library(minhook_external STATIC
        "${COREBRIDGE_MINHOOK_DIR}/src/buffer.c"
        "${COREBRIDGE_MINHOOK_DIR}/src/hook.c"
        "${COREBRIDGE_MINHOOK_DIR}/src/trampoline.c"
        "${COREBRIDGE_MINHOOK_DIR}/src/hde/hde32.c"
    )
    target_include_directories(minhook_external PUBLIC "${COREBRIDGE_MINHOOK_DIR}/include")
elseif(COREBRIDGE_USE_FETCHCONTENT)
    include(FetchContent)
    FetchContent_Declare(
        minhook
        GIT_REPOSITORY https://github.com/TsudaKageyu/minhook.git
        GIT_TAG v1.3.3
    )
    FetchContent_MakeAvailable(minhook)
    set(COREBRIDGE_HAS_EXTERNAL_MINHOOK ON)
endif()

if(NOT COREBRIDGE_HAS_EXTERNAL_MINHOOK)
    message(STATUS "Local MinHook not found; using self-contained Win32 x86 minhook_compat backend")
endif()

add_library(corebridge_native_core STATIC
    src/aob_scanner.cpp
    src/crypto_hash.cpp
    src/manifest.cpp
    src/intro_movies.cpp
    src/minhook_compat.cpp
    src/patch_bridge.cpp
    src/pe_metadata.cpp
    src/profile_isolation.cpp
    src/telemetry.cpp
)

target_include_directories(corebridge_native_core PUBLIC
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
)

target_compile_definitions(corebridge_native_core PUBLIC
    WIN32
    _WINDOWS
    NOMINMAX
    WIN32_LEAN_AND_MEAN
    UNICODE
    _UNICODE
)

if(MSVC)
    target_compile_options(corebridge_native_core PRIVATE /W4 /EHsc /utf-8 /MP)
endif()

if(COREBRIDGE_HAS_EXTERNAL_MINHOOK)
    target_compile_definitions(corebridge_native_core PUBLIC COREBRIDGE_USE_EXTERNAL_MINHOOK=1)
    if(TARGET minhook_external)
        target_link_libraries(corebridge_native_core PUBLIC minhook_external)
    else()
        target_link_libraries(corebridge_native_core PUBLIC minhook)
    endif()
endif()

target_link_libraries(corebridge_native_core PUBLIC
    bcrypt
    shell32
    advapi32
)

# 1. CoreBridge.Native.asi (Win32 x86 ASI module)
add_library(CoreBridgeNativeAsi SHARED
    src/dllmain.cpp
    src/CoreBridge.Native.def
)

set_target_properties(CoreBridgeNativeAsi PROPERTIES
    OUTPUT_NAME "CoreBridge.Native"
    PREFIX ""
    SUFFIX ".asi"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}"
    LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}"
    ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib"
)

if(MSVC)
    target_compile_options(CoreBridgeNativeAsi PRIVATE /W4 /EHsc /utf-8)
endif()

target_link_libraries(CoreBridgeNativeAsi PRIVATE corebridge_native_core)

# 2. version.dll (lightweight export-forwarding proxy loading CoreBridge.Native.asi)
add_library(VersionProxy SHARED
    src/version_proxy.cpp
    src/version_proxy.def
)

set_target_properties(VersionProxy PROPERTIES
    OUTPUT_NAME "version"
    PREFIX ""
    SUFFIX ".dll"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}"
    LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}"
    ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib"
)

target_compile_definitions(VersionProxy PRIVATE
    WIN32
    _WINDOWS
    NOMINMAX
    WIN32_LEAN_AND_MEAN
    UNICODE
    _UNICODE
)

if(MSVC)
    target_compile_options(VersionProxy PRIVATE /W4 /EHsc /utf-8)
endif()

# 3. Offline native diagnostic & unit test executable
add_executable(CoreBridgeNativeTests
    src/native_tests.cpp
)

set_target_properties(CoreBridgeNativeTests PROPERTIES
    OUTPUT_NAME "CoreBridge.Native.Tests"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}"
)

if(MSVC)
    target_compile_options(CoreBridgeNativeTests PRIVATE /W4 /EHsc /utf-8)
endif()

target_link_libraries(CoreBridgeNativeTests PRIVATE corebridge_native_core)
