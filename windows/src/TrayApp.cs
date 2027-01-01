// Значок в трее, запись, отправка на сервер и вставка текста.
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Collections.Generic;

namespace VoiceType
{
    class TrayApp : ApplicationContext
    {
        enum State { Idle, Rec, Busy }

        Config cfg;
        NotifyIcon tray;
        ToolStripMenuItem miInfo, miUpdate;
        readonly List<KeyValuePair<ToolStripMenuItem, string>> menuItems =
            new List<KeyValuePair<ToolStripMenuItem, string>>();
        State state = State.Idle;
        HotKey hotkey;
        System.Windows.Forms.Timer pump;
        string wav;
        DateTime startedAt;
        IntPtr target = IntPtr.Zero;
        readonly ConcurrentQueue<Action> done = new ConcurrentQueue<Action>();
        Indicator indicator;
        /// <summary>Очередь записей, которые не удалось отправить.</summary>
        Outbox outbox;
        bool flushing;
        Icon iconQueue; int iconQueueN = -1;
        /// <summary>Запись через waveIn; null — пишем через MCI.</summary>
        Recorder rec;
        /// <summary>Распознавание отменили, пока оно шло: пришедший текст выбрасываем.</summary>
        bool dropResult;
        SettingsForm settings;
        int pendingStart;   // когда начать запись в режиме удержания
        readonly Router router = new Router();
        bool paused;                 // сервер на паузе: идёт обновление
        string pauseNote = "";
        int nextStatusAt;            // когда снова спросить сервер

