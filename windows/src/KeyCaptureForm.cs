// Окно «нажмите клавишу»: само распознаёт, что нажали — одиночно, дважды или с удержанием.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VoiceType
{
    class KeyCaptureForm : Form
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        /// <summary>Что получилось: клавиша и способ (double / hold / combo).</summary>
        public string CapturedKey { get; private set; }
        public string CapturedType { get; private set; }

        const int HOLD_MS = 350;      // дольше — считаем удержанием
        const int DOUBLE_MS = 450;    // второе нажатие за это время — двойное

        Label big, hint;
        RadioButton rbTap, rbDouble, rbHold;
        Button ok;

        Gesture g;

        public KeyCaptureForm(string currentKey, string currentType)
        {
            Text = L.T("Выбор клавиши");
            ClientSize = new Size(430, 330);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;

            var head = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 44, BackColor = Brand.Navy };
            head.Controls.Add(new Label
            {
                Text = L.T("Нажмите клавиши"), Left = 16, Top = 12, Width = 400,
                ForeColor = Color.White, BackColor = Brand.Navy,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            });
            Controls.Add(head);

            big = new Label
            {
                Text = currentKey, Left = 16, Top = 62, Width = 398, Height = 42,
                TextAlign = ContentAlignment.MiddleCenter, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Brand.Navy,
            };
            Controls.Add(big);

            hint = new Label
            {
                Left = 16, Top = 110, Width = 398, Height = 36, ForeColor = Brand.Muted,
                Text = L.T("Хоть одну клавишу, хоть сочетание: Ctrl+Space, Ctrl+Alt.\nМожно держать Ctrl и дважды нажать Space — это тоже сочетание."),
            };
            Controls.Add(hint);

            rbTap = new RadioButton
            {
                Left = 16, Top = 156, Width = 398, Height = 22,
                Text = L.T("Нажать один раз — начать, нажать снова — закончить"),
            };
            rbDouble = new RadioButton
            {
                Left = 16, Top = 180, Width = 398, Height = 22,
                Text = L.T("Нажать дважды подряд — начать, дважды — закончить"),
            };
            rbHold = new RadioButton
            {
                Left = 16, Top = 204, Width = 398, Height = 22,
                Text = L.T("Держать, пока говорю (отпустил — отправилось)"),
            };
            rbHold.Checked = currentType == "hold";
            rbDouble.Checked = currentType == "double";
            rbTap.Checked = !rbHold.Checked && !rbDouble.Checked;
            Controls.Add(rbTap);
            Controls.Add(rbDouble);
            Controls.Add(rbHold);

            CapturedKey = currentKey;
            CapturedType = rbHold.Checked ? "hold" : rbDouble.Checked ? "double" : "tap";
            g = new Gesture(CapturedKey, CapturedType);

            ok = new Button
            {
                Text = L.T("Готово"), Left = 218, Top = 258, Width = 110, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold), DialogResult = DialogResult.OK,
            };
            ok.FlatAppearance.BorderColor = Brand.OrangeDark;
            ok.Click += delegate { Finish(); };
            Controls.Add(ok);

            var cancel = new Button
            {
                Text = L.T("Отмена"), Left = 336, Top = 258, Width = 78, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg, DialogResult = DialogResult.Cancel,
            };
            cancel.FlatAppearance.BorderColor = Brand.Line;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        // Все нажатия забираем себе: иначе пробел «нажмёт» кнопку Готово,
        // а Tab уведёт фокус. Выход из окна — мышью или клавишей Esc.
        protected override void WndProc(ref Message m)
        {
            const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
            if (m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN)
            {
                if ((int)m.WParam == 0x1B) { DialogResult = DialogResult.Cancel; Close(); return; }
                OnCapturedDown((int)m.WParam);
                return;
            }
            if (m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYUP)
            {
                OnCapturedUp((int)m.WParam);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Фокус ни на одной кнопке: все нажатия должны приходить самому окну.
            foreach (Control c in Controls) c.TabStop = false;
            ActiveControl = null;
        }

        void OnCapturedDown(int vk)
        {
            g.Press(NameOf(vk), Environment.TickCount);
            Show(g.Key, g.Type);
        }

        void OnCapturedUp(int vk)
        {
            g.Release(NameOf(vk), Environment.TickCount);
            Show(g.Key, g.Type);
            rbHold.Checked = g.Type == "hold";
            rbDouble.Checked = g.Type == "double";
            rbTap.Checked = g.Type == "tap";
        }

        void Show(string key, string type)
        {
            if (string.IsNullOrEmpty(key)) return;
            CapturedKey = key;
            CapturedType = type;
            big.Text = key + "   \u2014   " + Describe(type);
        }

        static string Describe(string type) { return Gesture.Describe(type); }

        void Finish()
        {
            // Последнее слово — за переключателями внизу.
            CapturedType = rbHold.Checked ? "hold" : rbDouble.Checked ? "double" : "tap";
        }

        static bool Held(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        /// <summary>Имя клавиши в том виде, в каком его понимает остальная программа.</summary>
        static string NameOf(int vk)
        {
            switch (vk)
            {
                case 0x11: return Held(0xA3) ? "RCtrl" : "Ctrl";
                case 0xA2: return "Ctrl";
                case 0xA3: return "RCtrl";
                case 0x12: return Held(0xA5) ? "RAlt" : "Alt";
                case 0xA4: return "Alt";
                case 0xA5: return "RAlt";
                case 0x10: return Held(0xA1) ? "RShift" : "Shift";
                case 0xA0: return "Shift";
                case 0xA1: return "RShift";
                case 0x5B: case 0x5C: return "Win";
                case 0x14: return "CapsLock";
                case 0x20: return "Space";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x1B: return null;              // Esc — это отмена окна
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x24: return "Home";
                case 0x23: return "End";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
            }
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);
            if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return ((char)vk).ToString();
            return null;
        }
    }
}
