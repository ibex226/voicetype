// Вкладка «Расход»: сколько наговорено за недели и месяцы, сколько слов,
// сколько это стоило и сколько осталось на счетах поставщиков.
//
// Недели считаются от понедельника и границей месяца не режутся — иначе
// «за последние четыре недели» превращалось бы в огрызки месяцев.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Net.Http;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceType
{
    class UsageView : UserControl
    {
        Config cfg;
        readonly Panel sheet = new Panel();
        readonly Label status = new Label();
        bool loaded, money;
        int y;

        public UsageView(Config cfg)
        {
            this.cfg = cfg;
            Dock = DockStyle.Fill;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Brand.Bg };
            var refresh = new Button
            {
                Text = L.T("Обновить"), Left = 16, Top = 6, Width = 100, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg,
            };
            refresh.FlatAppearance.BorderColor = Brand.Line;
            refresh.Click += delegate { Load2(); };
            bottom.Controls.Add(refresh);
            status.SetBounds(130, 13, 330, 20);
            status.ForeColor = Brand.Muted;
            bottom.Controls.Add(status);
            Controls.Add(bottom);

            sheet.Dock = DockStyle.Fill;
            sheet.AutoScroll = true;
            sheet.BackColor = Brand.Bg;
            Controls.Add(sheet);
            sheet.BringToFront();

            VisibleChanged += delegate { if (Visible && !loaded) Load2(); };
        }

        /// <summary>Взять свежие настройки — см. пояснение в HistoryView.</summary>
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
            if (Visible) Load2();
        }

        public void Load2()
        {
            status.Text = L.T("Загружаю…");
            sheet.Controls.Clear();
            Application.DoEvents();
            y = 12;
            try
            {
                Quota();
                Periods();
                Balances();
                loaded = true;
                status.Text = "";
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                status.Text = L.T("Не получилось: ") + inner.Message;
            }
        }

        // ------------------------------------------------------------ куски экрана
        void Quota()
        {
            var q = Get("/v1/quota");
            if (q == null) return;
            Head(L.T("Мой лимит"));
            if (Bool(q, "unlimited"))
            {
                Line(L.T("Ограничения нет"), Mmss(Int(q, "used_sec")) + " " + L.T("за неделю"));
            }
            else
            {
                Line(L.T("Осталось"), Mmss(Int(q, "left_sec")));
                Line(L.T("Использовано"), Mmss(Int(q, "used_sec")) + " " + L.T("из ") + Mmss(Int(q, "limit_sec")));
            }
            y += 8;
        }

        void Periods()
        {
            var b = Get("/v1/breakdown");
            if (b == null) return;
            // Стоимость сервер присылает только владельцу. У остальных поля нет —
            // и колонки с деньгами тоже быть не должно.
            money = false;
            foreach (var p in Items(b, "weeks")) if (p.ContainsKey("cost")) money = true;

            Head(L.T("По неделям"));
            Columns();
            foreach (var p in Items(b, "weeks")) Row(p);
            y += 10;
            Head(L.T("По месяцам"));
            Columns();
            foreach (var p in Items(b, "months")) Row(p, true);
            y += 10;
        }

        void Balances()
        {
            // Счета видит только владелец: у остальных сервер ответит отказом,
            // и раздела просто не будет — это не ошибка.
            var r = Get("/v1/balance");
            if (r == null) return;
            Head(L.T("Счета поставщиков"));
            foreach (var d in Items(r, "balances"))
            {
                // Название в одну строку целиком: в узкой колонке оно обрезалось.
                sheet.Controls.Add(new Label
                {
                    Text = Str(d, "name"), Left = 16, Top = y, Width = 436, Height = 18,
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                });
                y += 20;
                string line = d["left"] == null
                    ? L.T("остаток не введён")
                    : L.T("остаток ") + Usd(Dbl(d, "left")) + Forecast(d);
                sheet.Controls.Add(new Label
                {
                    Text = line, Left = 16, Top = y, Width = 436, Height = 18,
                    ForeColor = d["left"] == null ? Brand.Muted : Brand.Ink,
                });
                y += 20;
                Link(Str(d, "link"));
            }
            y += 6;
            Note(L.T("Остаток вводится в личном кабинете: у поставщиков нет способа\nспросить его программой. Дальше его уменьшает наш счётчик."));
        }

        /// <summary>«Хватит на столько-то». Больше года считать бессмысленно —
        /// расход меняется, точная цифра в тысячах дней только вводит в заблуждение.</summary>
        static string Forecast(Dictionary<string, object> d)
        {
            if (d["days_left"] == null) return "";
            int days = Int(d, "days_left");
            if (Dbl(d, "per_day") <= 0) return "   " + L.T("расхода пока нет");
            if (days > 365) return "   " + L.T("хватит больше чем на год");
            return "   " + L.T("хватит примерно на ") + days + " " + L.T("дн.");
        }

        // ------------------------------------------------------------ рисование
        void Head(string text)
        {
            sheet.Controls.Add(new Label
            {
                Text = text.ToUpperInvariant(), Left = 16, Top = y, Width = 440, Height = 18,
                ForeColor = Brand.Navy, Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            });
            y += 22;
        }

        void Columns()
        {
            AddCell(L.T("период"), 16, 150, true);
            AddCell(L.T("диктовок"), 170, 70, true);
            AddCell(L.T("минут"), 244, 60, true);
            AddCell(L.T("слов"), 308, 70, true);
            if (money) AddCell("$", 382, 70, true);
            y += 20;
        }

        void Row(Dictionary<string, object> p, bool month = false)
        {
            bool cur = Bool(p, "current");
            var f = new Font("Segoe UI", 9f, cur ? FontStyle.Bold : FontStyle.Regular);
            string label = month
                ? (cur ? L.T("текущий месяц") : L.T("предыдущий месяц"))
                : Str(p, "label");
            AddCell(label, 16, 150, false, f);
            AddCell(Int(p, "dictations").ToString(), 170, 70, false, f);
            AddCell(Dbl(p, "minutes").ToString("0.0", CultureInfo.InvariantCulture), 244, 60, false, f);
            AddCell(Int(p, "words").ToString(), 308, 70, false, f);
            if (money) AddCell(Usd(Dbl(p, "cost")), 382, 70, false, f);
            y += 17;
            sheet.Controls.Add(new Label
            {
                Text = Str(p, "from") + " — " + Str(p, "to"), Left = 16, Top = y, Width = 200,
                Height = 14, ForeColor = Brand.Muted, Font = new Font("Segoe UI", 7.5f),
            });
            y += 18;
        }

        void AddCell(string text, int left, int width, bool head, Font font = null)
        {
            sheet.Controls.Add(new Label
            {
                Text = text, Left = left, Top = y, Width = width, Height = 18,
                ForeColor = head ? Brand.Muted : Brand.Ink,
                Font = font ?? new Font("Segoe UI", head ? 7.5f : 9f),
                TextAlign = left > 16 ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft,
            });
        }

        void Line(string name, string value)
        {
            sheet.Controls.Add(new Label
            {
                Text = name, Left = 16, Top = y, Width = 220, Height = 18, ForeColor = Brand.Muted,
            });
            sheet.Controls.Add(new Label
            {
                Text = value, Left = 240, Top = y, Width = 212, Height = 18,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            });
            y += 22;
        }

        void Link(string url)
        {
            var l = new LinkLabel
            {
                Text = url, Left = 16, Top = y, Width = 436, Height = 18,
                LinkColor = Brand.Navy, ActiveLinkColor = Brand.Orange,
                Font = new Font("Segoe UI", 8f),
            };
            l.LinkClicked += delegate
            {
                try { System.Diagnostics.Process.Start(url); } catch { }
            };
            sheet.Controls.Add(l);
            y += 24;
        }

        void Note(string text)
        {
            int h = TextRenderer.MeasureText(text, new Font("Segoe UI", 8f),
                new Size(436, 0), TextFormatFlags.WordBreak).Height + 4;
            sheet.Controls.Add(new Label
            {
                Text = text, Left = 16, Top = y, Width = 436, Height = h,
                ForeColor = Brand.Muted, Font = new Font("Segoe UI", 8f),
            });
            y += h + 8;
        }

        // ------------------------------------------------------------ сервер
        Dictionary<string, object> Get(string path)
        {
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(25);
                var req = new HttpRequestMessage(HttpMethod.Get,
                    cfg.Server.TrimEnd(new[] { '/' }) + path);
                req.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                var resp = client.SendAsync(req).Result;
                string body = resp.Content.ReadAsStringAsync().Result;
                // 403 на счетах — это «не владелец», а не поломка: раздел просто прячем.
                // 403 на счетах — это «не владелец», раздел просто прячем.
                if ((int)resp.StatusCode == 403) return null;
                if ((int)resp.StatusCode == 401)
                    throw new Exception(L.T("Вы не вошли. Настройки → «Войти логином и паролем»."));
                if (!resp.IsSuccessStatusCode)
                    throw new Exception(L.T("сервер вернул ") + (int)resp.StatusCode);
                return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
            }
        }

        static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || !(v is object[])) yield break;
            foreach (object o in (object[])v)
            {
                var m = o as Dictionary<string, object>;
                if (m != null) yield return m;
            }
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        static int Int(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }

        static double Dbl(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        static bool Bool(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null &&
                   v.ToString().ToLowerInvariant() == "true";
        }

        static string Usd(double v)
        {
            return "$" + v.ToString(v < 0.01 ? "0.0000" : "0.00", CultureInfo.InvariantCulture);
        }

        static string Mmss(int sec)
        {
            int m = sec / 60, s = sec % 60;
            return m > 0 ? m + " " + L.T("мин") + (s > 0 ? " " + s + " " + L.T("с") : "")
                         : s + " " + L.T("с");
        }
    }
}