        public TrayApp(bool autostart = false)
        {
            cfg = Config.Load();
            L.Cur = cfg.UiLang;
            Log.Say("настройки прочитаны: " + cfg.Path + ", сервер " + cfg.Server +
                ", токен " + (string.IsNullOrEmpty(cfg.Token) ? "пустой" : "есть"));
            wav = Path.Combine(Path.GetTempPath(), "voicetype_rec.wav");

            var menu = new ContextMenuStrip();
            miInfo = new ToolStripMenuItem(L.T("Запуск: ") + cfg.TriggerLabel) { Enabled = false };
            menu.Items.Add(miInfo);
            menu.Items.Add(new ToolStripSeparator());
            var miSettings = new ToolStripMenuItem(L.T("Настройки…"));
            miSettings.Click += delegate { ShowSettings(); };
            menu.Items.Add(miSettings);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miSettings, "Настройки…"));
            var miTest = new ToolStripMenuItem(L.T("Проверить микрофон и сервер"));
            miTest.Click += delegate { SelfCheck(); };
            menu.Items.Add(miTest);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miTest, "Проверить микрофон и сервер"));
            var miFlush = new ToolStripMenuItem(L.T("Отправить отложенные записи"));
            miFlush.Click += delegate { FlushOutbox(true); };
            menu.Items.Add(miFlush);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miFlush, "Отправить отложенные записи"));
            var miAgain = new ToolStripMenuItem(L.T("Распознать заново последнюю длинную запись"));
            miAgain.Click += delegate { RecognizeAgain(); };
            menu.Items.Add(miAgain);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miAgain, "Распознать заново последнюю длинную запись"));
            var miTexts = new ToolStripMenuItem(L.T("Журнал текстов"));
            miTexts.Click += delegate
            {
                try
                {
                    if (!File.Exists(outbox.JournalPath)) File.WriteAllText(outbox.JournalPath, "");
                    System.Diagnostics.Process.Start("notepad.exe", "\"" + outbox.JournalPath + "\"");
                }
                catch { }
            };
            menu.Items.Add(miTexts);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miTexts, "Журнал текстов"));
            var miReport = new ToolStripMenuItem(L.T("Сообщить о проблеме…"));
            miReport.Click += delegate { Report(); };
            menu.Items.Add(miReport);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miReport, "Сообщить о проблеме…"));
            var miSend = new ToolStripMenuItem(L.T("Отправить журнал разработчику"));
            miSend.Click += delegate { SendLog(null, false); };
            menu.Items.Add(miSend);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miSend, "Отправить журнал разработчику"));
            miUpdate = new ToolStripMenuItem(L.T("Проверить обновления"));
            miUpdate.Click += delegate { DoUpdate(); };
            menu.Items.Add(miUpdate);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miUpdate, "Проверить обновления"));
            menu.Items.Add(new ToolStripMenuItem("VoiceType " + Build.Version) { Enabled = false });

            var miLog = new ToolStripMenuItem(L.T("Показать журнал"));
            miLog.Click += delegate
            {
                try { System.Diagnostics.Process.Start("notepad.exe", Log.Path); } catch { }
            };
            menu.Items.Add(miLog);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miLog, "Показать журнал"));
            var miCabinet = new ToolStripMenuItem(L.T("Личный кабинет"));
            miCabinet.Click += delegate { OpenUrl(cfg.Server); };
            menu.Items.Add(miCabinet);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miCabinet, "Личный кабинет"));
            menu.Items.Add(new ToolStripSeparator());
            var miExit = new ToolStripMenuItem(L.T("Выход"));
            miExit.Click += delegate { Quit(); };
            menu.Items.Add(miExit);
            menuItems.Add(new KeyValuePair<ToolStripMenuItem, string>(miExit, "Выход"));

            tray = new NotifyIcon
            {
                Icon = IconFor(State.Idle),
                Visible = true,
                ContextMenuStrip = menu,
                Text = "VoiceType — " + cfg.TriggerLabel,
            };
            tray.DoubleClick += delegate { ShowSettings(); };
            tray.BalloonTipClicked += delegate
            {
                if (updateBalloon) { updateBalloon = false; DoUpdate(); }
            };
            Log.Say("значок в трее создан");

            indicator = new Indicator();
            outbox = new Outbox(Path.Combine(Path.GetDirectoryName(Config.FindPath()) ?? Path.GetTempPath(), "outbox"));
            indicator.OnCancel = delegate { CancelByUser(); };
            // Прошлый запуск упал посреди записи или до ответа сервера — звук остался
            // на диске. Перекладываем в очередь: уйдёт сам, как только будет сеть.
            int found = outbox.RecoverSpills(Log.Say);
            if (found > 0)
                Notify(L.T("Найдена оборванная запись"),
                       L.T("Программа закрылась посреди диктовки. Звук сохранён и уйдёт на распознавание; текст — в буфер и журнал текстов."));

            pump = new System.Windows.Forms.Timer { Interval = 25 };
            pump.Tick += Pump;
            pump.Start();

            ArmTrigger();

            // Программа живёт в трее и окна не имеет. Если её запустили руками, человек
            // ждёт увидеть интерфейс — показываем настройки. При автозапуске не мешаем.
            bool signedIn = !string.IsNullOrEmpty(cfg.Token);
            if (!signedIn || !autostart)
            {
                Log.Say(signedIn ? "запуск вручную — показываю настройки"
                                 : "вход не выполнен, открываю настройки");
                ShowSettings();
            }
            if (signedIn)
                Notify(L.T("VoiceType работает"), L.T("Диктовка: ") + cfg.TriggerLabel +
                    L.T(". Значок — в трее у часов."));
            else
                // Без входа программа бесполезна — говорим об этом прямо, а не молча
                // открываем настройки и ждём, что человек догадается сам.
                MessageBox.Show(
                    L.T("Войдите логином и паролем — теми же, что и на сайте.\n\n"
                      + "Без входа диктовка работать не будет: программа не сможет\n"
                      + "отправить запись на распознавание.\n\n"
                      + "Настройки → «Войти логином и паролем»."),
                    "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Information);

            // Две копии дерутся за микрофон и обе реагируют на клавиши.
            try
            {
                int copies = System.Diagnostics.Process.GetProcessesByName(
                    System.IO.Path.GetFileNameWithoutExtension(Application.ExecutablePath)).Length;
                Log.Say("копий программы запущено: " + copies);
                if (copies > 1)
                    MessageBox.Show("Запущено несколько копий VoiceType (" + copies + ").\n\n" +
                        "Из-за этого микрофон может быть занят, а клавиши срабатывать дважды.\n" +
                        "Закройте лишние: Диспетчер задач → VoiceType → Снять задачу.",
                        "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        // ------------------------------------------------------------ значок
        // Тот же знак, что на сайте: звуковая дорожка в фирменных цветах.
        // Простой кружок в трее ни о чём не говорил, а среди чужих значков терялся.
        // Значки рисуем один раз: каждый вызов Icon.FromHandle занимает ресурс Windows.
        static Icon iconIdle, iconRec, iconBusy;

        static Icon Tile(Color back, Color bar)
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(back))
                using (var path = Rounded(0, 0, 32, 32, 7))
                    g.FillPath(b, path);
                // Пять столбиков разной высоты — в 16 точках читаются, микрофон нет.
                int[] h = { 9, 16, 23, 16, 9 };
                using (var b = new SolidBrush(bar))
                    for (int i = 0; i < 5; i++)
                    {
                        int x = 5 + i * 5;
                        using (var path = Rounded(x, (32 - h[i]) / 2, 3, h[i], 1))
                            g.FillPath(b, path);
                    }
            }
            IntPtr h2 = bmp.GetHicon();
            var icon = (Icon)Icon.FromHandle(h2).Clone();
            DestroyIcon(h2);
            bmp.Dispose();
            return icon;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static GraphicsPath Rounded(int x, int y, int w, int h, int r)
        {
            var p = new GraphicsPath();
            if (r <= 0) { p.AddRectangle(new Rectangle(x, y, w, h)); return p; }
            int d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Значок покоя с цифрой: сколько записей ждут сети.</summary>
        Icon QueueIcon(int n)
        {
            if (iconQueue != null && iconQueueN == n) return iconQueue;
            try
            {
                var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(Brand.Navy)) g.FillEllipse(b, 1, 1, 30, 30);
                    using (var b = new SolidBrush(Color.FromArgb(0xD3, 0x2F, 0x2F))) g.FillEllipse(b, 14, 0, 18, 18);
                    using (var f = new Font("Segoe UI", n > 9 ? 7f : 9f, FontStyle.Bold))
                    using (var w = new SolidBrush(Color.White))
                    {
                        var sz = g.MeasureString(n > 9 ? "9+" : n.ToString(), f);
                        g.DrawString(n > 9 ? "9+" : n.ToString(), f, w, 23 - sz.Width / 2, 9 - sz.Height / 2);
                    }
                }
                iconQueue = Icon.FromHandle(bmp.GetHicon()); iconQueueN = n;
                return iconQueue;
            }
            catch { return IconFor(State.Idle); }
        }

        /// <summary>Значок под состояние: обычный, красный «идёт запись», оранжевый «распознаю».</summary>
        static Icon IconFor(State s)
        {
            try
            {
                if (s == State.Rec)
                    return iconRec ?? (iconRec = Tile(Brand.Rec, Color.White));
                if (s == State.Busy)
                    return iconBusy ?? (iconBusy = Tile(Brand.Orange, Brand.Navy));
                return iconIdle ?? (iconIdle = Tile(Brand.Navy, Brand.Orange));
            }
            catch { return SystemIcons.Application; }
        }

        void SetState(State s)
        {
            state = s;
            // Перехватчик клавиш ловит Esc только пока идёт диктовка.
            Trig.Recording = (s == State.Rec || s == State.Busy);
            tray.Icon = IconFor(s);
            if (s == State.Idle && outbox != null && outbox.Count > 0) tray.Icon = QueueIcon(outbox.Count);
            if (s == State.Idle)
                tray.Text = string.IsNullOrEmpty(cfg.Token)
                    ? "VoiceType — " + L.T("вход не выполнен")
                    : "VoiceType — " + cfg.TriggerLabel;
            else if (s == State.Rec) tray.Text = L.T("VoiceType — идёт запись…");
            else tray.Text = L.T("VoiceType — распознаю…");

            // Полоска на экране: без неё не видно, идёт запись или нет.
            try
            {
                if (s == State.Rec) indicator.ShowRecording();
                else if (s == State.Busy) indicator.ShowBusy();
                else indicator.Done();
            }
            catch { }
        }

        void Notify(string title, string text)
        {
            updateBalloon = false;
            try { tray.ShowBalloonTip(2500, title, text, ToolTipIcon.Info); } catch { }
        }

        bool updateBalloon;          // последняя подсказка — про обновление: щелчок по ней обновляет
        int nextUpdateCheckAt;       // следующая проверка обновления, TickCount

        void NotifyUpdate(string ver)
        {
            string text = string.IsNullOrEmpty(ver)
                ? L.T("Вышло обновление — нажмите, чтобы обновить")
                : L.T("Вышло обновление ") + ver + L.T(" — нажмите, чтобы обновить");
            try
            {
                tray.ShowBalloonTip(10000, "VoiceType", text, ToolTipIcon.Info);
                updateBalloon = true;
            }
            catch { }
        }

        /// <summary>Не повторять одно и то же уведомление чаще раза в сутки (помнит и после перезапуска).</summary>
        bool UpdateNoticeDue(string ver)
        {
            try
            {
                string f = Path.Combine(Path.GetDirectoryName(cfg.Path) ?? ".", "update_notice.txt");
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                if (File.Exists(f))
                {
                    string[] p = File.ReadAllText(f).Trim().Split(new[] { '|' });
                    long t;
                    if (p.Length == 2 && p[0] == ver && long.TryParse(p[1], out t) && now - t < 86400)
                        return false;
                }
                File.WriteAllText(f, ver + "|" + now);
            }
            catch { }
            return true;
        }

        /// <summary>
        /// Разворачивает обёртки исключений: без этого пользователь видит бесполезное
        /// «One or more errors occurred», а настоящая причина спрятана внутри.
        /// </summary>
        static string Explain(Exception e)
        {
            var inner = e;
            int depth = 0;
            while (inner.InnerException != null && depth++ < 5) inner = inner.InnerException;
            return inner.Message;
        }

        static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(url); } catch { }
        }

        // ------------------------------------------------------------ триггер
        void ArmTrigger()
        {
            if (hotkey != null) { hotkey.Dispose(); hotkey = null; }
            try
            {
                // Один механизм на все случаи: и одиночное нажатие, и двойное, и удержание,
                // и сочетания любой длины. Разбор нажатий — в классе Trigger.
                var list = new System.Collections.Generic.List<Trigger>();
                var names = new System.Collections.Generic.List<string>();
                var said = new System.Collections.Generic.List<string>();

                var t1 = new Trigger(cfg.TriggerKey, cfg.TriggerType, cfg.DoubleTapMs, cfg.HoldMinMs);
                list.Add(t1); names.Add("A"); said.Add(t1.Describe());

                if (cfg.Trigger2On)
                {
                    var t2 = new Trigger(cfg.Trigger2Key, cfg.Trigger2Type, cfg.DoubleTapMs, cfg.HoldMinMs);
                    list.Add(t2); names.Add("B"); said.Add(t2.Describe());
                }

                // Отдельные распознаватели «одиночное нажатие того же сочетания» —
                // ими можно закончить запись, не повторяя двойное нажатие.
                if (cfg.StopBySingle)
                {
                    if (cfg.TriggerType == Trigger.DOUBLE)
                    {
                        list.Add(new Trigger(cfg.TriggerKey, Trigger.TAP, cfg.DoubleTapMs, cfg.HoldMinMs));
                        names.Add("S");
                    }
                    if (cfg.Trigger2On && cfg.Trigger2Type == Trigger.DOUBLE)
                    {
                        list.Add(new Trigger(cfg.Trigger2Key, Trigger.TAP, cfg.DoubleTapMs, cfg.HoldMinMs));
                        names.Add("S");
                    }
                }

                Trig.EscCancels = cfg.EscCancel;
                Trig.Start(list.ToArray(), names.ToArray(), cfg.SwallowKey);
                Log.Say("слежу за клавишами: " + string.Join(" и ", said.ToArray()) +
                        (cfg.StopBySingle ? "; закончить можно одиночным нажатием" : ""));
            }
            catch (Exception e)
            {
                Log.Say("не понял клавишу: " + e.Message);
                MessageBox.Show(e.Message + "\nОткройте настройки и задайте клавишу заново.",
                    "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            miInfo.Text = L.T("Запуск: ") + cfg.TriggerLabel;
        }

        void Pump(object sender, EventArgs e)
        {
            string ev;
            while ((ev = Trig.Next()) != null) OnTrigger(ev);
            if (pendingStart != 0 && Environment.TickCount >= pendingStart)
            {
                pendingStart = 0;
                if (state == State.Idle) { router.Started(router.PendingTag, Environment.TickCount); StartRec(); }
            }
            Action a;
            while (done.TryDequeue(out a)) a();

            // Микрофон пропал посреди записи (гарнитура отключилась): драйвер перестал
            // отдавать звук. Ждать дальше бессмысленно — отдаём то, что успело записаться,
            // и говорим человеку, что случилось. Следующая запись возьмёт новый микрофон
            // по умолчанию сама: устройство открывается заново на каждую запись.
            if (state == State.Rec && rec != null && rec.SilentMs > 3000)
            {
                Log.Say("микрофон перестал отдавать звук " + rec.SilentMs + " мс — останавливаю запись");
                Notify(L.T("Микрофон пропал"), L.T("Запись остановлена. Следующая пойдёт с микрофона, который сейчас основной."));
                router.Dropped(Environment.TickCount);
                StopRec();
            }

            // Раз в две минуты спрашиваем сервер, не на паузе ли он. Так человек
            // видит «идёт обновление» заранее, а не после неудачной диктовки.
            if (Environment.TickCount >= nextStatusAt)
            {
                bool first = nextStatusAt == 0;
                nextStatusAt = Environment.TickCount + 120000;
                ThreadPool.QueueUserWorkItem(delegate { CheckStatus(); });
                // Про обновление спрашиваем один раз при запуске, не каждые две минуты.
                if (first) ThreadPool.QueueUserWorkItem(delegate { CheckUpdate(true); });
            }
            // Дальше проверяем раз в 6 часов.
            if (nextUpdateCheckAt == 0) nextUpdateCheckAt = Environment.TickCount + 6 * 3600 * 1000;
            else if (Environment.TickCount - nextUpdateCheckAt >= 0)
            {
                nextUpdateCheckAt = Environment.TickCount + 6 * 3600 * 1000;
                ThreadPool.QueueUserWorkItem(delegate { CheckUpdate(false); });
            }
        }

        void OnTrigger(string tagged)
        {
            int colon = tagged.IndexOf(':');
            string tag = colon > 0 ? tagged.Substring(0, colon) : "A";
            string what = colon > 0 ? tagged.Substring(colon + 1) : tagged;

            // Esc — не способ запуска, а отмена: обрабатываем до всякой логики способов.
            if (tag == "ESC")
            {
                if (state == State.Rec || state == State.Busy) CancelByUser();
                return;
            }

            if (what == "HOOKFAIL")
            {
                Notify("VoiceType", "Не удалось перехватить клавишу (" + Trig.LastError +
                    "). Откройте настройки и выберите «Сочетание клавиш».");
                return;
            }

            int st = state == State.Idle ? Router.Idle : (state == State.Rec ? Router.Rec : Router.Busy);
            switch (router.Feed(tag, what, st, Environment.TickCount))
            {
                case Act.Start:
                    pendingStart = 0;
                    StartRec();
                    break;
                case Act.Stop:
                    pendingStart = 0;
                    Log.Say("остановлено способом " + tag);
                    StopRec();
                    break;
                case Act.Cancel:
                    pendingStart = 0;
                    CancelRec();
                    break;
                case Act.Arm:
                    pendingStart = Environment.TickCount + cfg.HoldMinMs;
                    break;
                case Act.Disarm:
                    pendingStart = 0;
                    break;
            }
        }

        /// <summary>
        /// Скачать свежую программу и подменить себя. Человек нажимает одну кнопку:
        /// выходить, качать и подкладывать файл руками — путь, на котором все
        /// спотыкались и оставались на старой версии.
        /// </summary>
        void DoUpdate()
        {
            if (state != State.Idle) { MessageBox.Show(L.T("Идёт запись, подождите."), "VoiceType"); return; }
            if (!Update.Available(cfg))
            {
                MessageBox.Show(L.T("У вас уже последняя версия."), "VoiceType",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(L.T("Скачать обновление и перезапустить программу?"), "VoiceType",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string why;
            if (!Update.Run(cfg, out why))
            {
                Log.Say("обновление не вышло: " + why);
                MessageBox.Show(L.T("Не вышло: ") + why, "VoiceType",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Quit();
        }

        /// <summary>Тихая проверка при запуске: если вышло новое — сказать об этом.</summary>
        /// <summary>
        /// Библиотека офлайн-распознавания кладётся рядом с программой при первом
        /// запуске новой сборки: сама программа — один файл, а DLL качается отдельно
        /// (3–4 МБ), чтобы не раздувать .exe и не менять сценарий обновления.
        /// </summary>
        void FetchWhisperDll()
        {
            if (Offline.DllReady || string.IsNullOrEmpty(cfg.Token)) return;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, cfg.Server.TrimEnd(new[] { '/' }) + "/download/whisper-dll");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                var resp = Net.Dictate.SendAsync(req).Result;
                if (!resp.IsSuccessStatusCode) { Log.Say("whisper.dll с сервера: " + (int)resp.StatusCode); return; }
                byte[] data = resp.Content.ReadAsByteArrayAsync().Result;
                if (data.Length < 500000) { Log.Say("whisper.dll с сервера подозрительно мала: " + data.Length); return; }
                string tmp = Offline.DllPath + ".part";
                File.WriteAllBytes(tmp, data);
                try { File.Delete(Offline.DllPath); } catch { }
                File.Move(tmp, Offline.DllPath);
                Log.Say("whisper.dll получена: " + data.Length / 1024 + " КБ");
            }
            catch (Exception e) { Log.Say("whisper.dll не получена: " + Explain(e)); }
        }

        void CheckUpdate(bool startup)
        {
            if (startup)
            {
                CheckReplies();
                FetchWhisperDll();
            }
            try
            {
                string ver;
                if (!Update.Available(cfg, out ver)) return;
                done.Enqueue(delegate
                {
                    Log.Say("на сервере есть сборка новее " + ver);
                    if (UpdateNoticeDue(ver)) NotifyUpdate(ver);
                });
            }
            catch { }
        }

        /// <summary>Спросить сервер, работает ли он. Тихо: без токена и без шума в журнале.</summary>
        void CheckStatus()
        {
            bool wasPaused = paused;
            try
            {
                {
                    var client = Net.Quick;
                    string body = client.GetStringAsync(
                        cfg.Server.TrimEnd(new[] { '/' }) + "/v1/status").Result;
                    var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
                    object p, m;
                    paused = root.TryGetValue("paused", out p) && p != null &&
                             p.ToString().ToLowerInvariant() == "true";
                    pauseNote = root.TryGetValue("message", out m) && m != null ? m.ToString() : "";
                }
            }
            catch { return; }        // нет связи — молчим, об этом скажет сама диктовка
            // Сервер ответил — сеть есть. Очередь не пуста — отправляем.
            if (!paused && outbox.Count > 0) done.Enqueue(delegate { FlushOutbox(false); });
            if (paused == wasPaused) return;
            done.Enqueue(delegate
            {
                if (paused)
                {
                    Log.Say("сервер на паузе: " + pauseNote);
                    Notify(L.T("Обновление"), PauseText());
                    tray.Text = "VoiceType — " + L.T("на паузе");
                }
                else
                {
                    Log.Say("сервер снова работает");
                    Notify("VoiceType", L.T("Обновление закончилось, диктовка снова работает."));
                    SetState(State.Idle);
                }
            });
        }

        string PauseText()
        {
            return pauseNote.Length > 0 ? pauseNote
                : L.T("Система на паузе, идёт обновление. Попробуйте через несколько минут.");
        }

        // ------------------------------------------------------------ запись
        void StartRec()
        {
            if (string.IsNullOrEmpty(cfg.Token))
            {
                Notify(L.T("Вход не выполнен"),
                    L.T("Настройки → «Войти логином и паролем»."));
                ShowSettings();
                return;
            }
            // Дать записать, чтобы потом сказать «не принято», — обман. Говорим сразу.
            if (paused) { Notify(L.T("Обновление"), PauseText()); return; }
            target = Win.GetForegroundWindow();
            Log.Say("окно записи: " + Win.Describe(target) + (Win.CanFocus(target) ? "" : " (фокус возвращать нельзя)"));
            try { File.Delete(wav); } catch { }
            dropResult = false;
            // Пишем сами через waveIn: формат 16 кГц/16 бит/моно задаём мы, а не устройство.
            rec = new Recorder { Want = cfg.Mic };
            rec.SpillFor = rate => outbox.NewSpill(rate);
            string[] mics = Recorder.Devices();
            Log.Say("микрофоны: " + (mics.Length == 0 ? "не видно ни одного" : string.Join(" | ", mics)) +
                    (mics.Length > 0 ? " (первый — основной)" : ""));
            if (rec.Start())
                Log.Say("waveIn открыт: микрофон " + rec.Used + (cfg.Mic != "" && rec.Used != cfg.Mic ? " (выбранный «" + cfg.Mic + "» недоступен)" : "") + ", " + rec.OpenedRate + " Гц" + (rec.OpenedRate != 16000 ? " → пересчёт в 16 кГц" : ""));
            else
            {
                Log.Say("waveIn не открылся (" + rec.Error + ") — пишу через MCI");
                DropSpill(rec.Spill);
                rec = null;
                Win.Mci("close vtrec");
                string r = Win.Mci("open new type waveaudio alias vtrec");
                if (r.StartsWith("MCI_ERR")) { Notify("VoiceType", L.T("Микрофон недоступен")); return; }
                foreach (string p in new[] { "time format ms", "bitspersample 16", "channels 1",
                                             "samplespersec 16000", "bytespersec 32000", "alignment 2" })
                    Win.Mci("set vtrec " + p);
                Log.Say("MCI формат: " + Win.Mci("status vtrec samplespersec") + " Гц, " +
                        Win.Mci("status vtrec bitspersample") + " бит, " + Win.Mci("status vtrec channels") + " кан., " +
                        Win.Mci("status vtrec bytespersec") + " байт/с");
                Win.Mci("record vtrec");
            }
            Net.Warm(cfg.Server);          // пока человек говорит, канал уже откроется
            startedAt = DateTime.Now;
            Beep(true);
            Log.Say("запись пошла");
            SetState(State.Rec);
        }

        /// <summary>
        /// Человек передумал и щёлкнул по полоске. Во время записи выбрасываем звук,
        /// не отправляя его: это и есть экономия — остановка ушла бы на распознавание.
        /// Во время распознавания токены уже потрачены, но текст в поле не встанет.
        /// </summary>
        void CancelByUser()
        {
            if (state == State.Rec)
            {
                Log.Say("запись отменена (мышь или Esc)");
                router.Dropped(Environment.TickCount);
                pendingStart = 0;
                CancelRec();
                if (cfg.Sounds) Sound.Cancel();
                Notify("VoiceType", L.T("Запись отменена — ничего не отправлено."));
            }
            else if (state == State.Busy)
            {
                Log.Say("распознавание отменено (мышь или Esc) — текст вставлять не будем");
                dropResult = true;
                router.Dropped(Environment.TickCount);
                SetState(State.Idle);
                if (cfg.Sounds) Sound.Cancel();
                Notify("VoiceType", L.T("Отменено — текст вставлен не будет."));
            }
        }

        /// <summary>Звук идущей записи на диске; убирается, когда текст в журнале или запись в очереди.</summary>
        string lastSpill = "";

        void DropSpill(string path = null)
        {
            path = path ?? lastSpill;
            if (string.IsNullOrEmpty(path)) return;
            try { File.Delete(path); } catch { }
        }

        void CancelRec()
        {
            if (rec != null) { rec.Stop(); DropSpill(rec.Spill); rec = null; }
            else { Win.Mci("stop vtrec"); Win.Mci("close vtrec"); }
            try { File.Delete(wav); } catch { }
            SetState(State.Idle);
        }

        void StopRec()
        {
            string how;
            if (rec != null)
            {
                rec.Stop();
                double level = rec.Level;
                lastSpill = rec.Spill;
                rec.Save(wav);
                how = "waveIn, уровень " + level.ToString("0") + " дБ" + (level < -60 ? " — МИКРОФОН МОЛЧИТ" : "");
                rec = null;
            }
            else
            {
                lastSpill = "";
                Win.Mci("stop vtrec");
                Win.Mci("save vtrec \"" + wav + "\"");
                Win.Mci("close vtrec");
                how = "MCI";
            }
            Beep(false);
            double secs = (DateTime.Now - startedAt).TotalSeconds;
            var fmt = WavInfo(wav);
            Log.Say("запись остановлена, " + secs.ToString("0.0") + " c; " + how + ", в файле " +
                    (fmt == null ? "заголовок не читается" :
                     fmt.Seconds.ToString("0.0") + " c, " + fmt.Rate + " Гц, " + fmt.Bits + " бит, " + fmt.Channels + " кан."));
            if (fmt != null && (fmt.Rate != 16000 || fmt.Bits != 16 || fmt.Channels != 1))
                Log.Say("ВНИМАНИЕ: формат записи не 16 кГц/16 бит/моно — распознавание будет плохим");
            if (secs < 0.5 || !File.Exists(wav)) { SetState(State.Idle); DropSpill(); return; }
            SetState(State.Busy);
            string context = Win.ForegroundApp();
            string spillFile = lastSpill;
            double audioSec = fmt != null ? fmt.Seconds : secs;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text = null, error = null;
                bool draft = false, suspect = false, unclear = false;
                try { text = Recognize(wav, context, out draft); suspect = lastSuspect; unclear = lastUnclear; }
                catch (Exception e) { error = Explain(e); }
                done.Enqueue(delegate
                {
                    if (error == null)
                    {
                        // Сначала текст — в журнал на диске, потом всё остальное: упадёт
                        // программа при вставке (как 30.11.2026) — текст уже не потерян.
                        if (!string.IsNullOrEmpty(text))
                            outbox.Journal(text, audioSec, context, draft ? "черновой, офлайн" : dropResult ? "вставка отменена" : "");
                        suspect = suspect || Outbox.TooShort(text, audioSec);
                        try
                        {
                            if (draft) outbox.Add(wav, context);          // за чистовым текстом
                            else if (audioSec >= Outbox.LongSec || suspect) outbox.Keep(wav, context, true);
                            else File.Delete(wav);
                        }
                        catch (Exception ex) { Log.Say("звук не убран: " + ex.Message); }
                        DropSpill(spillFile);
                    }
                    if (dropResult)
                    {
                        dropResult = false;
                        Log.Say("текст пришёл, но распознавание было отменено — не вставляем");
                        return;
                    }
                    SetState(State.Idle);
                    if (error != null)
                    {
                        // Запись — в очередь. Диктовать можно дальше, а эта уйдёт сама,
                        // как только появится сеть (или по пункту меню «Отправить отложенные»).
                        Log.Say("ошибка отправки: " + error + " — запись в очередь");
                        bool queued = false;
                        try { outbox.Add(wav, context); queued = true; } catch (Exception ex) { Log.Say("в очередь не легло: " + ex.Message); }
                        // Звук с диска убираем только когда запись точно в очереди.
                        if (queued) DropSpill(spillFile);
                        Notify(L.T("Нет связи — запись сохранена"),
                               L.T("В очереди: ") + outbox.Count + L.T(". Диктуйте дальше: как появится сеть, всё уйдёт само."));
                        SetState(State.Idle);
                        return;
                    }
                    if (string.IsNullOrEmpty(text))
                    {
                        Log.Say("сервер вернул пусто");
                        Notify("VoiceType", unclear ? L.T("Плохо слышно, повторите")
                            : audioSec >= Outbox.LongSec
                            ? L.T("Ничего не распознано. Звук сохранён: меню → «Распознать заново последнюю длинную запись».")
                            : L.T("Ничего не распознано"));
                        return;
                    }
                    Log.Say("получен текст, " + text.Length + " символов" + (suspect ? " — МАЛО для " + audioSec.ToString("0") + " с" : ""));
                    Insert(text);
                    if (suspect)
                        Notify(L.T("Текста мало для такой длинной записи"),
                               L.T("Звук сохранён. Меню → «Распознать заново последнюю длинную запись»."));
                    else if (draft)
                        Notify(L.T("Нет сети — вставлен черновой текст"),
                               L.T("Распознано на компьютере. Чистовой придёт, как появится сеть: в буфер и в журнал текстов."));
                    // Окно настроек открыто в фоне — его «История» и «Расход» должны
                    // показать новую запись сразу, а не после кнопки «Обновить».
                    if (settings != null && !settings.IsDisposed) settings.Dictated();
                });
            });
        }

        /// <summary>
        /// Сколько звука реально попало в файл. Сверяется с временем по часам: если
        /// файл систематически короче, значит хвост записи теряет сам Windows, а не
        /// сервер, — и это видно сразу, без догадок.
        /// </summary>
        public static double SecondsOf(string path) { return WavSeconds(path); }

        static double WavSeconds(string path)
        {
            var f = WavInfo(path);
            return f == null ? 0 : f.Seconds;
        }

        class WavFmt { public int Rate, Bits, Channels, ByteRate; public long DataBytes; public double Seconds; }

        /// <summary>
        /// Формат из заголовка WAV — по чанкам, а не по фиксированному смещению.
        /// MCI пишет заголовок с дополнительными полями, и чтение «байт 28» давало
        /// ерунду: программа сутки писала «в файле втрое больше», хотя звук был цел.
        /// </summary>
        static WavFmt WavInfo(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                using (var r = new BinaryReader(f))
                {
                    if (f.Length < 12 || new string(r.ReadChars(4)) != "RIFF") return null;
                    r.ReadInt32();
                    if (new string(r.ReadChars(4)) != "WAVE") return null;
                    var info = new WavFmt();
                    while (f.Position + 8 <= f.Length)
                    {
                        string name = new string(r.ReadChars(4));
                        int size = r.ReadInt32();
                        long next = f.Position + size + (size & 1);
                        if (name == "fmt ")
                        {
                            r.ReadInt16();
                            info.Channels = r.ReadInt16();
                            info.Rate = r.ReadInt32();
                            info.ByteRate = r.ReadInt32();
                            r.ReadInt16();
                            info.Bits = r.ReadInt16();
                        }
                        else if (name == "data")
                        {
                            info.DataBytes = Math.Min((long)size, f.Length - f.Position);
                            break;
                        }
                        f.Position = next;
                    }
                    if (info.ByteRate > 0) info.Seconds = info.DataBytes / (double)info.ByteRate;
                    return info;
                }
            }
            catch { return null; }
        }

        void Beep(bool start)
        {
            if (!cfg.Sounds) return;
            if (start) Sound.Start(); else Sound.Stop();
        }

        // ------------------------------------------------------------ сервер
        string Send(string context) { return SendFile(wav, context); }

        /// <summary>
        /// Онлайн, офлайн или «как получится»: в режиме auto сначала сервер, при
        /// ошибке сети — локальная модель. Офлайн-текст помечаем в журнале: он сырой,
        /// без чистки, и после возврата сети его можно дочистить в истории.
        /// </summary>
        /// <summary>Ответ сервера пометил текст как подозрительно короткий.</summary>
        [ThreadStatic] static bool lastSuspect;
        /// <summary>Сервер не разобрал речь и текст не прислал.</summary>
        [ThreadStatic] static bool lastUnclear;

        string Recognize(string path, string context, out bool draft)
        {
            draft = false;
            lastSuspect = false; lastUnclear = false;
            string mode = cfg.Engine ?? "online";
            if (mode == "offline")
            {
                if (!Offline.Ready) throw new Exception(L.T("Офлайн-режим включён, но модель не скачана: Настройки → «Офлайн-распознавание»."));
                return Local(path);
            }
            // 30.11.2026: нет сети, а модель на компьютере скачана — текст сразу
            // распознаём на месте (и в режиме «только сервер» тоже), а запись всё равно
            // уходит в очередь: чистовой текст с сервера придёт, как появится сеть.
            if (Offline.Ready)
            {
                try { return SendFile(path, context); }
                catch (Exception e)
                {
                    string why = Explain(e);
                    if (why.Contains("401") || why.Contains("403") || why.Contains("429") || why.Contains("503")) throw;
                    Log.Say("сервер недоступен (" + why + ") — распознаю офлайн, запись — в очередь за чистовым");
                    string text = Local(path);
                    draft = true;
                    return text;
                }
            }
            return SendFile(path, context);
        }

        string Local(string path)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string detected;
            string text = Offline.Transcribe(path, cfg.Lang, out detected);
            Log.Say("офлайн: " + sw.ElapsedMilliseconds + " мс, язык " + detected + ", " + text.Length + " символов");
            done.Enqueue(delegate { Notify(L.T("Распознано офлайн"), L.T("Без чистки речи: текст как сказали.")); });
            return text;
        }

        string SendFile(string path, string context)
        {
            {
                var client = Net.Dictate;
                var form = new MultipartFormDataContent();
                var file = new ByteArrayContent(File.ReadAllBytes(path));
                file.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("audio/wav");
                form.Add(file, "audio", "dictation.wav");
                form.Add(new StringContent(cfg.Mode), "mode");
                form.Add(new StringContent(cfg.Lang), "lang");
                form.Add(new StringContent(cfg.TranslateTo ?? ""), "translate_to");
                form.Add(new StringContent(context ?? ""), "context");
                // Версию шлём, чтобы в кабинете было видно, какая сборка у человека:
                // иначе на вопрос «а это уже исправлено у меня?» ответить нечем.
                form.Add(new StringContent("windows " + Build.Version), "client");

                var req = new HttpRequestMessage(HttpMethod.Post, cfg.Server.TrimEnd(new[] { '/' }) + "/v1/dictate");
                req.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                req.Content = form;

                var resp = client.SendAsync(req).Result;
                string body = resp.Content.ReadAsStringAsync().Result;
                if (!resp.IsSuccessStatusCode)
                    throw new Exception(L.T("сервер вернул ") + (int)resp.StatusCode);
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
                object t, s;
                // Сервер сам переспросил по кускам, и текста всё равно мало для такой длины.
                lastSuspect = root.TryGetValue("suspect", out s) && s is bool && (bool)s;
                object u;
                lastUnclear = root.TryGetValue("unclear", out u) && u is bool && (bool)u;
                return root.TryGetValue("text", out t) && t != null ? t.ToString() : "";
            }
        }

        // ------------------------------------------------------------ вставка
        void Insert(string text)
        {
            string prev = null;
            if (cfg.RestoreClipboard)
            {
                try { if (Clipboard.ContainsText()) prev = Clipboard.GetText(); } catch { }
            }
            // Буфер заполняем всегда: если вставка не попала в поле, выручает Ctrl+V.
            try { Clipboard.SetText(text); } catch { }

            if (!cfg.AutoPaste)
            {
                Notify("VoiceType", L.T("Текст в буфере — нажмите Ctrl+V"));
                return;
            }
            // Если человек ещё держит Ctrl+Alt, наш Ctrl+V превратится в Ctrl+Alt+V.
            // Сначала просто ждём, пока он отпустит — так в систему не уходит ни одного
            // придуманного нажатия. Отпускаем за него только если держит слишком долго.
            string held = Win.HeldModifiers();
            if (held.Length > 0)
            {
                Log.Say("зажато: " + held + " — жду");
                if (!Win.WaitModifiersReleased(1500))
                {
                    string freed = Win.ReleaseModifiers();
                    Log.Say("отпустил за человека: " + freed);
                    Thread.Sleep(120);
                }
            }

            IntPtr fg = Win.GetForegroundWindow();
            if (fg != target)
            {
                // В фокус нельзя тащить рабочий стол и панель задач: для Windows это
                // «показать рабочий стол», и все окна уходят с экрана.
                if (Win.CanFocus(target))
                {
                    Log.Say("возвращаю фокус: сейчас " + Win.Describe(fg) + ", нужно " + Win.Describe(target));
                    Win.SetForegroundWindow(target);
                    Thread.Sleep(120);
                }
                else Log.Say("фокус не трогаю, окно записи негодное: " + Win.Describe(target));
            }

            // Пробел перед текстом. В обычных полях Windows спрашиваем, что стоит
            // слева от курсора, и решаем по факту; в браузере и Electron этого не
            // узнать — там отделяем пробелом, потому что слипшиеся слова портят
            // текст, а лишний пробел — нет.
            char left = cfg.SpaceBefore ? Win.CharBeforeCaret() : Spacing.Start;
            string lead = Spacing.Lead(left, text, cfg.SpaceBefore);
            string trail = cfg.SpaceBefore ? Spacing.Trail(text) : "";
            if (lead.Length > 0 || trail.Length > 0)
            {
                if (lead.Length > 0)
                    Log.Say("слева " + (left == Spacing.Unknown ? "неизвестно" :
                            left == Spacing.Start ? "начало поля" : "«" + left + "»") + " — отделяю пробелом");
                try { Clipboard.SetText(lead + text + trail); } catch { }
            }

            Win.PasteCtrlV();
            IntPtr now = Win.GetForegroundWindow();
            Log.Say("вставка в " + Win.Describe(now) + (now == target ? "" : " — ОКНО СМЕНИЛОСЬ"));
            // Окно могло смениться, пока шло распознавание: возвращаем фокус и пробуем ещё раз.
            if (now != target && Win.CanFocus(target))
            {
                Thread.Sleep(120);
                Win.SetForegroundWindow(target);
                Thread.Sleep(120);
                Win.PasteCtrlV();
                Log.Say("вставка: повторная попытка");
            }
            // Короткий «тик» — текст ушёл в поле, как вибро на Android.
            if (cfg.Sounds) Sound.Pasted();
            if (prev != null)
            {
                Thread.Sleep(400);
                try { Clipboard.SetText(prev); } catch { }
            }
        }

        /// <summary>
        /// Отправить всё из очереди, старые первыми. Тексты — в буфер и в историю; в поле
        /// не вставляем: человек давно не там, где диктовал. Последний текст остаётся
        /// в буфере — Ctrl+V туда, где курсор сейчас.
        /// </summary>
        void FlushOutbox(bool byHand)
        {
            if (flushing || state != State.Idle) return;
            var items = outbox.Items();
            if (items.Count == 0) { if (byHand) Notify("VoiceType", L.T("Отложенных записей нет.")); SetState(State.Idle); return; }
            flushing = true;
            SetState(State.Busy);
            ThreadPool.QueueUserWorkItem(delegate
            {
                int done2 = 0; string last = null; bool failed = false;
                foreach (var it in items)
                {
                    try
                    {
                        double sec = it.Seconds;
                        bool isLong = it.Long;
                        string text = SendFile(it.File, it.Context);
                        if (!string.IsNullOrEmpty(text))
                            outbox.Journal(text, sec, it.Context, "из очереди, записано " +
                                DateTimeOffset.FromUnixTimeMilliseconds(it.CreatedAt).ToLocalTime().ToString("dd.MM HH:mm"));
                        // Длинную держим ещё 7 дней — вдруг текст вышел плохим.
                        if (isLong || lastSuspect || Outbox.TooShort(text, sec)) { try { outbox.Keep(it.File, it.Context, true); } catch { outbox.Remove(it); } }
                        else outbox.Remove(it);
                        if (!string.IsNullOrEmpty(text)) { last = text; done2++; }
                    }
                    catch (Exception e)
                    {
                        // Ключ отозван — держать записи бессмысленно; сеть — подождём ещё.
                        if (Explain(e).Contains("401")) outbox.Remove(it); else { failed = true; break; }
                    }
                }
                done.Enqueue(delegate
                {
                    flushing = false;
                    SetState(State.Idle);
                    if (last != null)
                    {
                        try { Clipboard.SetText(last); } catch { }
                        Beep(false);
                        Notify(L.T("Отложенные записи распознаны"),
                               L.T("Записей: ") + done2 + L.T(". Тексты в истории; последний — в буфере, Ctrl+V."));
                        Log.Say("очередь отправлена: " + done2);
                        if (settings != null && !settings.IsDisposed) settings.Dictated();
                    }
                    if (failed && byHand) Notify(L.T("Нет связи — запись сохранена"), L.T("В очереди: ") + outbox.Count);
                });
            });
        }

        /// <summary>
        /// Последняя сохранённая длинная запись — на распознавание ещё раз. Текст —
        /// в буфер и журнал, в поле не вставляем: человек может быть уже не там.
        /// </summary>
        void RecognizeAgain()
        {
            if (state != State.Idle) { Notify("VoiceType", L.T("Идёт запись, подождите.")); return; }
            var kept = outbox.Kept();
            if (kept.Count == 0) { Notify("VoiceType", L.T("Сохранённых длинных записей нет.")); return; }
            var it = kept[kept.Count - 1];
            double sec = it.Seconds;
            SetState(State.Busy);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text = null, error = null;
                try { text = SendFile(it.File, it.Context); }
                catch (Exception e) { error = Explain(e); }
                done.Enqueue(delegate
                {
                    SetState(State.Idle);
                    if (error != null) { Notify(L.T("Не удалось отправить: "), error); return; }
                    if (string.IsNullOrEmpty(text)) { Notify("VoiceType", L.T("Ничего не распознано")); return; }
                    outbox.Journal(text, sec, it.Context, "распознано заново");
                    try { Clipboard.SetText(text); } catch { }
                    Beep(false);
                    Log.Say("распознано заново: " + sec.ToString("0") + " с → " + text.Length + " символов");
                    Notify(L.T("Распознано заново"), text.Length + L.T(" знаков. Текст в буфере — Ctrl+V; копия в журнале текстов."));
                    if (settings != null && !settings.IsDisposed) settings.Dictated();
                });
            });
        }

        /// <summary>
        /// Проверка по шагам: пишем две секунды, отправляем, показываем результат.
        /// Нужна, когда «нажимаю, но ничего не происходит»: видно, на каком шаге обрыв.
        /// </summary>
        void SelfCheck()
        {
            if (state != State.Idle) { MessageBox.Show(L.T("Идёт запись, подождите."), "VoiceType"); return; }
            var report = new System.Text.StringBuilder();
            try
            {
                report.AppendLine("Клавиши: " + cfg.TriggerLabel);
                report.AppendLine(Trig.LastError.Length > 0
                    ? "Перехват клавиш: ОШИБКА — " + Trig.LastError
                    : "Перехват клавиш: работает");

                // Сначала связь: если её нет, всё остальное бессмысленно.
                try
                {
                    using (var client = new HttpClient())
                    {
                        client.Timeout = TimeSpan.FromSeconds(15);
                        var r = client.GetAsync(cfg.Server.TrimEnd(new[] { '/' }) + "/health").Result;
                        report.AppendLine("Связь с сервером: " + (int)r.StatusCode + " " +
                            (r.IsSuccessStatusCode ? "в порядке" : "отказ"));
                    }
                }
                catch (Exception e)
                {
                    report.AppendLine("Связь с сервером: НЕТ — " + Explain(e));
                }

                try { File.Delete(wav); } catch { }
                string[] mics = Recorder.Devices();
                report.AppendLine("Микрофоны: " + (mics.Length == 0 ? "не видно ни одного" : string.Join("; ", mics)));
                var probe = new Recorder { Want = cfg.Mic };
                if (!probe.Start())
                {
                    report.AppendLine("Микрофон: НЕ ОТКРЫЛСЯ (" + probe.Error + ")");
                    report.AppendLine("Проверьте: Параметры → Конфиденциальность → Микрофон.");
                    MessageBox.Show(report.ToString(), L.T("VoiceType — проверка"));
                    return;
                }
                report.AppendLine("Пишем с микрофона: " + probe.Used);
                SetState(State.Rec);
                Application.DoEvents();
                Thread.Sleep(2000);
                probe.Stop();
                double level = probe.Level;
                probe.Save(wav);
                report.AppendLine("Формат: устройство открылось на " + probe.OpenedRate + " Гц, в файл — 16000 Гц, 16 бит, моно");
                report.AppendLine("Уровень: " + level.ToString("0") + " дБ" +
                    (level < -60 ? " — МИКРОФОН МОЛЧИТ: выбран не тот или выключен" : level < -35 ? " — тихо, говорите ближе" : " — нормально"));
                SetState(State.Busy);
                Application.DoEvents();

                var fi = new FileInfo(wav);
                report.AppendLine("Запись 2 секунды: " + (fi.Exists ? fi.Length / 1024 + " КБ" : "файла нет"));
                if (!fi.Exists || fi.Length < 2000)
                {
                    report.AppendLine("Звук не пишется — похоже, нет доступа к микрофону.");
                    SetState(State.Idle);
                    MessageBox.Show(report.ToString(), L.T("VoiceType — проверка"));
                    return;
                }

                report.AppendLine("Сервер: " + cfg.Server);
                string text = Send("проверка");
                report.AppendLine("Ответ сервера: " +
                    (string.IsNullOrEmpty(text) ? "пусто (тишина в записи — это нормально)" : "«" + text + "»"));
                report.AppendLine();
                report.AppendLine("Всё работает. Если диктовка не срабатывает — проверьте клавиши в настройках.");
            }
            catch (Exception e)
            {
                report.AppendLine("ОШИБКА: " + Explain(e));
                Log.Say("проверка не прошла: " + e);
            }
            finally
            {
                SetState(State.Idle);
                try { File.Delete(wav); } catch { }
            }
            Log.Say("проверка: " + report.ToString().Replace(Environment.NewLine, " | "));
            SendLog(report.ToString(), true);    // отчёт уходит мне автоматически
            MessageBox.Show(report.ToString() + Environment.NewLine +
                L.T("Отчёт отправлен разработчику."), L.T("VoiceType — проверка"));
        }

        /// <summary>
        /// Отправить журнал на сервер: разбираться по факту, а не по пересказу
        /// «там какая-то ошибка». Уходит только текст журнала и отчёт проверки.
        /// </summary>
        /// <summary>
        /// «Сообщить о проблеме»: слова человека плюс журнал уходят обращением в кабинет.
        /// Ответ он увидит там же; программа при запуске проверяет, не пришёл ли он.
        /// </summary>
        void Report()
        {
            if (string.IsNullOrEmpty(cfg.Token))
            {
                MessageBox.Show(L.T("Сначала войдите логином и паролем — обращение привязано к учётной записи."), "VoiceType");
                return;
            }
            string text;
            using (var f = new ReportForm())
            {
                if (f.ShowDialog() != DialogResult.OK || f.Text2.Length == 0) return;
                text = f.Text2;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    string logText = "";
                    try { logText = File.ReadAllText(Log.Path); } catch { }
                    if (logText.Length > 40000) logText = logText.Substring(logText.Length - 40000);
                    var ser = new JavaScriptSerializer();
                    var payload = new Dictionary<string, string>
                    {
                        { "text", text }, { "log", logText },
                        { "device", LoginForm.DeviceLabel() }, { "version", "windows " + Build.Version },
                    };
                    var content = new StringContent(ser.Serialize(payload), Encoding.UTF8, "application/json");
                    var req = new HttpRequestMessage(HttpMethod.Post, cfg.Server.TrimEnd(new[] { '/' }) + "/v1/report?source=windows");
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                    req.Content = content;
                    var resp = Net.Quick.SendAsync(req).Result;
                    string body = resp.Content.ReadAsStringAsync().Result;
                    if (!resp.IsSuccessStatusCode) throw new Exception(L.T("сервер вернул ") + (int)resp.StatusCode);
                    var d = (Dictionary<string, object>)ser.DeserializeObject(body);
                    object cid;
                    result = L.T("Обращение отправлено") + (d.TryGetValue("case", out cid) ? " (#" + cid + ")" : "") +
                             L.T(". Ответ появится в личном кабинете, на вкладке «Обращения».");
                }
                catch (Exception e)
                {
                    var inner = e; while (inner.InnerException != null) inner = inner.InnerException;
                    result = L.T("Не удалось отправить: ") + inner.Message;
                }
                done.Enqueue(delegate { Notify("VoiceType", result); Log.Say("обращение: " + result); });
            });
        }

        /// <summary>При запуске: не пришёл ли ответ на обращение. Тихо, без сети при пустом ключе.</summary>
        void CheckReplies()
        {
            if (string.IsNullOrEmpty(cfg.Token)) return;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, cfg.Server.TrimEnd(new[] { '/' }) + "/v1/cases");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                var resp = Net.Quick.SendAsync(req).Result;
                if (!resp.IsSuccessStatusCode) return;
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(resp.Content.ReadAsStringAsync().Result);
                object n;
                if (d.TryGetValue("unread", out n) && Convert.ToInt32(n) > 0)
                    done.Enqueue(delegate
                    {
                        Notify(L.T("Есть ответ на ваше обращение"),
                               L.T("Откройте личный кабинет → «Обращения»."));
                    });
            }
            catch { }
        }

        void SendLog(string extra, bool quiet)
        {
            string body;
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("=== состояние ===");
                sb.AppendLine("версия Windows: " + Environment.OSVersion);
                sb.AppendLine(".NET: " + Environment.Version);
                sb.AppendLine("клавиши: " + cfg.TriggerLabel + " (" + cfg.TriggerType + " / " + cfg.TriggerKey + ")");
                sb.AppendLine("перехват клавиш: " + (Trig.LastError.Length > 0 ? "ОШИБКА " + Trig.LastError : "работает"));
                sb.AppendLine("сервер: " + cfg.Server + ", токен " + (string.IsNullOrEmpty(cfg.Token) ? "пустой" : "есть"));
                sb.AppendLine("копий программы запущено: " +
                    System.Diagnostics.Process.GetProcessesByName(
                        System.IO.Path.GetFileNameWithoutExtension(Application.ExecutablePath)).Length);
                if (extra != null) { sb.AppendLine(); sb.AppendLine("=== проверка ==="); sb.AppendLine(extra); }
                sb.AppendLine();
                sb.AppendLine("=== журнал запуска ===");
                try { sb.AppendLine(File.ReadAllText(Log.Path)); } catch (Exception e) { sb.AppendLine("нет: " + e.Message); }
                body = sb.ToString();
            }
            catch (Exception e) { body = "не смог собрать журнал: " + e; }

            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    using (var client = new HttpClient())
                    {
                        client.Timeout = TimeSpan.FromSeconds(20);
                        var req = new HttpRequestMessage(HttpMethod.Post,
                            cfg.Server.TrimEnd(new[] { '/' }) + "/v1/log?source=windows");
                        req.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                        req.Content = new StringContent(body, System.Text.Encoding.UTF8, "text/plain");
                        var resp = client.SendAsync(req).Result;
                        result = resp.IsSuccessStatusCode ? L.T("Журнал отправлен.") :
                            "Сервер отказал: " + (int)resp.StatusCode;
                    }
                }
                catch (Exception e) { result = L.T("Не удалось отправить: ") + Explain(e); }
                if (!quiet) done.Enqueue(delegate { MessageBox.Show(result, "VoiceType"); });
                done.Enqueue(delegate { Log.Say("отправка журнала: " + result); });
            });
        }

        // ------------------------------------------------------------ настройки
        void ShowSettings()
        {
            if (settings != null && !settings.IsDisposed) { settings.Activate(); return; }
            settings = new SettingsForm(cfg, delegate(Config updated)
            {
                bool langChanged = updated.UiLang != cfg.UiLang;
                cfg = updated;
                cfg.Save();
                L.Cur = cfg.UiLang;
                ArmTrigger();
                SetState(State.Idle);
                Log.Say("настройки сохранены: " + cfg.TriggerLabel);
                Notify("VoiceType", L.T("Настройки сохранены. Диктовка: ") + cfg.TriggerLabel);
                // Подписи в уже нарисованных окнах и меню сами не переведутся —
                // пересобираем меню и открываем окно настроек заново.
                if (langChanged) { Relabel(); Reopen(); }
            }, delegate { Quit(); });
            settings.FormClosed += delegate { settings = null; };
            settings.Show();
        }

        /// <summary>Перерисовать подписи меню после смены языка.</summary>
        void Relabel()
        {
            try
            {
                miInfo.Text = L.T("Запуск: ") + cfg.TriggerLabel;
                if (menuItems != null)
                    foreach (var pair in menuItems) pair.Key.Text = L.T(pair.Value);
                tray.Text = "VoiceType — " + cfg.TriggerLabel;
            }
            catch { }
        }

        /// <summary>Открыть окно настроек заново — уже на новом языке.</summary>
        void Reopen()
        {
            var old = settings;
            settings = null;
            if (old != null && !old.IsDisposed) old.Close();
            ShowSettings();
        }

        void Quit()
        {
            if (hotkey != null) hotkey.Dispose();
            pump.Stop();
            tray.Visible = false;
            ExitThread();
        }
    }
}
