// Офлайн-распознавание: whisper.cpp на процессоре, без сети.
//
// Модель — файл рядом с настройками (%APPDATA%\VoiceType\models\), качается из
// кабинета по кнопке в настройках; библиотека whisper.dll лежит рядом с программой.
// Чистки речи офлайн нет: текст — как сказали. Язык берём из настройки «Язык
// диктовки», русский по умолчанию; «авто» — модель определяет сама.
//
// Нативные вызовы обёрнуты целиком: библиотека не нашлась, модель не читается,
// процессор без AVX — любая беда даёт понятную ошибку, а не падение программы.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VoiceType
{
    static class Offline
    {
        public const string ModelName = "ggml-small-q5_1.bin";   // 181 МБ, русский разбирает прилично
        public const string DllName = "whisper.dll";

        public static string ModelDir { get { return Path.Combine(Path.GetDirectoryName(Config.FindPath()) ?? Path.GetTempPath(), "models"); } }
        public static string ModelPath { get { return Path.Combine(ModelDir, ModelName); } }
        public static string DllPath { get { return Path.Combine(Config.AppDir(), DllName); } }

        public static bool ModelReady { get { try { return File.Exists(ModelPath) && new FileInfo(ModelPath).Length > 50_000_000; } catch { return false; } } }
        public static bool DllReady { get { try { return File.Exists(DllPath); } catch { return false; } } }
        public static bool Ready { get { return ModelReady && DllReady; } }

        // ---- whisper.cpp C API. Структуры параметров большие и меняются от версии
        // к версии, поэтому берём их готовыми из библиотеки (default_params) и правим
        // только нужные поля по известным смещениям нашей сборки (v1.9.4, x64).
        // Все вызовы — через наш мостик vt_* (vt_bridge.c): функции whisper при
        // статической сборке в экспорт DLL не попадают, а структуры параметров
        // раскладывать из C# не нужно.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr vt_load(string path);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern void vt_free(IntPtr ctx);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern int vt_n_segments(IntPtr ctx);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr vt_segment_text(IntPtr ctx, int i);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr vt_detected_lang(IntPtr ctx);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        static extern int vt_transcribe(IntPtr ctx, float[] pcm, int n, string lang, int threads, string prompt);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr vt_version();

        static IntPtr ctx = IntPtr.Zero;
        static readonly object gate = new object();

        /// <summary>Загрузить модель один раз; повторные вызовы бесплатны.</summary>
        static void Load()
        {
            if (ctx != IntPtr.Zero) return;
            if (!DllReady) throw new Exception(L.T("Нет библиотеки whisper.dll рядом с программой — обновите программу."));
            if (!ModelReady) throw new Exception(L.T("Модель не скачана: Настройки → «Офлайн-распознавание»."));
            ctx = vt_load(ModelPath);
            if (ctx == IntPtr.Zero) throw new Exception(L.T("Модель не читается — скачайте её заново."));
        }

        public static void Unload()
        {
            lock (gate) { if (ctx != IntPtr.Zero) { try { vt_free(ctx); } catch { } ctx = IntPtr.Zero; } }
        }

        public static string Version()
        {
            try { return Marshal.PtrToStringAnsi(vt_version()) ?? "?"; } catch { return "нет"; }
        }

        /// <summary>Распознать WAV 16 кГц/16 бит/моно. Возвращает текст и язык.</summary>
        public static string Transcribe(string wavPath, string lang, out string detected)
        {
            detected = "";
            float[] pcm = ReadPcm(wavPath);
            if (pcm.Length < 1600) return "";
            lock (gate)
            {
                Load();
                int threads = Math.Max(2, Math.Min(Environment.ProcessorCount, 8));
                string l = (lang == "auto" || string.IsNullOrEmpty(lang)) ? "auto" : lang;
                // Подсказка задаёт стиль: с пунктуацией, на нужном языке.
                string prompt = l == "ru" ? "Привет. Да, хорошо, отправь, пожалуйста." : l == "tr" ? "Merhaba. Evet, tamam, lütfen gönder." : l == "en" ? "Hello. Yes, okay, please send it." : "";
                int r = vt_transcribe(ctx, pcm, pcm.Length, l, threads, prompt);
                if (r != 0) throw new Exception(L.T("Офлайн-распознавание не удалось (код ") + r + ")");
                var sb = new StringBuilder();
                int n = vt_n_segments(ctx);
                for (int i = 0; i < n; i++)
                {
                    string seg = PtrToUtf8(vt_segment_text(ctx, i));
                    if (!string.IsNullOrEmpty(seg)) sb.Append(seg.Trim()).Append(' ');
                }
                try { detected = Marshal.PtrToStringAnsi(vt_detected_lang(ctx)) ?? ""; } catch { }
                return sb.ToString().Trim();
            }
        }

        static string PtrToUtf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0; while (Marshal.ReadByte(p, len) != 0) len++;
            var bytes = new byte[len]; Marshal.Copy(p, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>WAV → отсчёты -1..1. Только наш формат: 16 кГц, 16 бит, моно.</summary>
        public static float[] ReadPcm(string path)
        {
            byte[] all = File.ReadAllBytes(path);
            int pos = 12, dataAt = -1, dataLen = 0, rate = 0, bits = 0, ch = 0;
            while (pos + 8 <= all.Length)
            {
                string name = Encoding.ASCII.GetString(all, pos, 4);
                int size = BitConverter.ToInt32(all, pos + 4);
                if (name == "fmt ") { ch = BitConverter.ToInt16(all, pos + 10); rate = BitConverter.ToInt32(all, pos + 12); bits = BitConverter.ToInt16(all, pos + 22); }
                if (name == "data") { dataAt = pos + 8; dataLen = Math.Min(size, all.Length - dataAt); break; }
                pos += 8 + size + (size & 1);
            }
            if (dataAt < 0 || bits != 16 || ch != 1) throw new Exception("WAV не 16 бит/моно");
            if (rate != 16000) throw new Exception("WAV не 16 кГц");
            int n = dataLen / 2;
            var pcm = new float[n];
            for (int i = 0; i < n; i++) pcm[i] = BitConverter.ToInt16(all, dataAt + i * 2) / 32768f;
            return pcm;
        }
    }
}
