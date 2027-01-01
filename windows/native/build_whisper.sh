#!/bin/bash
# Сборка whisper.dll для Windows x64 из исходников whisper.cpp — на Linux, через MinGW.
#
# Одна DLL со всем внутри (ggml статически) плюс наш мостик vt_bridge.c: раздавать
# людям один файл проще, а сборка нескольких DLL под MinGW падала на линковке
# (дублировался _Unwind_Resume между ggml-base.dll и libgcc). Делать ТОЛЬКО в один
# поток (-j1): три компилятора C++ разом убивал сторож памяти сервера.
# Нужны: cmake, gcc-mingw-w64-x86-64, g++-mingw-w64-x86-64.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
VER=${WHISPER_VER:-1.9.4}
WORK=${WORK:-/tmp/whisper-build}
mkdir -p "$WORK" && cd "$WORK"
[ -d "whisper.cpp-$VER" ] || { curl -sS -L -o w.tar.gz "https://github.com/ggml-org/whisper.cpp/archive/refs/tags/v$VER.tar.gz"; tar xzf w.tar.gz; }
cd "whisper.cpp-$VER"
cp "$HERE/vt_bridge.c" src/vt_bridge.c
grep -q vt_bridge src/CMakeLists.txt || sed -i 's/^add_library(whisper$/add_library(whisper\n    vt_bridge.c/' src/CMakeLists.txt
# MinGW 13 не знает THREAD_POWER_THROTTLING_* — объявляем сами.
python3 - <<'PY'
import pathlib
p = pathlib.Path("ggml/src/ggml-cpu/ggml-cpu.c"); s = p.read_text(encoding="utf-8")
old = "        #if _WIN32_WINNT >= 0x0602\n        THREAD_POWER_THROTTLING_STATE t;"
if old in s:
    s = s.replace(old, "        #if _WIN32_WINNT >= 0x0602\n        #ifndef THREAD_POWER_THROTTLING_EXECUTION_SPEED\n        #define THREAD_POWER_THROTTLING_EXECUTION_SPEED 0x1\n        #define THREAD_POWER_THROTTLING_CURRENT_VERSION 1\n        typedef struct _VT_TPTS { ULONG Version; ULONG ControlMask; ULONG StateMask; } THREAD_POWER_THROTTLING_STATE;\n        #endif\n        THREAD_POWER_THROTTLING_STATE t;", 1)
    p.write_text(s, encoding="utf-8")
PY
cmake -B build-win -DCMAKE_TOOLCHAIN_FILE="$HERE/mingw.cmake" -DBUILD_SHARED_LIBS=OFF \
  -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=OFF -DCMAKE_BUILD_TYPE=Release \
  -DGGML_NATIVE=OFF -DGGML_AVX=ON -DGGML_AVX2=ON -DGGML_FMA=ON -DGGML_F16C=ON -DGGML_OPENMP=OFF \
  -DCMAKE_POSITION_INDEPENDENT_CODE=ON >/dev/null
cmake --build build-win --config Release -j1
# Итоговая DLL: все архивы целиком (--whole-archive), стандартные библиотеки статически.
x86_64-w64-mingw32-g++ -shared -o "$HERE/../whisper.dll" \
  -Wl,--whole-archive build-win/src/libwhisper.a build-win/src/libparakeet.a build-win/ggml/src/ggml.a build-win/ggml/src/ggml-cpu.a build-win/ggml/src/ggml-base.a -Wl,--no-whole-archive \
  -static -static-libgcc -static-libstdc++ -lpthread -Wl,--out-implib,/dev/null
x86_64-w64-mingw32-strip "$HERE/../whisper.dll"
ls -l "$HERE/../whisper.dll"
x86_64-w64-mingw32-objdump -p "$HERE/../whisper.dll" | grep "DLL Name"
x86_64-w64-mingw32-nm -D --defined-only "$HERE/../whisper.dll" 2>/dev/null | grep -c -E "vt_transcribe|whisper_init_from_file|whisper_full_n_segments" | sed 's/^/нужных экспортов: /'
