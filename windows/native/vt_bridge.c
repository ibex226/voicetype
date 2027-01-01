// Мостик для VoiceType: один вызов с простыми аргументами вместо раскладки
// большой структуры whisper_full_params из C#. Собирается в whisper.dll.
#include "whisper.h"
#include <string.h>

#ifdef _WIN32
#define VT_API __declspec(dllexport)
#else
#define VT_API
#endif

VT_API const char * vt_version(void) { return whisper_version(); }

VT_API int vt_transcribe(struct whisper_context * ctx, const float * pcm, int n,
                         const char * lang, int threads, const char * prompt) {
    struct whisper_full_params p = whisper_full_default_params(WHISPER_SAMPLING_BEAM_SEARCH);
    p.beam_search.beam_size = 5;          // качество важнее скорости: русский на greedy хуже
    p.n_threads = threads > 0 ? threads : 4;
    p.language = (lang && strcmp(lang, "auto") != 0) ? lang : NULL;
    p.detect_language = false;
    p.translate = false;
    p.no_timestamps = true;
    p.print_progress = false;
    p.print_realtime = false;
    p.print_special = false;
    p.print_timestamps = false;
    p.suppress_blank = true;
    p.suppress_nst = true;                // не выдумывать музыку и «[смех]»
    p.temperature_inc = 0.2f;
    p.entropy_thold = 2.4f;
    p.initial_prompt = (prompt && prompt[0]) ? prompt : NULL;
    return whisper_full(ctx, p, pcm, n);
}

// Функции whisper при статической сборке в экспорт DLL не попадают — пробрасываем
// нужные через мостик, чтобы C# звал только vt_*.
VT_API struct whisper_context * vt_load(const char * path) {
    struct whisper_context_params cp = whisper_context_default_params();
    cp.use_gpu = false;
    return whisper_init_from_file_with_params(path, cp);
}
VT_API void vt_free(struct whisper_context * ctx) { whisper_free(ctx); }
VT_API int vt_n_segments(struct whisper_context * ctx) { return whisper_full_n_segments(ctx); }
VT_API const char * vt_segment_text(struct whisper_context * ctx, int i) { return whisper_full_get_segment_text(ctx, i); }
VT_API const char * vt_detected_lang(struct whisper_context * ctx) { return whisper_lang_str(whisper_full_lang_id(ctx)); }
