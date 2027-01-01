// Сигналы начала и конца записи.
//
// Раньше звучал Console.Beep — это прямоугольная волна на системном динамике:
// резкий щелчок на входе и на выходе, в наушниках бьёт по ушам. Здесь синус
// с плавным нарастанием и затуханием: щелчков нет, потому что волна начинается
// и заканчивается в нуле. Файл собираем в памяти и отдаём стандартному
// проигрывателю Windows — ничего доустанавливать не нужно.
using System;
using System.IO;
using System.Media;

namespace VoiceType
{
    static class Sound
    {
        const int Rate = 44100;

        static SoundPlayer up, down, cancel, pasted;

        /// <summary>Запись началась: мягкий подъём.</summary>
        public static void Start() { Play(ref up, 520, 700, 170, 0.22); }

        /// <summary>Запись закончилась: такой же спуск.</summary>
        public static void Stop() { Play(ref down, 700, 520, 190, 0.20); }

        /// <summary>Запись отменена: спуск ниже и короче, чтобы не спутать с обычным концом.</summary>
        public static void Cancel() { Play(ref cancel, 480, 300, 160, 0.18); }

        /// <summary>Текст вставлен: короткий высокий «тик», выше и короче сигналов записи.</summary>
        public static void Pasted() { Play(ref pasted, 1050, 1250, 70, 0.16); }

        static void Play(ref SoundPlayer slot, double f1, double f2, int ms, double vol)
        {
            try
            {
                if (slot == null) slot = new SoundPlayer(new MemoryStream(Wav(f1, f2, ms, vol)));
                slot.Play();
            }
            catch { }
        }

        /// <summary>WAV в памяти: 16 бит, моно. Громкость — доля от максимума.</summary>
        public static byte[] Wav(double f1, double f2, int ms, double vol)
        {
            int n = Rate * ms / 1000;
            int attack = Rate * 25 / 1000;          // 25 мс на плавный вход
            if (attack > n / 2) attack = n / 2;
            var pcm = new short[n];
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = n > 1 ? (double)i / (n - 1) : 0;
                double f = f1 + (f2 - f1) * t;
                phase += 2 * Math.PI * f / Rate;

                // Вход — четверть косинуса, выход — затухание почти до нуля.
                double env = i < attack ? 0.5 - 0.5 * Math.Cos(Math.PI * i / attack) : 1.0;
                if (n > attack) env *= Math.Exp(-3.5 * (double)Math.Max(0, i - attack) / (n - attack));

                double v = Math.Sin(phase) * env * vol;
                if (v > 1) v = 1; else if (v < -1) v = -1;
                pcm[i] = (short)(v * short.MaxValue);
            }

            var ms2 = new MemoryStream();
            var w = new BinaryWriter(ms2);
            int bytes = n * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' });
            w.Write(36 + bytes);
            w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16);                 // длина блока формата
            w.Write((short)1);           // PCM
            w.Write((short)1);           // моно
            w.Write(Rate);
            w.Write(Rate * 2);           // байт в секунду
            w.Write((short)2);           // байт на кадр
            w.Write((short)16);          // бит на отсчёт
            w.Write(new[] { 'd', 'a', 't', 'a' });
            w.Write(bytes);
            foreach (short v in pcm) w.Write(v);
            w.Flush();
            return ms2.ToArray();
        }
    }
}
