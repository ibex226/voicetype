// Вкладка «Информация»: версия и дата сборки.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace VoiceType
{
    class InfoView : UserControl
    {
        public InfoView()
        {
            Dock = DockStyle.Fill;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            int y = 16;
            Add(new Label
            {
                Text = "VoiceType", Left = 18, Top = y, Width = 400, Height = 30,
                Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = Brand.Navy,
            });
            y += 34;

            Add(Row(L.T("Версия сборки"), Version(), y)); y += 24;
            Add(Row(L.T("Дата сборки"), BuildDate(), y)); y += 24;

        }

        void Add(Control c) { Controls.Add(c); }

        static Control Row(string name, string value, int y)
        {
            var p = new Panel { Left = 18, Top = y, Width = 430, Height = 22, BackColor = Brand.Bg };
            p.Controls.Add(new Label { Text = name, Left = 0, Top = 2, Width = 150, ForeColor = Brand.Muted });
            p.Controls.Add(new Label { Text = value, Left = 155, Top = 2, Width = 270 });
            return p;
        }

        /// <summary>Номер версии берём из отметки сборки — он же стоит в имени файла.</summary>
        static string Version() { return "v" + Build.Version; }

        /// <summary>Когда собрана программа. Время файла не годится: при скачивании
        /// оно становится временем загрузки, и «дата сборки» врёт.</summary>
        static string BuildDate() { return Build.When; }
    }
}
