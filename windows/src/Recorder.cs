// Запись с микрофона напрямую через WinMM (waveIn), в обход MCI.
//
// MCI «open new type waveaudio» берёт формат у устройства и не всегда слушается
// команд «set»: 24.09.2026 после смены микрофона (по всем признакам — гарнитура)
// файлы стали приходить с вдвое меньшей скоростью данных, заголовок и звук
// разошлись, и сервер слушал речь как кашу — «телевизор», «снаряды». Здесь формат
// задаём мы: 16 кГц, 16 бит, моно. Устройство не может — waveInOpen откажет сразу,
// и мы честно откатимся на MCI, написав об этом в журнал.
//
// Без обратных вызовов: буферы забирает отдельный поток по флагу WHDR_DONE.
// Так проще и надёжнее, чем делегат, который сборщик мусора может убрать из-под
// драйвера. Последний кусок звука не теряется: waveInReset возвращает и неполный.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoiceType
{
    class Recorder : IDisposable
    {
        public const int Rate = 16000;
        const int Bits = 16, Channels = 1;
        const int BufferMs = 100, Buffers = 8;
        const int BlockAlign = Bits / 8 * Channels;
        const int BytesPerSec = Rate * BlockAlign;
        const int BufferBytes = BytesPerSec * BufferMs / 1000;

        [StructLayout(LayoutKind.Sequential)]
        struct WaveFormat
        {
            public short Tag, Channels;
            public int SamplesPerSec, AvgBytesPerSec;
            public short BlockAlign, BitsPerSample, Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WaveHdr
        {
            public IntPtr Data;
            public int BufferLength, BytesRecorded;
            public IntPtr User;
            public int Flags;
            public int Loops;
            public IntPtr Next;
            public IntPtr Reserved;
        }

        const int WHDR_DONE = 1, WAVE_MAPPER = -1, CALLBACK_NULL = 0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WaveInCaps
        {
            public short Mid, Pid;
            public int DriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public int Formats;
            public short Channels, Reserved;
        }

        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr dev, out WaveInCaps caps, int size);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int dev, ref WaveFormat f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInStop(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        IntPtr handle = IntPtr.Zero;
        IntPtr[] headers = new IntPtr[0];
        IntPtr[] buffers = new IntPtr[0];
        readonly MemoryStream pcm = new MemoryStream();
        Thread pump;
        volatile bool running;
        readonly object gate = new object();

        /// <summary>
        /// Куда параллельно писать сырой звук на диск (по частоте устройства). Упадёт
        /// программа посреди длинной записи — звук останется в файле, и при следующем
        /// запуске его подберёт Outbox.RecoverSpills. Файл не удаляется здесь: его
        /// удаляет TrayApp, когда текст уже в журнале или запись в очереди.
        /// </summary>
        public Func<int, string> SpillFor;
        public string Spill = "";
        FileStream spill;
        int spillFlushedAt;


        /// <summary>Почему не удалось открыть микрофон — для журнала.</summary>
        public string Error = "";

        /// <summary>С какой частотой реально открылось устройство (16000, если повезло).</summary>
        public int OpenedRate = Rate;

        /// <summary>Когда драйвер в последний раз отдал звук — по нему ловим пропавший микрофон.</summary>
        public volatile int LastDataAt;

        /// <summary>
        /// Микрофоны, которые видит Windows. Первым идёт устройство по умолчанию —
        /// именно его открывает WAVE_MAPPER: подключили гарнитуру и Windows сделала её
        /// основной — следующая запись пойдёт с неё; отключили — вернётся встроенный.
        /// </summary>
        public static string[] Devices()
        {
            try
            {
                int n = waveInGetNumDevs();
                var list = new string[n];
                for (int i = 0; i < n; i++)
                {
                    WaveInCaps caps;
                    list[i] = waveInGetDevCapsW((IntPtr)i, out caps, Marshal.SizeOf(typeof(WaveInCaps))) == 0
                        ? caps.Name : "устройство " + i;
                }
                return list;
            }
            catch { return new string[0]; }
        }

        /// <summary>Громкость записи в децибелах от максимума: около -90 — микрофон молчит.</summary>
        public static double LevelDb(byte[] pcm16)
        {
            long n = pcm16.Length / 2;
            if (n == 0) return -100;
            double sum = 0;
            for (int i = 0; i + 1 < pcm16.Length; i += 2)
            {
                double v = BitConverter.ToInt16(pcm16, i) / 32768.0;
                sum += v * v;
            }
            double rms = Math.Sqrt(sum / n);
            return rms <= 1e-9 ? -100 : 20 * Math.Log10(rms);
        }

        public double Level { get { byte[] d; lock (gate) d = pcm.ToArray(); return LevelDb(d); } }

        /// <summary>
        /// Привести к 16 кГц, если устройство согласилось только на свою частоту
        /// (у некоторых гарнитур это 8, 44,1 или 48 кГц). Линейная интерполяция —
        /// для речи этого достаточно, Whisper всё равно слушает в 16 кГц.
        /// </summary>
        public static byte[] Resample(byte[] pcm16, int from, int to)
        {
            if (from == to || pcm16.Length < 4) return pcm16;
            int n = pcm16.Length / 2;
            int m = (int)((long)n * to / from);
            var outp = new byte[m * 2];
            double step = (double)from / to;
            for (int i = 0; i < m; i++)
            {
                double pos = i * step;
                int k = (int)pos;
                if (k >= n - 1) k = n - 2;
                double frac = pos - k;
                short a = BitConverter.ToInt16(pcm16, k * 2), b = BitConverter.ToInt16(pcm16, (k + 1) * 2);
                short v = (short)Math.Round(a + (b - a) * frac);
                outp[i * 2] = (byte)(v & 0xFF); outp[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return outp;
        }

        /// <summary>Имя микрофона из настроек; пусто — основной в Windows.</summary>
        public string Want = "";

        /// <summary>С какого микрофона пишем на деле — для журнала.</summary>
        public string Used = "основной";

        /// <summary>Номер микрофона по имени; нет такого или имя пустое — -1, то есть основной.</summary>
        public static int IndexOf(string want, string[] devices)
        {
            return string.IsNullOrEmpty(want) ? WAVE_MAPPER : Array.IndexOf(devices, want);
        }

        int Open(int dev)
        {
            int r = -1;
            foreach (int rate in new[] { Rate, 48000, 44100, 8000 })
            {
                var fmt = new WaveFormat
                {
                    Tag = 1, Channels = Channels, SamplesPerSec = rate, AvgBytesPerSec = rate * BlockAlign,
                    BlockAlign = BlockAlign, BitsPerSample = Bits, Extra = 0,
                };
                r = waveInOpen(out handle, dev, ref fmt, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL);
                if (r == 0) { OpenedRate = rate; return 0; }
                handle = IntPtr.Zero;
            }
            return r;
        }

        /// <summary>Открыть микрофон и начать писать. false — не вышло, берите MCI.</summary>
        public bool Start()
        {
            int r;
            try
            {
                int dev = IndexOf(Want, Devices());
                r = Open(dev);
                if (r == 0 && dev != WAVE_MAPPER) Used = Want;
                // Выбранный микрофон занят или отвалился — пишем с основного.
                if (r != 0 && dev != WAVE_MAPPER) r = Open(WAVE_MAPPER);
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; return false; }
            if (r != 0) { Error = "waveInOpen вернул " + r + " для всех частот"; return false; }
            LastDataAt = Environment.TickCount;
            if (SpillFor != null)
            {
                try { Spill = SpillFor(OpenedRate); spill = new FileStream(Spill, FileMode.Create, FileAccess.Write, FileShare.Read); }
                catch (Exception e) { Error = "звук на диск не пишется: " + e.Message; spill = null; Spill = ""; }
            }

            int hdrSize = Marshal.SizeOf(typeof(WaveHdr));
            int bufBytes = OpenedRate * BlockAlign * BufferMs / 1000;
            headers = new IntPtr[Buffers];
            buffers = new IntPtr[Buffers];
            for (int i = 0; i < Buffers; i++)
            {
                buffers[i] = Marshal.AllocHGlobal(bufBytes);
                headers[i] = Marshal.AllocHGlobal(hdrSize);
                var h = new WaveHdr { Data = buffers[i], BufferLength = bufBytes };
                Marshal.StructureToPtr(h, headers[i], false);
                waveInPrepareHeader(handle, headers[i], hdrSize);
                waveInAddBuffer(handle, headers[i], hdrSize);
            }
            running = true;
            pump = new Thread(Pump) { IsBackground = true, Name = "VoiceType.Recorder" };
            pump.Start();
            r = waveInStart(handle);
            if (r != 0) { Error = "waveInStart вернул " + r; Stop(); return false; }
            return true;
        }

        /// <summary>Забирать заполненные буферы и тут же отдавать их драйверу обратно.</summary>
        void Pump()
        {
            int hdrSize = Marshal.SizeOf(typeof(WaveHdr));
            while (running)
            {
                bool any = false;
                for (int i = 0; i < headers.Length; i++)
                {
                    if (!running) break;
                    var h = (WaveHdr)Marshal.PtrToStructure(headers[i], typeof(WaveHdr));
                    if ((h.Flags & WHDR_DONE) == 0) continue;
                    Take(h);
                    h.Flags &= ~WHDR_DONE; h.BytesRecorded = 0;
                    Marshal.StructureToPtr(h, headers[i], false);
                    waveInAddBuffer(handle, headers[i], hdrSize);
                    any = true;
                }
                if (!any) Thread.Sleep(20);
            }
        }

        void Take(WaveHdr h)
        {
            if (h.BytesRecorded <= 0) return;
            var chunk = new byte[h.BytesRecorded];
            Marshal.Copy(h.Data, chunk, 0, chunk.Length);
            LastDataAt = Environment.TickCount;
            lock (gate)
            {
                pcm.Write(chunk, 0, chunk.Length);
                if (spill != null)
                {
                    try
                    {
                        spill.Write(chunk, 0, chunk.Length);
                        // Раз в две секунды — до диска, а не только в память Windows:
                        // так звук переживает и зависание всего компьютера.
                        if (Environment.TickCount - spillFlushedAt > 2000) { spill.Flush(true); spillFlushedAt = Environment.TickCount; }
                    }
                    catch { try { spill.Dispose(); } catch { } spill = null; }
                }
            }
        }

        void CloseSpill()
        {
            lock (gate)
            {
                if (spill == null) return;
                try { spill.Flush(true); spill.Dispose(); } catch { }
                spill = null;
            }
        }

        /// <summary>Секунды, что уже собраны, — в пересчёте на реальную частоту.</summary>
        public double SecondsRecorded { get { lock (gate) return pcm.Length / (double)(OpenedRate * BlockAlign); } }

        /// <summary>Сколько миллисекунд драйвер молчит. Больше пары секунд — микрофон пропал.</summary>
        public int SilentMs { get { return Environment.TickCount - LastDataAt; } }

        /// <summary>Остановить и собрать всё, включая неполный последний буфер.</summary>
        public void Stop()
        {
            if (handle == IntPtr.Zero) return;
            running = false;
            try { if (pump != null) pump.Join(500); } catch { }
            waveInStop(handle);
            waveInReset(handle);            // помечает все буферы DONE с тем, что успело записаться
            int hdrSize = Marshal.SizeOf(typeof(WaveHdr));
            for (int i = 0; i < headers.Length; i++)
            {
                var h = (WaveHdr)Marshal.PtrToStructure(headers[i], typeof(WaveHdr));
                if ((h.Flags & WHDR_DONE) != 0) Take(h);
                waveInUnprepareHeader(handle, headers[i], hdrSize);
                Marshal.FreeHGlobal(headers[i]);
                Marshal.FreeHGlobal(buffers[i]);
            }
            headers = new IntPtr[0]; buffers = new IntPtr[0];
            waveInClose(handle);
            handle = IntPtr.Zero;
            CloseSpill();
        }

        /// <summary>Записать WAV: заголовок ровно под наш формат, данные — как есть.</summary>
        public void Save(string path)
        {
            byte[] data;
            lock (gate) data = pcm.ToArray();
            File.WriteAllBytes(path, Wav(Resample(data, OpenedRate, Rate)));
        }

        /// <summary>WAV 16 кГц / 16 бит / моно из сырых отсчётов. Вынесено ради самопроверки.</summary>
        public static byte[] Wav(byte[] data)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new[] { 'R', 'I', 'F', 'F' });
            w.Write(36 + data.Length);
            w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16);
            w.Write((short)1);
            w.Write((short)Channels);
            w.Write(Rate);
            w.Write(BytesPerSec);
            w.Write((short)BlockAlign);
            w.Write((short)Bits);
            w.Write(new[] { 'd', 'a', 't', 'a' });
            w.Write(data.Length);
            w.Write(data);
            w.Flush();
            return ms.ToArray();
        }

        public void Dispose() { Stop(); }
    }
}
