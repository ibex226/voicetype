// Вкладка «Инструкция»: что делать человеку, который первый раз видит программу.
// Всё, что раньше приходилось объяснять на словах: где взять логин, где токен,
// как включить запись и что делать, если текст не встал в поле.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace VoiceType
{
    class HelpView : UserControl
    {
        readonly Config cfg;
        int y;
        Panel sheet;

        public HelpView(Config config)
        {
            cfg = config;
            Dock = DockStyle.Fill;
            BackColor = Brand.Bg;
            ForeColor = Brand.Ink;
            Font = new Font("Segoe UI", 9f);
            AutoScroll = true;

            sheet = new Panel { Left = 0, Top = 0, Width = 452, Height = 1200, BackColor = Brand.Bg };
            Controls.Add(sheet);

            y = 14;
            Head(L.T("С чего начать"));
            Step(1, L.T("Личный кабинет"), L.T("Откройте ") + Short(cfg.Server) + L.T(" в браузере. ")
                + L.T("Логин и пароль выдаёт администратор. Своей регистрации нет: ")
                + L.T("кабинет закрытый, учётные записи заводятся вручную."));
            Step(2, L.T("Войти в программе"), L.T("Вкладка «Настройки» → «Войти логином и паролем» → ")
                + L.T("те же логин и пароль, что на сайте. Ключ программа получит сама."));
            Step(3, L.T("Готово"), L.T("В трее у часов появится синий значок. Красным он горит ")
                + L.T("во время записи, оранжевым — пока идёт распознавание."));

            Head(L.T("Если передумали диктовать"));
            Text(L.T("Нажмите Esc — запись отменится, ничего не уйдёт на распознавание ")
                + L.T("и расход не вырастет. Esc ловится ТОЛЬКО пока идёт диктовка; ")
                + L.T("в остальное время это обычная клавиша. ")
                + L.T("То же самое делает мышь: во время записи в правом нижнем углу горит ")
                + L.T("красная полоска, наведите на неё — она потемнеет и предложит «Отменить запись». Щёлкните — ")
                + L.T("запись выбрасывается, на распознавание ничего не уходит и расход не растёт. ")
                + L.T("Пока полоска оранжевая («Распознаю…»), щелчок по ней тоже отменяет: ")
                + L.T("текст не встанет в поле."));

            Head(L.T("Зачем нужен ключ устройства"));
            Text(L.T("Пароль — для сайта, ключ — для программы; она получает его при входе ")
                + L.T("и хранит вместо пароля. Ключ привязан к одному устройству: ноутбук ")
                + L.T("потеряли или отдали — ключ отзывается в кабинете, и пароль менять не нужно."));

            Head(L.T("Как сменить пароль"));
            Text(L.T("В настройках, раздел «Доступ» → «Сменить пароль…». То же самое есть "
                + "в кабинете на странице «Пароль и устройства». После смены все ОСТАЛЬНЫЕ "
                + "устройства отключаются — на них нужно будет вставить новый токен. "
                + "Это и есть смысл смены пароля."));

            Head(L.T("Как поставить обновление"));
            Text(L.T("Новый файл не запишется поверх работающей программы — Windows держит "
                + "его занятым. Поэтому сначала выйдите из VoiceType, двумя способами на выбор:"));
            Bullet(L.T("В трее у часов нажмите стрелку вверх — там Windows прячет значки. "
                + "Найдите значок VoiceType, правый клик → «Выход»."));
            Bullet(L.T("Или прямо здесь: кнопка «Закрыть программу» внизу окна."));
            Text(L.T("Потом замените VoiceType.exe на скачанный и запустите. Настройки и токен "
                + "останутся — они лежат отдельно от программы."));

            Head(L.T("Как диктовать"));
            Text(L.T("Способ задаётся в настройках, их два и работают оба сразу:"));
            Bullet(L.T("Держать клавиши, пока говорите — отпустили, и текст поехал на распознавание."));
            Bullet(L.T("Нажать дважды — начали, нажать ещё раз — закончили."));
            Text(L.T("Сочетание любое: Ctrl+Space, Ctrl+Alt, можно держать Ctrl и дважды нажать Space. ")
                + L.T("Нажмите «Задать…» и просто повторите нужный жест — программа его запишет."));
            Text(L.T("Значок в трее показывает, что происходит: синий — ждёт, красный — пишет, ")
                + L.T("оранжевый — распознаёт."));

            Head(L.T("Текст не встал в поле"));
            Text(L.T("Он всегда остаётся в буфере обмена — нажмите Ctrl+V. ")
                + L.T("Так бывает, если за время распознавания вы перешли в другое окно ")
                + L.T("или окно не принимает вставку (некоторые административные и RDP-окна)."));

            Head(L.T("Если что-то не так"));
            Text(L.T("Правый клик по значку в трее:"));
            Bullet(L.T("«Проверить микрофон и сервер» — проверка по шагам, видно, где обрыв."));
            Bullet(L.T("«Отправить журнал разработчику» — журнал уходит мне, и я вижу причину."));

            var open = new Button
            {
                Text = L.T("Открыть личный кабинет"), Left = 18, Top = y + 6, Width = 210, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Brand.Orange,
                ForeColor = Color.FromArgb(0x1B, 0x1B, 0x1B),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            };
            open.FlatAppearance.BorderColor = Brand.OrangeDark;
            open.Click += delegate
            {
                try { Process.Start(cfg.Server.TrimEnd(new[] { '/' })); } catch { }
            };
            sheet.Controls.Add(open);
            sheet.Height = y + 60;
        }

        static string Short(string url)
        {
            string s = (url ?? "").Replace("https://", "").Replace("http://", "");
            return s.TrimEnd(new[] { '/' });
        }

        void Head(string text)
        {
            sheet.Controls.Add(new Label
            {
                Text = text, Left = 18, Top = y, Width = 420, Height = 22,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Brand.Navy,
            });
            y += 26;
        }

        /// <summary>Высоту считаем по тексту: на глаз её подобрать нельзя, обрежется.</summary>
        int HeightOf(string text, int width, Font font)
        {
            return TextRenderer.MeasureText(text, font, new Size(width, 0),
                                            TextFormatFlags.WordBreak).Height + 4;
        }

        void Text(string text)
        {
            var f = Font;
            int h = HeightOf(text, 416, f);
            sheet.Controls.Add(new Label { Text = text, Left = 18, Top = y, Width = 416, Height = h });
            y += h + 8;
        }

        void Bullet(string text)
        {
            int h = HeightOf(text, 396, Font);
            sheet.Controls.Add(new Label
            {
                Text = "•", Left = 18, Top = y, Width = 14, Height = 18, ForeColor = Brand.Orange,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            });
            sheet.Controls.Add(new Label { Text = text, Left = 36, Top = y, Width = 398, Height = h });
            y += h + 6;
        }

        void Step(int n, string title, string text)
        {
            var num = new Label
            {
                Text = n.ToString(), Left = 18, Top = y, Width = 24, Height = 24,
                TextAlign = ContentAlignment.MiddleCenter, BackColor = Brand.Navy,
                ForeColor = Color.White, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            };
            sheet.Controls.Add(num);
            sheet.Controls.Add(new Label
            {
                Text = title, Left = 50, Top = y + 2, Width = 384, Height = 20,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            });
            int h = HeightOf(text, 384, Font);
            sheet.Controls.Add(new Label { Text = text, Left = 50, Top = y + 22, Width = 384, Height = h });
            y += 22 + h + 12;
        }
    }
}
