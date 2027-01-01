// Скачивание модели офлайн-распознавания из кабинета с показом хода.
//
// Файл большой (180 МБ), поэтому качаем во временное имя и переименовываем только
// когда всё дошло и размер сошёлся с заявленным сервером: оборванная загрузка не
// должна выглядеть как готовая модель. Отменяется кнопкой.
using System;
using System.IO;
using System.Net.Http;
using System.Threading;

namespace VoiceType
{
    class ModelDownload
    {
        public Action<long, long> Progress;   // получено, всего
        public volatile bool Cancel;

        public void Run(string server, string token)
        {
            Directory.CreateDirectory(Offline.ModelDir);
            string tmp = Offline.ModelPath + ".part";
            var req = new HttpRequestMessage(HttpMethod.Get, server.TrimEnd(new[] { '/' }) + "/download/model");
            if (!string.IsNullOrEmpty(token))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
            using (var resp = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).Result)
            {
                if (!resp.IsSuccessStatusCode) throw new Exception(L.T("сервер вернул ") + (int)resp.StatusCode);
                long total = resp.Content.Headers.ContentLength ?? 0;
                using (var src = resp.Content.ReadAsStreamAsync().Result)
                using (var dst = File.Create(tmp))
                {
                    var buf = new byte[256 * 1024]; long got = 0; int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (Cancel) throw new OperationCanceledException();
                        dst.Write(buf, 0, n); got += n;
                        if (Progress != null) Progress(got, total);
                    }
                    if (total > 0 && got != total) throw new Exception(L.T("загрузка оборвалась: ") + got + " / " + total);
                }
            }
            try { File.Delete(Offline.ModelPath); } catch { }
            File.Move(tmp, Offline.ModelPath);
            Offline.Unload();
        }
    }
}
