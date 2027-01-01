// Связь с сервером: соединение готовим заранее и держим открытым.
//
// Между «отпустил клавишу» и «текст встал в поле» человек ждёт, и в этом
// ожидании была лишняя доля секунды: каждая диктовка открывала новое
// соединение, а значит заново проходила рукопожатие TLS. Теперь клиент один
// на всю программу, а рукопожатие делается в момент НАЧАЛА записи — пока
// человек говорит, канал уже открыт, и запись уходит по готовому.
using System;
using System.Net.Http;
using System.Threading;

namespace VoiceType
{
    static class Net
    {
        static readonly HttpClient dictate = Make(120);
        static readonly HttpClient quick = Make(20);

        /// <summary>Для отправки записи: распознавание может идти долго.</summary>
        public static HttpClient Dictate { get { return dictate; } }

        /// <summary>Для коротких вопросов: статус, история, расход.</summary>
        public static HttpClient Quick { get { return quick; } }

        static HttpClient Make(int seconds)
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(seconds);
            return c;
        }

        /// <summary>Настройки, которые убирают лишние ожидания на каждом запросе.</summary>
        public static void Tune()
        {
            try
            {
                // POST с файлом по умолчанию сначала спрашивает у сервера разрешение
                // («Expect: 100-continue») и ждёт ответа, прежде чем слать само аудио.
                // Это лишний оборот по сети на каждой диктовке.
                System.Net.ServicePointManager.Expect100Continue = false;
                System.Net.ServicePointManager.UseNagleAlgorithm = false;
                System.Net.ServicePointManager.DefaultConnectionLimit = 8;
            }
            catch { }
        }

        /// <summary>
        /// Открыть соединение заранее, ничего не ожидая в ответ. Вызывается,
        /// когда человек только начал говорить: к концу фразы канал готов.
        /// </summary>
        public static void Warm(string server)
        {
            if (string.IsNullOrEmpty(server)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { quick.GetAsync(server.TrimEnd(new[] { '/' }) + "/health").Wait(4000); }
                catch { }
            });
        }
    }
}
