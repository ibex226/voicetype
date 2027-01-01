// «Сообщить о проблеме»: пара слов от человека, журнал прикладывается сам.
//
// Раньше у человека был один путь — написать администратору. Теперь описание и журнал уходят
// обращением в кабинет, ответ он увидит там же и в этой программе.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace VoiceType
{
    class ReportForm : Form
    {
        public string Text2 { get { return box.Text.Trim(); } }
        readonly TextBox box = new TextBox();

        public ReportForm()
        {
            Text = L.T("Сообщить о проблеме");
            ClientSize = new Size(440, 250);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            var head = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 40, BackColor = Brand.Navy };
            head.Controls.Add(new Label
            {
                Text = L.T("Что случилось?"), Left = 16, Top = 10, Width = 380,
                ForeColor = Color.White, BackColor = Brand.Navy, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            });
            Controls.Add(head);

            Controls.Add(new Label
            {
                Text = L.T("В двух словах: что делали и что пошло не так. Журнал программы приложится сам."),
                Left = 16, Top = 50, Width = 410, Height = 34, ForeColor = Brand.Muted,
            });
            box.SetBounds(16, 88, 408, 96);
            box.Multiline = true;
            box.ScrollBars = ScrollBars.Vertical;
            Controls.Add(box);

            var ok = new Button
            {
                Text = L.T("Отправить"), Left = 214, Top = 200, Width = 120, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange, ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold), DialogResult = DialogResult.OK,
            };
            ok.FlatAppearance.BorderColor = Brand.OrangeDark;
            Controls.Add(ok);
            var cancel = new Button
            {
                Text = L.T("Отмена"), Left = 342, Top = 200, Width = 82, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg, DialogResult = DialogResult.Cancel,
            };
            cancel.FlatAppearance.BorderColor = Brand.Line;
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += delegate { box.Focus(); };
        }
    }
}
