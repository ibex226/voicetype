// Обновление программы одной кнопкой.
//
// Раньше это был ручной обряд: выйти из программы, скачать файл, заменить,
// запустить. Windows не даёт записать .exe поверх работающего, копирование молча
// не проходит — и человек остаётся на старой версии, уверенный, что обновился.
// Здесь программа скачивает новый файл сама, а подменяет его крошечный сценарий,
// который дожидается выхода программы и запускает её заново.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceType
{
    static class Update
    {
        /// <summary>Что сервер говорит о Windows-сборке: отметка времени и номер версии.</summary>
        public static bool ServerInfo(Config cfg, out long stamp, out string version)
        {
            stamp = 0; version = "";
            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(15);
                    var req = new HttpRequestMessage(HttpMethod.Get,
                        cfg.Server.TrimEnd(new[] { '/' }) + "/v1/app");
                    req.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                    var resp = client.SendAsync(req).Result;
                    if (!resp.IsSuccessStatusCode) return false;
                    string body = resp.Content.ReadAsStringAsync().Result;
                    var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
                    object w;
                    if (!root.TryGetValue("windows_exe", out w)) return false;
                    var d = w as Dictionary<string, object>;
                    if (d == null) return false;
                    object up, ver;
                    if (d.TryGetValue("updated", out up) && up != null) stamp = Convert.ToInt64(up);
                    if (d.TryGetValue("version", out ver) && ver != null) version = Convert.ToString(ver).Trim();
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Когда собрана программа на сервере. 0 — узнать не вышло.</summary>
        public static long ServerStamp(Config cfg)
        {
            long stamp; string ver;
            ServerInfo(cfg, out stamp, out ver);
            return stamp;
        }

        /// <summary>Разбор «1.45» в пару чисел. false — строка не похожа на версию.</summary>
        public static bool ParseVersion(string s, out int major, out int minor)
        {
            major = 0; minor = 0;
            if (string.IsNullOrEmpty(s)) return false;
            string[] p = s.Trim().TrimStart(new[] { 'v', 'V' }).Split(new[] { '.' });
            if (p.Length < 2) return false;
            return int.TryParse(p[0], out major) && int.TryParse(p[1], out minor);
        }

        /// <summary>true, если версия a новее версии b. Не разобрали — вернёт false через ok.</summary>
        public static bool Newer(string a, string b, out bool ok)
        {
            int a1, a2, b1, b2;
            bool okA = ParseVersion(a, out a1, out a2);
            bool okB = ParseVersion(b, out b1, out b2);
            ok = okA && okB;
            if (!ok) return false;
            return a1 > b1 || (a1 == b1 && a2 > b2);
        }

        /// <summary>
        /// Есть ли новее. Сначала по номеру версии с сервера; нет поля — по старой
        /// отметке времени (запас в минуту — на разницу часов).
        /// </summary>
        public static bool Available(Config cfg, out string newVersion)
        {
            long stamp; string ver;
            newVersion = "";
            if (!ServerInfo(cfg, out stamp, out ver)) return false;
            bool ok;
            bool newer = Newer(ver, Build.Version, out ok);
            if (ok)
            {
                if (newer) newVersion = ver;
                return newer;
            }
            bool byStamp = stamp > 0 && stamp > Build.Stamp + 60;
            if (byStamp) newVersion = "";
            return byStamp;
        }

        public static bool Available(Config cfg)
        {
            string v;
            return Available(cfg, out v);
        }

        /// <summary>
        /// Скачать и заменить. Возвращает false с объяснением, если не вышло —
        /// программа при этом остаётся рабочей, старый файл не тронут.
        /// </summary>
        public static bool Run(Config cfg, out string why)
        {
            why = "";
            string exe = Application.ExecutablePath;
            string dir = Path.GetDirectoryName(exe) ?? ".";
            string fresh = Path.Combine(Path.GetTempPath(), "VoiceType-new.exe");
            string script = Path.Combine(Path.GetTempPath(), "voicetype-update.cmd");
            try
            {
                // Проверяем право записи ДО скачивания: программа может лежать
                // в Program Files, куда без прав администратора не положишь.
                string probe = Path.Combine(dir, "vt-write-test.tmp");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
            }
            catch
            {
                why = L.T("Нет прав на папку с программой. Перенесите её, например в C:\\VoiceType.");
                return false;
            }

            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(120);
                    var req = new HttpRequestMessage(HttpMethod.Get,
                        cfg.Server.TrimEnd(new[] { '/' }) + "/download/windows-exe");
                    req.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                    var resp = client.SendAsync(req).Result;
                    if (!resp.IsSuccessStatusCode)
                    {
                        why = L.T("сервер вернул ") + (int)resp.StatusCode;
                        return false;
                    }
                    byte[] data = resp.Content.ReadAsByteArrayAsync().Result;
                    // Подозрительно маленький файл — это не программа, а страница ошибки.
                    if (data.Length < 50000)
                    {
                        why = L.T("Скачался неполный файл.");
                        return false;
                    }
                    File.WriteAllBytes(fresh, data);
                }
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                why = inner.Message;
                return false;
            }

            try
            {
                // Свой текст в сценарии — только латиница, но путь к программе может
                // быть русским (C:\Пользователи\…). Пишем в кодировке консоли; если
                // её в системе нет, берём системную, и лишь в крайнем случае — обычную.
                // Пишем байтами: WriteAllText в UTF-8 ставит в начало метку порядка
                // байтов, а cmd спотыкается о неё перед самой первой строкой.
                File.WriteAllBytes(script, CmdEncoding().GetBytes(Script(exe, fresh)));
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
                {
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
                Log.Say("обновление: скачано, запускаю замену файла");
                return true;
            }
            catch (Exception e)
            {
                why = e.Message;
                return false;
            }
        }

        static System.Text.Encoding CmdEncoding()
        {
            try { return System.Text.Encoding.GetEncoding(866); } catch { }
            try { return System.Text.Encoding.Default; } catch { }
            return System.Text.Encoding.ASCII;
        }

        public static string Script(string exe, string fresh)
        {
            return
                "@echo off\r\n" +
                "set N=0\r\n" +
                ":wait\r\n" +
                "set /a N=%N%+1\r\n" +
                "if %N% GTR 40 goto fail\r\n" +
                "ping -n 2 127.0.0.1 >nul\r\n" +
                "copy /y \"" + fresh + "\" \"" + exe + "\" >nul 2>&1\r\n" +
                "if errorlevel 1 goto wait\r\n" +
                "start \"\" \"" + exe + "\"\r\n" +
                "del \"" + fresh + "\" >nul 2>&1\r\n" +
                "goto end\r\n" +
                ":fail\r\n" +
                "start \"\" \"" + exe + "\"\r\n" +
                ":end\r\n" +
                "del \"%~f0\" >nul 2>&1\r\n";
        }
    }
}
