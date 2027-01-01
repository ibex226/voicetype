// Полоска «идёт запись» поверх всех окон. Значок в трее Windows 11 прячет,
// и без этого человек не понимает, слышит его программа или нет.
//
// По полоске можно щёлкнуть мышью — запись отменится, ничего не уйдёт на
// распознавание. Это дешевле, чем останавливать запись: остановка отправляет
// звук на сервер и тратит токены, а передумать человек может и на середине фразы.
// При наведении полоска темнеет и прямо говорит, что произойдёт.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VoiceType
{
    class Indicator : Form
    {
        readonly Label text = new Label();
        readonly Timer tick = new Timer { Interval = 500 };
        DateTime since;
        bool recording;
        bool hovered;

        /// <summary>Человек щёлкнул по полоске: запись или распознавание отменяются.</summary>
        public Action OnCancel;

        public Indicator()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(212, 46);
            BackColor = Brand.Navy;

            text.Dock = DockStyle.Fill;
            text.TextAlign = ContentAlignment.MiddleCenter;
            text.ForeColor = Color.White;
            text.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            Controls.Add(text);

            // Клики и наведение ловим и на самой полоске, и на надписи: надпись
            // закрывает окно целиком, и без неё мышь до окна просто не доходит.
            Cursor = text.Cursor = Cursors.Hand;
            foreach (Control c in new Control[] { this, text })
            {
                c.Click += delegate { Cancel(); };
                c.MouseEnter += delegate { hovered = true; Repaint(); };
                c.MouseLeave += delegate { hovered = false; Repaint(); };
            }

            tick.Tick += delegate { Refresh2(); };
        }

        /// <summary>Окно не должно забирать фокус: иначе текст уйдёт не в то поле.</summary>
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
                var p = base.CreateParams;
                p.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return p;
            }
        }

        void Place()
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 24);
        }

        void Cancel()
        {
            if (OnCancel != null) OnCancel();
        }

        /// <summary>Перерисовать под текущее состояние: наведена мышь или нет.</summary>
        void Repaint()
        {
            if (!Visible) return;
            BackColor = hovered
                ? (recording ? Brand.RecDark : Brand.OrangeDark)
                : (recording ? Brand.Rec : Brand.Orange);
            Refresh2();
        }

        public void ShowRecording()
        {
            recording = true;
            since = DateTime.Now;
            BackColor = hovered ? Brand.RecDark : Brand.Rec;
            Refresh2();
            Place();
            if (!Visible) Show();
            tick.Start();
        }

        public void ShowBusy()
        {
            recording = false;
            BackColor = hovered ? Brand.OrangeDark : Brand.Orange;
            text.ForeColor = hovered ? Color.White : Color.FromArgb(0x1B, 0x1B, 0x1B);
            text.Text = hovered ? L.T("\u2715  Отменить") : L.T("Распознаю…");
            Place();
            if (!Visible) Show();
        }

        public void Done()
        {
            tick.Stop();
            hovered = false;
            text.ForeColor = Color.White;
            if (Visible) Hide();
        }

        void Refresh2()
        {
            if (!recording)
            {
                // Распознавание: отменить ещё можно — текст просто не встанет в поле.
                text.ForeColor = hovered ? Color.White : Color.FromArgb(0x1B, 0x1B, 0x1B);
                text.Text = hovered ? L.T("\u2715  Отменить") : L.T("Распознаю…");
                return;
            }
            text.ForeColor = Color.White;
            if (hovered) { text.Text = L.T("\u2715  Отменить запись"); return; }
            int sec = (int)(DateTime.Now - since).TotalSeconds;
            text.Text = L.T("● Запись…  ") + sec + L.T(" с");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255)))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }
}
