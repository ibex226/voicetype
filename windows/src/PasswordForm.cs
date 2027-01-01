// Смена пароля прямо из программы. То же самое можно сделать в личном кабинете,
// но человек с ноутбуком чаще открывает программу, чем сайт.
//
// Пароль меняется на сервере: программа его нигде не хранит и не запоминает.
// Устройство, с которого меняют, остаётся подключённым — иначе программа
// отключала бы сама себя тем же действием. Остальные устройства отключаются.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceType
{
    class PasswordForm : Form
    {
        readonly Config cfg;
        readonly TextBox tbOld = new TextBox();
        readonly TextBox tbNew = new TextBox();
        readonly TextBox tbNew2 = new TextBox();
        readonly Label msg = new Label();

        public PasswordForm(Config cfg)
        {
            this.cfg = cfg;
            Text = L.T("Смена пароля");
            ClientSize = new Size(420, 260);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            var head = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 40, BackColor = Brand.Navy };
            head.Controls.Add(new Label
            {
                Text = L.T("Смена пароля"), Left = 16, Top = 10, Width = 380,
                ForeColor = Color.White, BackColor = Brand.Navy,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            });
            Controls.Add(head);

            int y = 56;
            y = Row(L.T("Текущий пароль"), tbOld, y);
            y = Row(L.T("Новый пароль"), tbNew, y);
            y = Row(L.T("Ещё раз"), tbNew2, y);

            msg.SetBounds(16, y + 4, 390, 36);
            msg.ForeColor = Brand.Muted;
            Controls.Add(msg);

            var ok = new Button
            {
                Text = L.T("Сменить"), Left = 196, Top = 210, Width = 120, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            };
            ok.FlatAppearance.BorderColor = Brand.OrangeDark;
            ok.Click += delegate { Change(); };
            Controls.Add(ok);

            var cancel = new Button
            {
                Text = L.T("Закрыть"), Left = 324, Top = 210, Width = 80, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg, DialogResult = DialogResult.Cancel,
            };
            cancel.FlatAppearance.BorderColor = Brand.Line;
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        int Row(string caption, TextBox box, int y)
        {
            Controls.Add(new Label { Text = caption, Left = 16, Top = y + 3, Width = 150, ForeColor = Brand.Muted });
            box.SetBounds(176, y, 228, 22);
            box.UseSystemPasswordChar = true;
            Controls.Add(box);
            return y + 32;
        }

        void Change()
        {
            msg.ForeColor = Brand.Muted;
            if (tbNew.Text != tbNew2.Text) { Fail(L.T("Новый пароль введён по-разному.")); return; }
            if (tbNew.Text.Length < 8) { Fail(L.T("Новый пароль короче восьми знаков.")); return; }
            if (string.IsNullOrEmpty(cfg.Token)) { Fail(L.T("Сначала впишите токен устройства.")); return; }
            msg.Text = L.T("Меняю…");
            Application.DoEvents();
            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(25);
                    var req = new HttpRequestMessage(HttpMethod.Post,
                        cfg.Server.TrimEnd(new[] { '/' }) + "/v1/password");
                    req.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cfg.Token);
                    var ser = new JavaScriptSerializer();
                    var body = ser.Serialize(new Dictionary<string, string>
                    {
                        { "old", tbOld.Text }, { "new", tbNew.Text },
                    });
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    var resp = client.SendAsync(req).Result;
                    string text = resp.Content.ReadAsStringAsync().Result;
                    if (!resp.IsSuccessStatusCode)
                    {
                        // Сервер объясняет причину словами — показываем её, а не код.
                        string why = "" + (int)resp.StatusCode;
                        try
                        {
                            var d = (Dictionary<string, object>)ser.DeserializeObject(text);
                            object det;
                            if (d.TryGetValue("detail", out det) && det != null) why = det.ToString();
                        }
                        catch { }
                        Fail(why);
                        return;
                    }
                }
                msg.ForeColor = Brand.Navy;
                msg.Text = L.T("Пароль изменён. Остальные устройства отключены —\nна них нужно вставить новый токен.");
                tbOld.Text = tbNew.Text = tbNew2.Text = "";
                Log.Say("пароль изменён из программы");
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                Fail(inner.Message);
            }
        }

        void Fail(string why)
        {
            msg.ForeColor = Brand.Rec;
            msg.Text = L.T("Не вышло: ") + why;
        }
    }
}
