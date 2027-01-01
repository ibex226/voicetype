// Очередь неотправленных записей — «исходящие», и всё, что страхует от потери звука.
//
// Нет сети (поезд, самолёт, отвалившийся Wi-Fi) — запись не пропадает и не блокирует
// диктовку: файл ложится сюда, человек диктует дальше. Вернулась сеть — записи уходят
// по одной, старые первыми; тексты — в буфер, историю и журнал текстов, в поле не
// вставляем: человек давно не там, где диктовал.
//
// 30.11.2026 пользователь потерял длинную диктовку (программа упала после распознавания)
// и вторую (139 с превратились в одну строку). С тех пор:
//   - очередь до 20 записей, а длинные (от минуты) не вытесняются вовсе;
//   - всё живёт 7 дней, а не сутки;
//   - длинная запись после удачного распознавания тоже лежит 7 дней в «kept»;
//   - звук пишется на диск прямо во время записи (папка «recording»): упала
//     программа или Windows — при следующем запуске запись найдётся и уйдёт;
//   - каждый пришедший текст до вставки ложится в журнал текстов (texts.txt).
// Без WinAPI — правила проверяются в --selftest.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VoiceType
{
    class Outbox
    {
        public const long MaxAgeMs = 7L * 24 * 60 * 60 * 1000;
        /// <summary>Сколько держим в очереди. Длинные записи сверх этого не вытесняются.</summary>
        public const int MaxItems = 20;
        /// <summary>С какой длины запись считается длинной и важной.</summary>
        public const double LongSec = 60;
        const int BytesPerSec = 32000;      // 16 кГц × 16 бит × моно
        const string Sep = "__";
        readonly string dir;
        readonly Func<long> now;

        public class Item
        {
            public string File; public long CreatedAt; public string Context;
            public double Seconds { get { try { return Math.Max(0, new FileInfo(File).Length - 44) / (double)BytesPerSec; } catch { return 0; } } }
            public bool Long { get { return Seconds >= LongSec; } }
        }

        public Outbox(string dir, Func<long> clock = null)
        {
            this.dir = dir;
            now = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            Directory.CreateDirectory(dir);
        }

        public string Dir { get { return dir; } }
        /// <summary>Длинные записи, уже распознанные: на случай, если текст вышел плохим.</summary>
        public string KeptDir { get { return Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\', '/')) ?? dir, "kept"); } }
        /// <summary>Звук идущей записи; после сбоя здесь остаётся то, что успели сказать.</summary>
        public string SpillDir { get { return Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\', '/')) ?? dir, "recording"); } }
        /// <summary>Журнал всех полученных текстов.</summary>
        public string JournalPath { get { return Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\', '/')) ?? dir, "texts.txt"); } }

        static string Safe(string context)
        {
            string safe = System.Text.RegularExpressions.Regex.Replace(context ?? "", "[^A-Za-z0-9._-]", "_");
            return safe.Length > 40 ? safe.Substring(0, 40) : safe;
        }

        static void MoveOrCopy(string from, string to, bool keepSource)
        {
            if (keepSource) { File.Copy(from, to, true); return; }
            try { File.Move(from, to); }
            catch { File.Copy(from, to, true); try { File.Delete(from); } catch { } }
        }

        /// <summary>Положить запись в очередь: файл переносится, не копируется.</summary>
        public Item Add(string audio, string context, long stamp = 0)
        {
            long t = stamp > 0 ? stamp : now();
            string target = Path.Combine(dir, t + Sep + Safe(context) + ".wav");
            while (File.Exists(target)) { t++; target = Path.Combine(dir, t + Sep + Safe(context) + ".wav"); }
            MoveOrCopy(audio, target, false);
            Trim();
            return new Item { File = target, CreatedAt = t, Context = context ?? "" };
        }

        /// <summary>Сверх MaxItems выбрасываем самые старые короткие. Длинные не трогаем.</summary>
        void Trim()
        {
            var all = Items();
            int extra = all.Count - MaxItems;
            foreach (var it in all)
            {
                if (extra <= 0) break;
                if (it.Long) continue;
                Remove(it); extra--;
            }
        }

        /// <summary>Все записи очереди, старые первыми. Просроченные удаляются по дороге.</summary>
        public List<Item> Items() { return List(dir); }

        List<Item> List(string folder)
        {
            var list = new List<Item>();
            if (!Directory.Exists(folder)) return list;
            long cutoff = now() - MaxAgeMs;
            foreach (string f in Directory.GetFiles(folder, "*.wav"))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                int i = name.IndexOf(Sep, StringComparison.Ordinal);
                long stamp;
                if (i < 0 || !long.TryParse(name.Substring(0, i), out stamp)) continue;
                if (stamp < cutoff) { try { File.Delete(f); } catch { } continue; }
                list.Add(new Item { File = f, CreatedAt = stamp, Context = name.Substring(i + Sep.Length).Replace('_', ' ') });
            }
            list.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
            return list;
        }

        public int Count { get { return Items().Count; } }
        public void Remove(Item it) { try { File.Delete(it.File); } catch { } }

        // ------------------------------------------------------------ длинные записи
        /// <summary>
        /// Длинная запись распознана — копию звука держим 7 дней. Текст вышел куцым
        /// или пропал — её можно распознать заново (меню «Распознать заново…»).
        /// </summary>
        public void Keep(string audio, string context, bool move = false)
        {
            Directory.CreateDirectory(KeptDir);
            long t = now();
            while (File.Exists(Path.Combine(KeptDir, t + Sep + Safe(context) + ".wav"))) t++;
            MoveOrCopy(audio, Path.Combine(KeptDir, t + Sep + Safe(context) + ".wav"), !move);
            List(KeptDir);       // заодно вычистить просроченные
        }

        public List<Item> Kept() { return List(KeptDir); }

        // ------------------------------------------------------------ звук на диске во время записи
        /// <summary>Файл, куда Recorder пишет сырой звук: в имени время и частота.</summary>
        public string NewSpill(int rate)
        {
            Directory.CreateDirectory(SpillDir);
            return Path.Combine(SpillDir, now() + Sep + rate + ".pcm");
        }

        /// <summary>
        /// Найти записи, оборванные сбоем, и переложить в очередь как WAV 16 кГц.
        /// Вызывать при запуске, пока ничего не пишется. Возвращает, сколько нашлось.
        /// </summary>
        public int RecoverSpills(Action<string> say = null, int minAgeSec = 15)
        {
            if (!Directory.Exists(SpillDir)) return 0;
            int n = 0;
            foreach (string f in Directory.GetFiles(SpillDir, "*.pcm"))
            {
                try
                {
                    // Свежий файл может писать вторая запущенная копия — не трогаем.
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalSeconds < minAgeSec) continue;
                    string name = Path.GetFileNameWithoutExtension(f);
                    int i = name.IndexOf(Sep, StringComparison.Ordinal);
                    long stamp; int rate;
                    if (i < 0 || !long.TryParse(name.Substring(0, i), out stamp)
                        || !int.TryParse(name.Substring(i + Sep.Length), out rate) || rate <= 0) { File.Delete(f); continue; }
                    byte[] pcm = File.ReadAllBytes(f);
                    if (pcm.Length % 2 == 1) Array.Resize(ref pcm, pcm.Length - 1);
                    // Меньше секунды — нечего спасать.
                    if (pcm.Length < rate * 2) { File.Delete(f); continue; }
                    string wav = f + ".wav";
                    File.WriteAllBytes(wav, Recorder.Wav(Recorder.Resample(pcm, rate, Recorder.Rate)));
                    Add(wav, "recovered", stamp);
                    File.Delete(f);
                    n++;
                    if (say != null) say("найдена оборванная запись " + (pcm.Length / (rate * 2.0)).ToString("0") + " с — в очередь");
                }
                catch (Exception e) { if (say != null) say("оборванную запись не прочитать: " + e.Message); }
            }
            return n;
        }

        // ------------------------------------------------------------ журнал текстов
        /// <summary>Записать текст в журнал ДО вставки: что бы ни случилось дальше, он есть.</summary>
        public void Journal(string text, double seconds, string context, string note = "")
        {
            try
            {
                var fi = new FileInfo(JournalPath);
                if (fi.Exists && fi.Length > 2000000)
                {
                    string old = JournalPath + ".old";
                    try { File.Delete(old); } catch { }
                    File.Move(JournalPath, old);
                }
                var when = DateTimeOffset.FromUnixTimeMilliseconds(now()).ToLocalTime();
                File.AppendAllText(JournalPath,
                    when.ToString("yyyy-MM-dd HH:mm:ss") + " | " + seconds.ToString("0") + " с | " + (context ?? "") +
                    (note.Length > 0 ? " | " + note : "") + "\r\n" + text + "\r\n\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>
        /// Текста подозрительно мало для такой длины: обычная речь — 10–15 знаков
        /// в секунду, а 30.11.2026 из 139 с вышел 131 знак.
        /// </summary>
        public static bool TooShort(string text, double seconds)
        {
            return seconds >= 30 && (text ?? "").Trim().Length < seconds * 3;
        }
    }
}
