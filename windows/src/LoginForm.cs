// Вход по логину и паролю прямо из программы.
//
// Раньше токен надо было руками взять в кабинете и вставить в поле. Один раз
// это терпимо, но когда токен отзывают — например, после смены пароля или замены
// ключей — человек остаётся с непонятным «сервер вернул 401» и без диктовки.
// Пароль здесь нигде не сохраняется: сервер меняет его на токен устройства,
// он и ложится в настройки.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceType
{
    class LoginForm : Form
    {
        /// <summary>Токен устройства, если вход удался.</summary>
        public string Token = "";
        public string User = "";

        readonly string server;
        readonly TextBox tbUser = new TextBox();
        readonly TextBox tbPass = new TextBox();
        readonly TextBox tbCaptcha = new TextBox();
        readonly Label capLabel = new Label();
        readonly Label msg = new Label();
        string captchaId = "";

        public LoginForm(string server, string user)
        {
            this.server = (server ?? "").TrimEnd(new[] { '/' });
            Text = L.T("Вход");
            ClientSize = new Size(420, 280);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);

            var head = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 40, BackColor = Brand.Navy };
            head.Controls.Add(new Label
            {
                Text = L.T("Вход по логину и паролю"), Left = 16, Top = 10, Width = 380,
                ForeColor = Color.White, BackColor = Brand.Navy,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            });
            Controls.Add(head);

            int y = 56;
            Row(L.T("Логин"), tbUser, y, false); y += 32;
            Row(L.T("Пароль"), tbPass, y, true); y += 32;
            tbUser.Text = user ?? "";

            // Капча появляется только если сервер её попросил — после неудачных попыток.
            capLabel.SetBounds(16, y + 3, 150, 20);
            capLabel.ForeColor = Brand.Muted;
            capLabel.Visible = false;
            Controls.Add(capLabel);
            tbCaptcha.SetBounds(176, y, 228, 22);
            tbCaptcha.Visible = false;
            Controls.Add(tbCaptcha);
            y += 32;

            msg.SetBounds(16, y, 390, 66);
            msg.ForeColor = Brand.Muted;
            msg.Text = L.T("Программа не хранит пароль: сервер меняет его на ключ\nэтого компьютера, его и запишем в настройки.");
            Controls.Add(msg);

            var ok = new Button
            {
                Text = L.T("Войти"), Left = 196, Top = 230, Width = 120, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            };
            ok.FlatAppearance.BorderColor = Brand.OrangeDark;
            ok.Click += delegate { Try(); };
            Controls.Add(ok);

            // «Забыли пароль» — прямо отсюда, без похода в браузер. Ссылка уйдёт
            // на почту, указанную в личном кабинете.
            var forgot = new LinkLabel
            {
                Text = L.T("Забыли пароль?"), Left = 16, Top = 238, Width = 150, Height = 20,
                LinkColor = Brand.Navy, ActiveLinkColor = Brand.Orange,
            };
            forgot.Click += delegate { Forgot(); };
            Controls.Add(forgot);

            var cancel = new Button
            {
                Text = L.T("Отмена"), Left = 324, Top = 230, Width = 80, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Bg, DialogResult = DialogResult.Cancel,
            };
            cancel.FlatAppearance.BorderColor = Brand.Line;
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        void Row(string caption, TextBox box, int y, bool secret)
        {
            Controls.Add(new Label { Text = caption, Left = 16, Top = y + 3, Width = 150, ForeColor = Brand.Muted });
            box.SetBounds(176, y, 228, 22);
            box.UseSystemPasswordChar = secret;
            Controls.Add(box);
        }

        void Try()
        {
            msg.ForeColor = Brand.Muted;
            msg.Text = L.T("Проверяю…");
            Application.DoEvents();
            try
            {
                var ser = new JavaScriptSerializer();
                var payload = new Dictionary<string, string>
                {
                    { "username", tbUser.Text.Trim() },
                    { "password", tbPass.Text },
                    // Не имя компьютера (оно часто содержит имя человека), а род устройства
                    // и короткий устойчивый номер: хватает, чтобы отличить ноутбук от ПК
                    // и отозвать нужный ключ. Решение 26.09.2026, страница приватности.
                    { "device", DeviceLabel() },
                    // Род устройства: по нему сервер считает лимит отдельно
                    // для компьютеров и отдельно для телефонов.
                    { "kind", "windows" },
                    { "captcha_id", captchaId },
                    { "captcha_answer", tbCaptcha.Text.Trim() },
                };
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(25);
                    var content = new StringContent(ser.Serialize(payload), Encoding.UTF8, "application/json");
                    var resp = client.PostAsync(server + "/v1/login", content).Result;
                    string body = resp.Content.ReadAsStringAsync().Result;
                    if (!resp.IsSuccessStatusCode) { Refuse(body, ser); return; }
                    var d = (Dictionary<string, object>)ser.DeserializeObject(body);
                    object t, u;
                    Token = d.TryGetValue("token", out t) && t != null ? t.ToString() : "";
                    User = d.TryGetValue("user", out u) && u != null ? u.ToString() : "";
                    if (Token.Length == 0) { Fail(L.T("сервер не выдал ключ")); return; }
                }
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                Fail(inner.Message);
            }
        }

        /// <summary>
        /// Забыли пароль: сервер пошлёт на почту из личного кабинета одноразовую
        /// ссылку. Почта не указана — он так и ответит, и человек увидит это здесь,
        /// а не будет ждать письма, которого не будет.
        /// </summary>
        void Forgot()
        {
            string user = tbUser.Text.Trim();
            if (user.Length == 0)
            {
                Fail(L.T("Сначала впишите логин — ссылка уйдёт на почту из его профиля."));
                tbUser.Focus();
                return;
            }
            msg.ForeColor = Brand.Muted;
            msg.Text = L.T("Отправляю…");
            Application.DoEvents();
            try
            {
                var ser = new JavaScriptSerializer();
                var payload = new Dictionary<string, string> { { "username", user } };
                var content = new StringContent(ser.Serialize(payload), Encoding.UTF8, "application/json");
                var resp = Net.Quick.PostAsync(server + "/v1/forgot", content).Result;
                string body = resp.Content.ReadAsStringAsync().Result;
                if (!resp.IsSuccessStatusCode) { Refuse(body, ser); return; }
                var d = (Dictionary<string, object>)ser.DeserializeObject(body);
                object m;
                string where = d.TryGetValue("email", out m) && m != null ? m.ToString() : "";
                msg.ForeColor = Brand.Navy;
                // Сервер не говорит, есть ли такой логин: для неизвестного ответ тот же, без адреса.
                msg.Text = (where.Length > 0 ? L.T("Ссылка отправлена на ") + where
                                             : L.T("Если такой логин есть, письмо отправлено на почту из его профиля")) +
                    L.T(".\nОткройте письмо и задайте новый пароль — ссылка живёт час.\nПотом вернитесь сюда и войдите заново.");
            }
            catch (Exception e)
            {
                var inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                Fail(inner.Message);
            }
        }

        /// <summary>«Ноутбук 4F2A» / «Компьютер 91C0»: род по батарее, номер — от имени машины, необратимо.</summary>
        public static string DeviceLabel()
        {
            string kind = L.T("Компьютер");
            try { if (SystemInformation.PowerStatus.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery) kind = L.T("Ноутбук"); } catch { }
            string tag = "";
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes("voicetype:" + Environment.MachineName));
                    tag = BitConverter.ToString(h, 0, 2).Replace("-", "");
                }
            }
            catch { }
            return kind + (tag.Length > 0 ? " " + tag : "");
        }

        /// <summary>Отказ сервера: показать причину и, если он просит, пример капчи.</summary>
        void Refuse(string body, JavaScriptSerializer ser)
        {
            string why = L.T("Неверный логин или пароль.");
            // Сервер объясняет и отказ по числу устройств — показываем его слова.
            try
            {
                var d = (Dictionary<string, object>)ser.DeserializeObject(body);
                object det;
                if (d.TryGetValue("detail", out det))
                {
                    var dd = det as Dictionary<string, object>;
                    if (dd == null) { why = det.ToString(); }
                    else
                    {
                        object m, cap;
                        if (dd.TryGetValue("message", out m) && m != null) why = m.ToString();
                        if (dd.TryGetValue("captcha", out cap) && cap is Dictionary<string, object>)
                        {
                            var c = (Dictionary<string, object>)cap;
                            object cid, q;
                            captchaId = c.TryGetValue("id", out cid) && cid != null ? cid.ToString() : "";
                            capLabel.Text = c.TryGetValue("question", out q) && q != null ? q.ToString() : "";
                            capLabel.Visible = tbCaptcha.Visible = captchaId.Length > 0;
                            tbCaptcha.Text = "";
                        }
                    }
                }
            }
            catch { }
            Fail(why);
        }

        void Fail(string why)
        {
            msg.ForeColor = Brand.Rec;
            msg.Text = why;
        }
    }
}
