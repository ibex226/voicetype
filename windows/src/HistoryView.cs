// История диктовок: последние записи с кнопкой «Копировать».
//
// Свои записи человек видит всегда, чужие — только администратор и только когда
// сам выбрал сотрудника в списке. По умолчанию открываются СВОИ.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceType
{
    /// <summary>
    /// Поле с текстом записи. Колесо мыши отдаёт наружу: иначе, когда курсор
    /// попадал на текст, прокручивался он сам, а список стоял на месте.
    /// </summary>
    class CardText : TextBox
    {
        public Action<int> Wheel;

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEWHEEL = 0x020A;
            if (m.Msg == WM_MOUSEWHEEL)
            {
                if (Wheel != null) Wheel((short)(m.WParam.ToInt64() >> 16));
                return;
            }
            base.WndProc(ref m);
        }
    }

    class HistoryView : UserControl
    {
        Config cfg;
        readonly Panel list = new Panel();
        readonly Label status = new Label();
        readonly ComboBox who = new ComboBox();
        readonly Label whoCap = new Label();
        readonly List<int> whoIds = new List<int>();
        bool loaded;

        public HistoryView(Config cfg)
        {
            this.cfg = cfg;
            Dock = DockStyle.Fill;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            // Выбор сотрудника — только у администратора, у остальных прячется.
            var top = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Brand.Bg };
            whoCap.SetBounds(16, 11, 90, 20);
            whoCap.Text = L.T("Чья история");
            whoCap.ForeColor = Brand.Muted;
            whoCap.Visible = false;
            top.Controls.Add(whoCap);
            who.SetBounds(112, 7, 220, 24);
            who.DropDownStyle = ComboBoxStyle.DropDownList;
            who.Visible = false;
            who.SelectedIndexChanged += delegate { if (loaded) Load2(); };
            top.Controls.Add(who);
            Controls.Add(top);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Brand.Bg };
            var refresh = new Button
            {
                Text = L.T("Обновить"), Left = 16, Top = 6, Width = 100, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
            };
            refresh.FlatAppearance.BorderColor = Brand.Line;
            refresh.Click += delegate { Load2(); };
            bottom.Controls.Add(refresh);
            status.SetBounds(130, 13, 460, 20);
            status.ForeColor = Brand.Muted;
            bottom.Controls.Add(status);
            Controls.Add(bottom);

            list.Dock = DockStyle.Fill;
            list.AutoScroll = true;
            list.BackColor = Brand.Bg;
            list.Padding = new Padding(12);
            Controls.Add(list);
            list.BringToFront();
            list.MouseWheel += delegate(object s, MouseEventArgs e) { ScrollBy(e.Delta); };

            VisibleChanged += delegate { if (Visible && !loaded) Load2(); };
        }

        /// <summary>
        /// Взять свежие настройки. Вкладка держала тот объект, что был при открытии
        /// окна, и после входа логином и паролем продолжала ходить на сервер со старым
        /// ключом — отсюда «401» сразу после успешного входа.
        /// </summary>
        /// <summary>
        /// Только что прошла новая диктовка: показать её, не дожидаясь «Обновить».
        /// Вкладка загружалась один раз при открытии, и пока окно настроек висело
        /// в фоне, свежие записи в ней не появлялись.
        /// </summary>
        public void Dictated()
        {
            loaded = false;
            if (Visible) Load2();
        }

        public void UseConfig(Config c)
        {
            cfg = c;
            loaded = false;
            who.Items.Clear();
            who.Visible = whoCap.Visible = false;
            if (Visible) Load2();
        }

        /// <summary>Одна прокрутка колеса — примерно три строки.</summary>
        void ScrollBy(int delta)
        {
            int y = -list.AutoScrollPosition.Y - delta;
            if (y < 0) y = 0;
            list.AutoScrollPosition = new Point(0, y);
        }

        /// <summary>Колесо должно работать в любой точке списка, а не только над пустотой.</summary>
        void CatchWheel(Control c)
        {
            var text = c as CardText;
            if (text != null) text.Wheel = ScrollBy;
            else c.MouseWheel += delegate(object s, MouseEventArgs e) { ScrollBy(e.Delta); };
            foreach (Control child in c.Controls) CatchWheel(child);
        }

        public void Load2()
        {
            status.Text = L.T("Загружаю…");
            list.Controls.Clear();
            Application.DoEvents();
            try
            {
                var items = Fetch();
                loaded = true;
                if (items.Count == 0) { status.Text = L.T("Пока пусто."); return; }
                int y = 0;
                foreach (var it in items)
                {
                    var card = Card(it.Key, it.Value, y, out y);
                    list.Controls.Add(card);
                    CatchWheel(card);
                }
                status.Text = L.T("Показаны последние ") + items.Count + ".";
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                status.Text = L.T("Не получилось: ") + inner.Message;
            }
        }

        /// <summary>Одна ячейка: текст целиком, рядом кнопка «Копировать».</summary>
        Control Card(string when, string text, int top, out int nextTop)
        {
            int cardWidth = list.ClientSize.Width - 28;
            var box = new CardText
            {
                Multiline = true, ReadOnly = true, WordWrap = true, Text = text,
                Left = 12, Top = 26, Width = cardWidth - 24,
                BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Brand.Ink,
                ScrollBars = ScrollBars.None, TabStop = false,
            };
            // Высота под весь текст с запасом: если поле окажется хоть на строку
            // ниже написанного, оно начнёт прокручиваться само и текст «поедет».
            Size measured = TextRenderer.MeasureText(
                text.Length > 0 ? text : " ", box.Font,
                new Size(box.Width - 8, int.MaxValue), TextFormatFlags.WordBreak);
            box.Height = Math.Max(24, measured.Height + 16);

            var panel = new Panel
            {
                Left = 0, Top = top, Width = cardWidth,
                Height = box.Height + 40, BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
            };
            panel.Controls.Add(new Label
            {
                Text = when, Left = 12, Top = 6, Width = 260, ForeColor = Brand.Muted,
                Font = new Font("Segoe UI", 8f),
            });
            panel.Controls.Add(box);

            var copy = new Button
            {
                Text = L.T("Копировать"), Left = panel.Width - 114, Top = 4, Width = 100, Height = 24,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B), TabStop = false,
            };
            copy.FlatAppearance.BorderColor = Brand.OrangeDark;
            copy.Click += delegate
            {
                try { Clipboard.SetText(text); status.Text = L.T("Скопировано в буфер обмена."); }
                catch (Exception e) { status.Text = L.T("Не удалось скопировать: ") + e.Message; }
            };
            panel.Controls.Add(copy);

            nextTop = top + panel.Height + 10;
            return panel;
        }

        /// <summary>История хранится на сервере и привязана к учётной записи.</summary>
        List<KeyValuePair<string, string>> Fetch()
        {
            var result = new List<KeyValuePair<string, string>>();
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(25);
                string url = cfg.Server.TrimEnd(new[] { '/' }) + "/v1/history?limit=25";
                int pick = who.Visible ? who.SelectedIndex : -1;
                if (pick > 0 && pick - 1 < whoIds.Count) url += "&who=" + whoIds[pick - 1];
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                var resp = client.SendAsync(req).Result;
                string body = resp.Content.ReadAsStringAsync().Result;
                                if ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403)
                    throw new Exception(L.T("Вы не вошли. Настройки → «Войти логином и паролем»."));
                if (!resp.IsSuccessStatusCode) throw new Exception(L.T("сервер вернул ") + (int)resp.StatusCode);
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
                FillUsers(root);
                object items;
                if (!root.TryGetValue("items", out items)) return result;
                foreach (object o in (object[])items)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    object t, w;
                    string text = d.TryGetValue("text", out t) && t != null ? t.ToString() : "";
                    string when = d.TryGetValue("when", out w) && w != null ? w.ToString() : "";
                    if (text.Length > 0) result.Add(new KeyValuePair<string, string>(when, text));
                }
            }
            return result;
        }

        /// <summary>Список сотрудников сервер присылает только администратору.</summary>
        void FillUsers(Dictionary<string, object> root)
        {
            object u;
            if (!root.TryGetValue("users", out u) || !(u is object[])) return;
            if (who.Items.Count > 0) return;         // уже заполнен
            whoIds.Clear();
            who.Items.Add(L.T("Мои записи"));
            foreach (object o in (object[])u)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                object id, name;
                if (!d.TryGetValue("id", out id) || !d.TryGetValue("username", out name)) continue;
                whoIds.Add(Convert.ToInt32(id));
                who.Items.Add(name.ToString());
            }
            who.SelectedIndex = 0;                   // своя история — по умолчанию
            who.Visible = whoCap.Visible = true;
        }
    }
}
