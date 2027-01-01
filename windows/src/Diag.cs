// Отправка журнала на сервер без открытия программы: VoiceType.exe --sendlog
using System;
using System.IO;
using System.Net.Http;
using System.Text;

namespace VoiceType
{
    static class Diag
    {
        public static int SendLogAndExit()
        {
            try
            {
                System.Net.ServicePointManager.SecurityProtocol =
                    (System.Net.SecurityProtocolType)3072 | (System.Net.SecurityProtocolType)12288;
            }
            catch { }

            var cfg = Config.Load();
            var sb = new StringBuilder();
            sb.AppendLine("=== отправлено командой --sendlog ===");
            sb.AppendLine("версия Windows: " + Environment.OSVersion);
            sb.AppendLine(".NET: " + Environment.Version);
            sb.AppendLine("настройки: " + cfg.Path);
            sb.AppendLine("сервер: " + cfg.Server + ", токен " + (string.IsNullOrEmpty(cfg.Token) ? "пустой" : "есть"));
            sb.AppendLine("клавиши: " + cfg.TriggerLabel);
            sb.AppendLine();
            sb.AppendLine("=== журнал запуска ===");
            try { sb.AppendLine(File.ReadAllText(Log.Path)); }
            catch (Exception e) { sb.AppendLine("журнала нет: " + e.Message); }

            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(25);
                    var req = new HttpRequestMessage(HttpMethod.Post,
                        cfg.Server.TrimEnd(new[] { '/' }) + "/v1/log?source=windows-cmd");
                    req.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                    req.Content = new StringContent(sb.ToString(), Encoding.UTF8, "text/plain");
                    var resp = client.SendAsync(req).Result;
                    Console.WriteLine(resp.IsSuccessStatusCode
                        ? "Журнал отправлен разработчику."
                        : "Сервер отказал: " + (int)resp.StatusCode);
                    return resp.IsSuccessStatusCode ? 0 : 1;
                }
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                Console.WriteLine("Не удалось отправить: " + inner.Message);
                return 1;
            }
        }
    }
}
