// Окно настроек в цветах VoiceType.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace VoiceType
{
    /// <summary>
    /// Колесо мыши над списком или числовым полем в настройках — это прокрутка
    /// страницы, а не смена значения. Иначе, прокручивая окно, человек случайно
    /// менял язык или способ запуска и не замечал.
    /// Перехватываем WM_MOUSEWHEEL до того, как его получит поле, и отдаём панели.
    /// </summary>
    class WheelToScroll : IMessageFilter
    {
        const int WM_MOUSEWHEEL = 0x020A;
        readonly ScrollableControl host;
        public WheelToScroll(ScrollableControl host) { this.host = host; }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL || host == null || host.IsDisposed) return false;
            var under = Control.FromHandle(m.HWnd);
            if (under == null) return false;
            // Только наши поля внутри панели настроек; всё остальное — как обычно.
            if (!(under is ComboBox || under is NumericUpDown || under is TrackBar)) return false;
            for (Control c = under; c != null; c = c.Parent) if (c == host) goto ours;
            return false;
        ours:
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            int y = -host.AutoScrollPosition.Y - delta;
            if (y < 0) y = 0;
            host.AutoScrollPosition = new Point(0, y);
            return true;                       // полю сообщение не достанется
        }
    }

    class SettingsForm : Form
    {
        public Config Result;

        readonly Config src;
        TextBox tbServer, tbToken;
        ComboBox cbMic;
        ComboBox cbMode, cbLang, cbUi, cbTranslate, cbEngine;
        Label lblModel; Button btnModel; ProgressBar pbModel; ModelDownload dl;
        CheckBox chkTranslate;
        HistoryView history;
        UsageView usage;
        Label lblWho;
        string who = "";
        TextBox tbTrig1, tbTrig2;
        CheckBox chkTrig2;
        ComboBox cbType1, cbType2;
        string key1, type1, key2, type2;
        NumericUpDown numDouble, numHold;
        CheckBox chkSwallow, chkAuto, chkKeep, chkStart, chkSound, chkStopSingle, chkSpace, chkEsc;
        Control host;
        TabControl tabs;
        Label saved;
        string applied = "";
        readonly Action<Config> onApply;
        readonly Action onQuit;
        Label lblDouble, lblHold;

        static readonly string[] ModeKeys = { "clean", "punct", "raw" };
        static readonly string[] LangKeys = { "ru", "tr", "en", "auto" };
        static readonly string[] TargetKeys = { "ru", "tr", "en" };
        static string[] TargetNames { get { return new[] { "Русский", "Türkçe", "English" }; } }
        static readonly string[] TypeKeys = { "hold", "double", "tap" };

        // Подписи собираем КАЖДЫЙ раз: если бы они лежали в статическом поле,
        // после смены языка списки остались бы на прежнем.
        static string[] ModeNames
        {
            get
            {
                return new[]
                {
                    L.T("Чистить речь и пунктуацию"), L.T("Только пунктуация"), L.T("Как распозналось"),
                };
            }
        }

        static string[] LangNames
        {
            get { return new[] { "Русский", "Türkçe", "English", L.T("Определять автоматически") }; }
        }

        static string[] TypeNames
        {
            get
            {
                return new[]
                {
                    L.T("держать, пока говорю"), L.T("нажать дважды"), L.T("нажать один раз"),
                };
            }
        }

        public SettingsForm(Config cfg, Action<Config> apply, Action quit)
        {
            src = cfg;
            onApply = apply;
            onQuit = quit;
            Text = L.T("VoiceType — настройки");
            ClientSize = new Size(512, 775);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Shown += delegate
            {
                // Длинные значения WinForms показывает с конца строки — прокручиваем в начало.
                tbServer.SelectionStart = 0;
                tbToken.SelectionStart = 0;
                ActiveControl = null;
            };
            BuildHeader();

            // Три вкладки в одном окне: настройки, история диктовок и сведения.
            // Кнопки прибиты к низу окна: раньше они уезжали вместе с прокруткой,
            // и на длинной вкладке «Сохранить» приходилось искать.
            BuildButtons();
            tabs = new TabControl
            {
                Left = 0, Top = 70, Width = ClientSize.Width,
                Height = ClientSize.Height - 70 - FooterHeight,
            };
            tabs.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            var pageSettings = new TabPage(L.T("Настройки")) { BackColor = Brand.Bg, AutoScroll = true };
            var pageHistory = new TabPage(L.T("История")) { BackColor = Brand.Bg };
            var pageUsage = new TabPage(L.T("Расход")) { BackColor = Brand.Bg };
            var pageHelp = new TabPage(L.T("Инструкция")) { BackColor = Brand.Bg, AutoScroll = true };
            var pageInfo = new TabPage(L.T("Информация")) { BackColor = Brand.Bg };
            history = new HistoryView(cfg);
            usage = new UsageView(cfg);
            pageHistory.Controls.Add(history);
            pageUsage.Controls.Add(usage);
            pageHelp.Controls.Add(new HelpView(cfg));
            pageInfo.Controls.Add(new InfoView());
            tabs.TabPages.Add(pageSettings);
            tabs.TabPages.Add(pageHistory);
            tabs.TabPages.Add(pageUsage);
            tabs.TabPages.Add(pageHelp);
            tabs.TabPages.Add(pageInfo);
            Controls.Add(tabs);
            host = pageSettings;
            // Колесо над списком/числом — прокрутка страницы, а не смена значения.
            wheel = new WheelToScroll(pageSettings);
            Application.AddMessageFilter(wheel);

            int y = 8;
            y = BuildAccount(y);
            y = BuildText(y);
            y = BuildOffline(y);
            y = BuildTrigger(y);
            y = BuildPaste(y);
            applied = Snapshot();
        }

        // Логотип рисуем на панели: отдельные Label под mono ломали раскладку окна,
        // а три наложенных перекрывали друг друга. Ширину слов меряем, не подгоняем.
        void BuildHeader()
        {
            var head = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 70, BackColor = Brand.Navy };
            head.Paint += delegate(object sender, PaintEventArgs e)
            {
                var g = e.Graphics;
                var fmt = StringFormat.GenericTypographic;
                using (var big = new Font("Segoe UI", 15f, FontStyle.Bold))
                using (var small = new Font("Segoe UI", 7f))
                using (var white = new SolidBrush(Color.White))
                using (var orange = new SolidBrush(Brand.Orange))
                using (var pale = new SolidBrush(Color.FromArgb(0x9F, 0xB0, 0xCC)))
                {
                    float x = 18f, y = 12f;
                    foreach (var part in new[] { new object[] { "VOICE", white }, new object[] { "/", orange },
                                                 new object[] { "TYPE", orange } })
                    {
                        string word = (string)part[0];
                        var brush = (Brush)part[1];
                        g.DrawString(word, big, brush, x, y, fmt);
                        x += g.MeasureString(word, big, PointF.Empty, fmt).Width + 6f;
                    }
                    g.DrawString("V O I C E   T Y P I N G", small, pale, 20f, 44f, fmt);
                }
            };
            Controls.Add(head);
        }

        Label Cap(string text, int top)
        {
            var l = new Label
            {
                Text = text, Left = 18, Top = top + 3, Width = 160, Height = 20,
                ForeColor = Brand.Muted,
            };
            host.Controls.Add(l);
            return l;
        }

        Label Section(string text, int top)
        {
            var l = new Label
            {
                Text = text.ToUpperInvariant(), Left = 18, Top = top, Width = 430, Height = 18,
                ForeColor = Brand.Navy, Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            };
            host.Controls.Add(l);
            return l;
        }

        int BuildAccount(int y)
        {
            Section(L.T("Доступ"), y); y += 22;
            Cap(L.T("Сервер"), y);
            tbServer = new TextBox { Left = 190, Top = y, Width = 260, Text = src.Server };
            tbServer.GotFocus += delegate { tbServer.SelectionStart = 0; };
            host.Controls.Add(tbServer); y += 34;

            // Ключ устройства человеку видеть незачем: он вводит логин и пароль,
            // а сервер меняет их на ключ. Поле живёт, но на экране его нет —
            // вписать ключ руками можно отдельной кнопкой, для особых случаев.
            tbToken = new TextBox { Text = src.Token };

            var login = new Button
            {
                Text = L.T("Войти логином и паролем"), Left = 190, Top = y, Width = 260, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            };
            login.FlatAppearance.BorderColor = Brand.OrangeDark;
            login.Click += delegate
            {
                using (var f = new LoginForm(tbServer.Text.Trim(), ""))
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    tbToken.Text = f.Token;
                    who = f.User;
                    Apply();
                    ShowWho();
                }
            };
            host.Controls.Add(login); y += 34;

            // Во всю ширину: жирная предупреждающая строка не помещалась в колонку
            // и обрезалась на полуслове.
            lblWho = new Label
            {
                Left = 18, Top = y, Width = 448, Height = 18, ForeColor = Brand.Muted,
            };
            host.Controls.Add(lblWho);
            ShowWho();
            y += 26;

            var pass = new Button
            {
                Text = L.T("Сменить пароль…"), Left = 190, Top = y, Width = 260, Height = 28,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
            };
            pass.FlatAppearance.BorderColor = Brand.Line;
            pass.Click += delegate
            {
                Collect();
                using (var f = new PasswordForm(Result)) f.ShowDialog(this);
            };
            host.Controls.Add(pass); y += 32;

            var cabinet = new Button
            {
                Text = L.T("Личный кабинет"), Left = 190, Top = y, Width = 125, Height = 26,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
                Font = new Font("Segoe UI", 8f),
            };
            cabinet.FlatAppearance.BorderColor = Brand.Line;
            cabinet.Click += delegate
            {
                try { System.Diagnostics.Process.Start(tbServer.Text.TrimEnd(new[] { '/' })); } catch { }
            };
            host.Controls.Add(cabinet);

            var manual = new Button
            {
                Text = L.T("Ключ вручную…"), Left = 325, Top = y, Width = 125, Height = 26,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
                Font = new Font("Segoe UI", 8f),
            };
            manual.FlatAppearance.BorderColor = Brand.Line;
            manual.Click += delegate { ManualKey(); };
            host.Controls.Add(manual);

            return y + 40;
        }

        /// <summary>Есть ли у нас ключ — словами, без самого ключа на экране.</summary>
        void ShowWho()
        {
            if (lblWho == null) return;
            bool has = tbToken != null && tbToken.Text.Trim().Length > 0;
            // Не вошёл — это не мелкая заметка, а причина, по которой ничего не работает.
            // Пишем красным и прямо говорим, что диктовка не заработает.
            lblWho.ForeColor = has ? Brand.Muted : Brand.Rec;
            lblWho.Font = new Font("Segoe UI", 9f, has ? FontStyle.Regular : FontStyle.Bold);
            lblWho.Text = !has ? L.T("Вход не выполнен — диктовка не работает")
                : (who.Length > 0 ? L.T("Вошли как ") + who : L.T("Доступ настроен"));
        }

        /// <summary>
        /// Ввод ключа руками — для машин без браузера и для общей папки на флешке.
        /// Обычному человеку этот путь не нужен, поэтому он спрятан в отдельное окно.
        /// </summary>
        void ManualKey()
        {
            using (var dlg = new Form
            {
                Text = L.T("Ключ устройства"), ClientSize = new Size(430, 150),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, StartPosition = FormStartPosition.CenterParent,
                BackColor = Brand.Bg, Font = new Font("Segoe UI", 9f),
            })
            {
                var box = new TextBox
                {
                    Left = 16, Top = 44, Width = 398, Text = tbToken.Text,
                    UseSystemPasswordChar = true,
                };
                dlg.Controls.Add(new Label
                {
                    Text = L.T("Ключ выдаётся в кабинете: «Пароль и устройства» → «Устройства»."),
                    Left = 16, Top = 16, Width = 398, Height = 20, ForeColor = Brand.Muted,
                });
                dlg.Controls.Add(box);
                var see = new CheckBox
                {
                    Text = L.T("Показать"), Left = 16, Top = 74, Width = 120, ForeColor = Brand.Muted,
                };
                see.CheckedChanged += delegate { box.UseSystemPasswordChar = !see.Checked; };
                dlg.Controls.Add(see);

                var ok = new Button
                {
                    Text = L.T("Готово"), Left = 218, Top = 104, Width = 110, Height = 30,
                    FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                    ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                    DialogResult = DialogResult.OK,
                };
                ok.FlatAppearance.BorderColor = Brand.OrangeDark;
                dlg.Controls.Add(ok);
                var no = new Button
                {
                    Text = L.T("Отмена"), Left = 336, Top = 104, Width = 78, Height = 30,
                    FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
                    DialogResult = DialogResult.Cancel,
                };
                no.FlatAppearance.BorderColor = Brand.Line;
                dlg.Controls.Add(no);
                dlg.AcceptButton = ok;
                dlg.CancelButton = no;

                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                tbToken.Text = box.Text.Trim();
                who = "";
                ShowWho();
            }
        }

        readonly System.Collections.Generic.List<string> micNames = new System.Collections.Generic.List<string>();

        int BuildText(int y)
        {
            Section(L.T("Текст"), y); y += 22;
            Cap(L.T("Обработка"), y);
            cbMode = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            cbMode.Items.AddRange(ModeNames);
            cbMode.SelectedIndex = Math.Max(0, Array.IndexOf(ModeKeys, src.Mode));
            host.Controls.Add(cbMode); y += 30;

            Cap(L.T("Язык диктовки"), y);
            cbLang = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            cbLang.Items.AddRange(LangNames);
            cbLang.SelectedIndex = Math.Max(0, Array.IndexOf(LangKeys, src.Lang));
            host.Controls.Add(cbLang); y += 30;

            // Микрофон: первым — «как в Windows», дальше все, что видит система.
            Cap(L.T("Микрофон"), y);
            cbMic = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            micNames.Add("");
            cbMic.Items.Add(L.T("Как выбрано в Windows"));
            foreach (string m in Recorder.Devices())
                if (!micNames.Contains(m)) { micNames.Add(m); cbMic.Items.Add(m); }
            // Наушники сейчас отключены — выбор не теряем, а показываем как есть.
            if (!micNames.Contains(src.Mic)) { micNames.Add(src.Mic); cbMic.Items.Add(src.Mic + L.T(" (не подключён)")); }
            cbMic.SelectedIndex = Math.Max(0, micNames.IndexOf(src.Mic));
            host.Controls.Add(cbMic); y += 26;
            host.Controls.Add(new Label
            {
                Text = L.T("Если он отключён, запись идёт с основного микрофона Windows."),
                Left = 18, Top = y, Width = 434, Height = 18, ForeColor = Brand.Muted,
            });
            y += 24;

            // Переводчик — отдельная, выключенная по умолчанию настройка. Без неё
            // текст всегда остаётся на том языке, на котором говорили.
            chkTranslate = new CheckBox
            {
                Text = L.T("Переводить на язык:"), Left = 18, Top = y + 2, Width = 168,
                Checked = !string.IsNullOrEmpty(src.TranslateTo),
            };
            host.Controls.Add(chkTranslate);
            cbTranslate = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            cbTranslate.Items.AddRange(TargetNames);
            cbTranslate.SelectedIndex = Math.Max(0, Array.IndexOf(TargetKeys, src.TranslateTo));
            cbTranslate.Enabled = chkTranslate.Checked;
            chkTranslate.CheckedChanged += delegate { cbTranslate.Enabled = chkTranslate.Checked; };
            host.Controls.Add(cbTranslate); y += 26;
            host.Controls.Add(new Label
            {
                Text = L.T("Включено — что бы вы ни сказали, текст встанет на этом языке.\nВыключено — текст на том языке, на котором говорили."),
                Left = 18, Top = y, Width = 434, Height = 32, ForeColor = Brand.Muted,
            });
            y += 38;

            Cap(L.T("Язык программы"), y);
            cbUi = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            cbUi.Items.AddRange(L.Names);
            cbUi.SelectedIndex = Math.Max(0, Array.IndexOf(L.Codes, src.UiLang));
            host.Controls.Add(cbUi); y += 26;
            host.Controls.Add(new Label
            {
                Text = L.T("Меняется после «Сохранить»."),
                Left = 190, Top = y, Width = 280, Height = 18, ForeColor = Brand.Muted,
                Font = new Font("Segoe UI", 8f),
            });
            return y + 34;
        }

        static readonly string[] EngineKeys = { "online", "auto", "offline" };
        static string[] EngineNames
        {
            get { return new[] { L.T("Онлайн — точнее, с чисткой речи"), L.T("Автоматически — офлайн, когда нет сети"), L.T("Офлайн — всегда без сети") }; }
        }

        /// <summary>
        /// Офлайн-распознавание: модель качается по кнопке, режим — списком,
        /// 26.09.2026: «в настройках загрузка локальной модели и переключение в онлайн».
        /// </summary>
        int BuildOffline(int y)
        {
            Section(L.T("Офлайн-распознавание"), y); y += 22;
            Cap(L.T("Где распознавать"), y);
            cbEngine = new ComboBox { Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
            cbEngine.Items.AddRange(EngineNames);
            cbEngine.SelectedIndex = Math.Max(0, Array.IndexOf(EngineKeys, src.Engine));
            host.Controls.Add(cbEngine); y += 30;

            Cap(L.T("Модель"), y);
            lblModel = new Label { Left = 190, Top = y + 3, Width = 260, Height = 18, ForeColor = Brand.Muted };
            host.Controls.Add(lblModel); y += 24;
            btnModel = new Button
            {
                Left = 190, Top = y, Width = 260, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
            };
            btnModel.FlatAppearance.BorderColor = Brand.Line;
            btnModel.Click += delegate { ModelClick(); };
            host.Controls.Add(btnModel); y += 32;
            pbModel = new ProgressBar { Left = 190, Top = y, Width = 260, Height = 10, Visible = false };
            host.Controls.Add(pbModel); y += 14;
            host.Controls.Add(new Label
            {
                Text = L.T("Офлайн модель распознаёт русский, английский и турецкий, но без чистки речи: текст — как сказали. Онлайн точнее."),
                Left = 18, Top = y, Width = 434, Height = 32, ForeColor = Brand.Muted,
            });
            y += 36;
            RefreshModel();
            return y + 8;
        }

        void RefreshModel()
        {
            if (dl != null) return;
            bool ready = Offline.ModelReady;
            lblModel.Text = ready
                ? L.T("Скачана: ") + Offline.ModelName + " (" + (new System.IO.FileInfo(Offline.ModelPath).Length / 1048576) + L.T(" МБ)")
                : L.T("Не скачана (181 МБ)");
            btnModel.Text = ready ? L.T("Удалить модель") : L.T("Скачать модель");
            btnModel.Enabled = ready || !string.IsNullOrEmpty(src.Token);
            if (!ready && string.IsNullOrEmpty(src.Token)) lblModel.Text += L.T(" — сначала войдите");
        }

        void ModelClick()
        {
            if (dl != null) { dl.Cancel = true; return; }
            if (Offline.ModelReady)
            {
                Offline.Unload();
                try { System.IO.File.Delete(Offline.ModelPath); } catch (Exception e) { MessageBox.Show(e.Message, "VoiceType"); }
                RefreshModel();
                return;
            }
            dl = new ModelDownload();
            btnModel.Text = L.T("Отменить");
            pbModel.Visible = true; pbModel.Value = 0;
            string server = src.Server, token = src.Token;
            dl.Progress = delegate(long got, long total)
            {
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (total > 0) pbModel.Value = (int)Math.Min(100, got * 100 / total);
                        lblModel.Text = L.T("Загрузка: ") + (got / 1048576) + (total > 0 ? " / " + (total / 1048576) : "") + L.T(" МБ");
                    });
                }
                catch { }
            };
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                try { dl.Run(server, token); }
                catch (OperationCanceledException) { err = L.T("Загрузка отменена."); }
                catch (Exception e) { var inner = e; while (inner.InnerException != null) inner = inner.InnerException; err = inner.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        dl = null; pbModel.Visible = false;
                        RefreshModel();
                        if (err != null) lblModel.Text = L.T("Не вышло: ") + err;
                    });
                }
                catch { }
            });
        }

        int BuildTrigger(int y)
        {
            Section(L.T("Как включать запись"), y); y += 22;

            Cap(L.T("Первый способ"), y);
            tbTrig1 = new TextBox { Left = 190, Top = y, Width = 175, ReadOnly = true, TabStop = false };
            host.Controls.Add(tbTrig1);
            host.Controls.Add(PickButton(y, true));
            y += 28;
            // Способ раньше задавался только тем, КАК человек нажал в окне выбора.
            // Угадать это было нельзя, поэтому теперь он выбирается списком.
            cbType1 = TypeBox(y, true); y += 32;

            chkTrig2 = new CheckBox
            {
                Text = L.T("Второй способ:"), Left = 18, Top = y + 2, Width = 165,
                Checked = src.Trigger2On,
            };
            chkTrig2.CheckedChanged += delegate { SyncTrigger(); };
            host.Controls.Add(chkTrig2);
            tbTrig2 = new TextBox { Left = 190, Top = y, Width = 175, ReadOnly = true, TabStop = false };
            host.Controls.Add(tbTrig2);
            host.Controls.Add(PickButton(y, false));
            y += 28;
            cbType2 = TypeBox(y, false); y += 32;

            var note = new Label
            {
                Left = 18, Top = y, Width = 438, Height = 72, ForeColor = Brand.Muted,
                Text = L.T("«Держать» — запись идёт, пока клавиши зажаты.\n")
                     + L.T("«Нажать» — первое нажатие начинает, следующее заканчивает.\n")
                     + L.T("Сочетание любое: Ctrl+Space, Ctrl+Alt, можно держать Ctrl\n")
                     + L.T("и дважды нажать Space."),
            };
            host.Controls.Add(note); y += 76;

            chkStopSingle = new CheckBox
            {
                Text = L.T("Закончить запись можно одиночным нажатием тех же клавиш"),
                Left = 18, Top = y, Width = 432, Checked = src.StopBySingle,
            };
            host.Controls.Add(chkStopSingle); y += 26;

            lblDouble = Cap(L.T("Двойное нажатие, мс"), y);
            numDouble = new NumericUpDown
            {
                Left = 190, Top = y, Width = 120, Minimum = 150, Maximum = 900, Increment = 25,
                Value = Clamp(src.DoubleTapMs, 150, 900),
            };
            host.Controls.Add(numDouble); y += 30;

            lblHold = Cap(L.T("Мин. удержание, мс"), y);
            numHold = new NumericUpDown
            {
                Left = 190, Top = y, Width = 120, Minimum = 0, Maximum = 2000, Increment = 50,
                Value = Clamp(src.HoldMinMs, 0, 2000),
            };
            host.Controls.Add(numHold); y += 28;

            chkSwallow = new CheckBox
            {
                Text = L.T("Эта клавиша — только для диктовки"), Left = 190, Top = y, Width = 260,
                Checked = src.SwallowKey,
            };
            host.Controls.Add(chkSwallow);

            key1 = src.TriggerKey; type1 = src.TriggerType == "combo" ? "tap" : src.TriggerType;
            key2 = src.Trigger2Key; type2 = src.Trigger2Type;
            cbType1.SelectedIndex = Math.Max(0, Array.IndexOf(TypeKeys, type1));
            cbType2.SelectedIndex = Math.Max(0, Array.IndexOf(TypeKeys, type2));
            SyncTrigger();
            return y + 40;
        }

        /// <summary>Список «как нажимать» для одного из двух способов.</summary>
        ComboBox TypeBox(int y, bool first)
        {
            var cb = new ComboBox
            {
                Left = 190, Top = y, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList,
            };
            cb.Items.AddRange(TypeNames);
            cb.SelectedIndexChanged += delegate
            {
                int i = cb.SelectedIndex;
                if (i < 0) return;
                if (first) type1 = TypeKeys[i]; else type2 = TypeKeys[i];
                SyncTrigger();
            };
            host.Controls.Add(cb);
            return cb;
        }

        /// <summary>Кнопка «Задать…» для одного из двух способов.</summary>
        Button PickButton(int y, bool first)
        {
            var b = new Button
            {
                Text = L.T("Задать…"), Left = 372, Top = y, Width = 78, Height = 23,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
            };
            b.FlatAppearance.BorderColor = Brand.Line;
            b.Click += delegate
            {
                using (var cap = new KeyCaptureForm(first ? key1 : key2, first ? type1 : type2))
                {
                    if (cap.ShowDialog(this) != DialogResult.OK) return;
                    if (first) { key1 = cap.CapturedKey; type1 = cap.CapturedType; }
                    else { key2 = cap.CapturedKey; type2 = cap.CapturedType; chkTrig2.Checked = true; }
                    var box = first ? cbType1 : cbType2;
                    box.SelectedIndex = Math.Max(0, Array.IndexOf(TypeKeys, first ? type1 : type2));
                    SyncTrigger();
                }
            };
            return b;
        }

        static decimal Clamp(int v, int lo, int hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        // Подписи и доступность полей под выбранные способы.
        void SyncTrigger()
        {
            tbTrig1.Text = Config.Label(type1, key1);
            tbTrig2.Text = Config.Label(type2, key2);
            tbTrig2.Enabled = cbType2.Enabled = chkTrig2.Checked;
            bool anyDouble = type1 == "double" || (chkTrig2.Checked && type2 == "double");
            bool anyHold = type1 == "hold" || (chkTrig2.Checked && type2 == "hold");
            lblDouble.Enabled = numDouble.Enabled = anyDouble;
            lblHold.Enabled = numHold.Enabled = anyHold;
            chkSwallow.Enabled = anyHold;
        }

        int BuildPaste(int y)
        {
            Section(L.T("Вставка текста"), y); y += 22;
            chkAuto = new CheckBox
            {
                Text = L.T("Вставлять текст туда, где стоит курсор"), Left = 18, Top = y, Width = 432,
                Checked = src.AutoPaste,
            };
            host.Controls.Add(chkAuto); y += 24;

            chkSpace = new CheckBox
            {
                Text = L.T("Отделять вставленный текст пробелом"), Left = 18, Top = y, Width = 432,
                Checked = src.SpaceBefore,
            };
            host.Controls.Add(chkSpace); y += 20;
            host.Controls.Add(new Label
            {
                Text = L.T("Чтобы она не прилипала к предыдущему слову"),
                Left = 38, Top = y, Width = 412, Height = 18, ForeColor = Brand.Muted,
            });
            y += 22;

            chkEsc = new CheckBox
            {
                Text = L.T("Отменять запись клавишей Esc"), Left = 18, Top = y, Width = 432,
                Checked = src.EscCancel,
            };
            host.Controls.Add(chkEsc); y += 20;
            host.Controls.Add(new Label
            {
                Text = L.T("Или щелчком по красной полоске записи"),
                Left = 38, Top = y, Width = 412, Height = 18, ForeColor = Brand.Muted,
            });
            y += 22;

            chkKeep = new CheckBox
            {
                Text = L.T("Оставлять распознанный текст в буфере (вставить по Ctrl+V)"), Left = 18, Top = y, Width = 432,
                Checked = !src.RestoreClipboard,
            };
            host.Controls.Add(chkKeep); y += 24;

            chkSound = new CheckBox
            {
                Text = L.T("Звуковой сигнал в начале и в конце записи"), Left = 18, Top = y, Width = 432,
                Checked = src.Sounds,
            };
            host.Controls.Add(chkSound); y += 24;

            chkStart = new CheckBox
            {
                Text = L.T("Запускать вместе с Windows"), Left = 18, Top = y, Width = 432,
                Checked = src.StartWithWindows,
            };
            host.Controls.Add(chkStart);
            return y + 36;
        }

        const int FooterHeight = 52;

        void BuildButtons()
        {
            var footer = new Panel
            {
                Dock = DockStyle.Bottom, Height = FooterHeight, BackColor = Brand.Bg,
            };
            footer.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Brand.Line))
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            // Панель кладём в окно СРАЗУ: пока она не в окне, её ширина — 200 точек
            // по умолчанию, и кнопки с привязкой к правому краю улетают за экран.
            Controls.Add(footer);

            // Выход из программы — вторым способом, кроме значка в трее: перед
            // обновлением программу надо закрыть, а значок в трее Windows 11 прячет.
            var quit = new Button
            {
                Text = L.T("Закрыть программу"), Left = 18, Top = 10, Width = 142, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg, ForeColor = Brand.Ink,
            };
            quit.FlatAppearance.BorderColor = Brand.Line;
            quit.Click += delegate
            {
                if (MessageBox.Show(L.T("Закрыть VoiceType? Диктовка перестанет работать,\nпока программу не запустят снова."),
                        "VoiceType", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (onQuit != null) onQuit();
            };
            footer.Controls.Add(quit);

            saved = new Label
            {
                Left = 170, Top = 18, Width = 116, Height = 20, ForeColor = Brand.Muted, Text = "",
            };
            footer.Controls.Add(saved);

            var ok = new Button
            {
                Text = L.T("Сохранить"), Top = 10, Width = 110, Height = 32,
                Left = ClientSize.Width - 110 - 78 - 14 - 18,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            ok.FlatAppearance.BorderColor = Brand.OrangeDark;
            // Окно остаётся открытым: настройки часто правят по нескольку раз подряд.
            ok.Click += delegate { Apply(); };
            footer.Controls.Add(ok);

            var close = new Button
            {
                Text = L.T("Закрыть"), Top = 10, Width = 78, Height = 32,
                Left = ClientSize.Width - 78 - 18,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            close.FlatAppearance.BorderColor = Brand.Line;
            close.Click += delegate { Close(); };
            footer.Controls.Add(close);
            AcceptButton = ok;
        }

        /// <summary>Сохранить и применить, не закрывая окно.</summary>
        /// <summary>Новая диктовка — обновить вкладки «История» и «Расход», если они открыты.</summary>
        public void Dictated()
        {
            try
            {
                if (history != null) history.Dictated();
                if (usage != null) usage.Dictated();
            }
            catch { }
        }

        void Apply()
        {
            Collect();
            if (onApply != null) onApply(Result);
            // Вкладкам отдаём те же настройки: иначе после входа они продолжают
            // ходить на сервер со старым ключом и показывают отказ.
            if (history != null) history.UseConfig(Result);
            if (usage != null) usage.UseConfig(Result);
            applied = Snapshot();
            saved.Text = "\u2713 " + DateTime.Now.ToString("HH:mm:ss");
        }

        /// <summary>Слепок значений — по нему видно, есть ли несохранённые правки.</summary>
        string Snapshot()
        {
            return string.Join("|", new string[] {
                tbServer.Text.Trim(), tbToken.Text.Trim(),
                cbMode.SelectedIndex.ToString(), cbLang.SelectedIndex.ToString(), cbMic.SelectedIndex.ToString(),
                chkTranslate.Checked.ToString(), cbTranslate.SelectedIndex.ToString(),
                cbEngine.SelectedIndex.ToString(),
                cbUi.SelectedIndex.ToString(),
                type1, key1, type2, key2, chkTrig2.Checked.ToString(), chkStopSingle.Checked.ToString(),
                numDouble.Value.ToString(), numHold.Value.ToString(),
                chkSwallow.Checked.ToString(), chkAuto.Checked.ToString(),
                chkKeep.Checked.ToString(), chkSound.Checked.ToString(), chkStart.Checked.ToString(),
                chkSpace.Checked.ToString(), chkEsc.Checked.ToString(),
            });
        }

        WheelToScroll wheel;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (wheel != null) { Application.RemoveMessageFilter(wheel); wheel = null; }
            // Закрыли крестиком с несохранёнными правками — спрашиваем, а не теряем молча.
            if (Snapshot() != applied)
            {
                var answer = MessageBox.Show(L.T("Применить несохранённые изменения?"), "VoiceType",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) { e.Cancel = true; if (wheel == null) { wheel = new WheelToScroll(host as ScrollableControl); Application.AddMessageFilter(wheel); } return; }
                if (answer == DialogResult.Yes) Apply();
            }
            base.OnFormClosing(e);
        }

        void Collect()
        {
            Result = new Config
            {
                Path = src.Path,
                Server = tbServer.Text.Trim().TrimEnd(new[] { '/' }),
                Token = tbToken.Text.Trim(),
                Mode = ModeKeys[Math.Max(0, cbMode.SelectedIndex)],
                Lang = LangKeys[Math.Max(0, cbLang.SelectedIndex)],
                TranslateTo = chkTranslate.Checked ? TargetKeys[Math.Max(0, cbTranslate.SelectedIndex)] : "",
                Mic = micNames[Math.Max(0, cbMic.SelectedIndex)],
                Engine = EngineKeys[Math.Max(0, cbEngine.SelectedIndex)],
                UiLang = L.Codes[Math.Max(0, cbUi.SelectedIndex)],
                TriggerType = type1,
                TriggerKey = key1,
                Trigger2Type = type2,
                Trigger2Key = key2,
                Trigger2On = chkTrig2.Checked,
                StopBySingle = chkStopSingle.Checked,
                DoubleTapMs = (int)numDouble.Value,
                HoldMinMs = (int)numHold.Value,
                SwallowKey = chkSwallow.Checked,
                Sounds = chkSound.Checked,
                AutoPaste = chkAuto.Checked,
                SpaceBefore = chkSpace.Checked,
                EscCancel = chkEsc.Checked,
                RestoreClipboard = !chkKeep.Checked,
                StartWithWindows = chkStart.Checked,
            };
        }
    }
}
