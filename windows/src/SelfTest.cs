// Встроенная самопроверка: VoiceType.exe --selftest > результат.txt
// Проверяет то, что не видно глазом: разбор настроек, миграцию старого конфига,
// коды клавиш и сохранение. Запускается и на Windows, и под mono при разработке.
using System;
using System.IO;
using System.Text;

namespace VoiceType
{
    static class SelfTest
    {
        static int passed, failed;
        static StringBuilder log = new StringBuilder();

        static void Check(string name, string expected, string actual)
        {
            if (expected == actual) { passed++; log.AppendLine("  OK   " + name); }
            else
            {
                failed++;
                log.AppendLine("  ПРОВАЛ " + name + "\n         ждали: " + expected + "\n         вышло: " + actual);
            }
        }

        public static int Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vt-selftest");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "config.json");

            log.AppendLine("== Настройки: сохранение и чтение ==");
            var c = new Config
            {
                Path = path, Server = "https://voice.example.com", Token = "токен-проверки",
                Mode = "punct", Lang = "tr", UiLang = "en", TriggerType = "hold", TriggerKey = "RCtrl",
                DoubleTapMs = 400, HoldMinMs = 150, SwallowKey = false,
                AutoPaste = false, RestoreClipboard = true, SpaceBefore = false, EscCancel = false, TranslateTo = "tr", Mic = "Гарнитура \"BT\"",
            };
            c.Save();
            string saved = File.ReadAllText(path);
            bool vok;
            Check("версия 1.45 новее 1.44", "true", Update.Newer("1.45", "1.44", out vok).ToString().ToLowerInvariant());
            Check("версия 1.9 старее 1.10", "false", Update.Newer("1.9", "1.10", out vok).ToString().ToLowerInvariant());
            Check("пустая версия не разобрана", "false", Update.Newer("", "1.44", out vok) || vok ? "true" : "false");
            Check("файл не пустой", "true", (saved.Length > 50).ToString().ToLowerInvariant());
            Check("токен на месте", "true", saved.Contains("токен-проверки").ToString().ToLowerInvariant());

            var back = LoadFrom(path);
            Check("сервер прочитан", c.Server, back.Server);
            Check("режим прочитан", "punct", back.Mode);
            Check("язык прочитан", "tr", back.Lang);
            Check("язык программы прочитан", "en", back.UiLang);
            Check("способ запуска", "hold", back.TriggerType);
            Check("клавиша", "RCtrl", back.TriggerKey);
            Check("окно двойного нажатия", "400", back.DoubleTapMs.ToString());
            Check("минимум удержания", "150", back.HoldMinMs.ToString());
            Check("глушить клавишу", "False", back.SwallowKey.ToString());
            Check("автовставка", "False", back.AutoPaste.ToString());
            Check("возврат буфера", "True", back.RestoreClipboard.ToString());
            Check("пробел перед вставкой сохраняется", "False", back.SpaceBefore.ToString());
            Check("отмена по Esc сохраняется", "False", back.EscCancel.ToString());
            Check("переводчик сохраняется", "tr", back.TranslateTo);
            Check("микрофон сохраняется", "Гарнитура \"BT\"", back.Mic);
            Check("микрофон по умолчанию — основной", "", new Config().Mic);
            Check("микрофон: имя пустое", "-1", Recorder.IndexOf("", new[] { "А", "Б" }).ToString());
            Check("микрофон: найден", "1", Recorder.IndexOf("Б", new[] { "А", "Б" }).ToString());
            Check("микрофон: отключён", "-1", Recorder.IndexOf("В", new[] { "А", "Б" }).ToString());
            Check("переводчик по умолчанию выключен", "", new Config().TranslateTo);
            Check("по умолчанию пробел включён", "True", new Config().SpaceBefore.ToString());
            Check("по умолчанию Esc отменяет", "True", new Config().EscCancel.ToString());

            log.AppendLine("== Старый конфиг от версии на PowerShell ==");
            File.WriteAllText(path,
                "{\"server\":\"https://voice.example.com\",\"token\":\"t\",\"hotkey\":\"Ctrl+Alt+Space\"}");
            var old = LoadFrom(path);
            Check("превращается в сочетание", "combo", old.TriggerType);
            Check("сочетание сохранено", "Ctrl+Alt+Space", old.TriggerKey);
            Check("язык по умолчанию", "ru", old.Lang);

            log.AppendLine("== Конфиг от самой первой версии ==");
            File.WriteAllText(path,
                "{\"server_url\":\"https://voice.example.com\",\"token\":\"t\",\"hotkey\":\"ctrl_r\"}");
            var ancient = LoadFrom(path);
            Check("адрес из server_url", "https://voice.example.com", ancient.Server);
            Check("одна клавиша — это удержание", "hold", ancient.TriggerType);
            Check("клавиша сохранена", "ctrl_r", ancient.TriggerKey);
            Check("ctrl_r понимается", "163",
                string.Join(",", Array.ConvertAll(Keys2.Codes("ctrl_r"), n => n.ToString())));

            log.AppendLine("== Клавиши ==");
            Check("Ctrl — обе стороны", "162,163", string.Join(",", Array.ConvertAll(Keys2.Codes("Ctrl"), n => n.ToString())));
            Check("RCtrl", "163", string.Join(",", Array.ConvertAll(Keys2.Codes("RCtrl"), n => n.ToString())));
            Check("CapsLock", "20", string.Join(",", Array.ConvertAll(Keys2.Codes("CapsLock"), n => n.ToString())));
            Check("F9", "120", string.Join(",", Array.ConvertAll(Keys2.Codes("F9"), n => n.ToString())));
            Check("буква D", "68", string.Join(",", Array.ConvertAll(Keys2.Codes("d"), n => n.ToString())));
            Check("модификатор Ctrl", "17", Keys2.ModCode("Ctrl").ToString());
            uint mod, vk;
            Keys2.ParseCombo("Ctrl+Alt+Space", out mod, out vk);
            Check("сочетание: модификаторы", "3", mod.ToString());
            Check("сочетание: клавиша", "32", vk.ToString());
            try { Keys2.Codes("Абырвалг"); Check("неизвестная клавиша", "ошибка", "тишина"); }
            catch { Check("неизвестная клавиша", "ошибка", "ошибка"); }

            log.AppendLine("== Сочетания клавиш: что видит программа ==");
            // Коды: Ctrl 0xA2/0xA3, Alt 0xA4/0xA5, Shift 0xA0, Space 0x20, D 0x44
            const int LCTRL = 0xA2, RCTRL = 0xA3, LALT = 0xA4, SPACE = 0x20, D = 0x44;

            // одна клавиша, двойное нажатие
            var t = new Trigger("Ctrl", Trigger.DOUBLE, 400, 200);
            Check("Ctrl: первое нажатие молчит", "None",
                Seq(t, 0, S(LCTRL, true, 0), S(LCTRL, false, 60)));
            Check("Ctrl: второе нажатие — старт", "Toggle",
                Seq(t, 0, S(LCTRL, true, 200), S(LCTRL, false, 260)));

            t = new Trigger("Ctrl", Trigger.DOUBLE, 400, 200);
            Check("Ctrl: медленное второе нажатие не считается", "None",
                Seq(t, 0, S(LCTRL, true, 0), S(LCTRL, false, 60),
                          S(LCTRL, true, 900), S(LCTRL, false, 960)));

            // два модификатора вместе, двойное нажатие
            t = new Trigger("Ctrl+Alt", Trigger.DOUBLE, 400, 200);
            Check("Ctrl+Alt: одного Ctrl мало", "None",
                Seq(t, 0, S(LCTRL, true, 0), S(LCTRL, false, 50)));
            Check("Ctrl+Alt: первая пара молчит", "None",
                Seq(t, 0, S(LCTRL, true, 100), S(LALT, true, 120), S(LALT, false, 180), S(LCTRL, false, 200)));
            Check("Ctrl+Alt: вторая пара — старт", "Toggle",
                Seq(t, 0, S(LCTRL, true, 300), S(LALT, true, 320), S(LALT, false, 360), S(LCTRL, false, 380)));

            // сочетание с обычной клавишей, одиночное нажатие
            t = new Trigger("Ctrl+Space", Trigger.TAP, 400, 200);
            Check("Ctrl+Space: срабатывает сразу", "Toggle",
                Seq(t, 0, S(LCTRL, true, 0), S(SPACE, true, 40), S(SPACE, false, 90), S(LCTRL, false, 110)));

            // удержание сочетания
            t = new Trigger("Ctrl+Alt", Trigger.HOLD, 400, 200);
            Check("Ctrl+Alt удержание: старт по второй клавише", "Down",
                Seq(t, 0, S(LCTRL, true, 0), S(LALT, true, 30)));
            Check("Ctrl+Alt удержание: отпустил — отправка", "Up",
                Seq(t, 0, S(LALT, false, 800)));

            t = new Trigger("Ctrl", Trigger.HOLD, 400, 300);
            Check("слишком короткое удержание — отмена", "Cancel",
                Seq(t, 0, S(LCTRL, true, 0), S(LCTRL, false, 100)));

            // правый Ctrl — та же клавиша, что и левый, если выбран просто Ctrl
            t = new Trigger("Ctrl", Trigger.HOLD, 400, 100);
            Check("правый Ctrl тоже подходит", "Down", Seq(t, 0, S(RCTRL, true, 0)));

            // посторонняя клавиша отменяет: Ctrl+D в редакторе не должен включать запись
            t = new Trigger("Ctrl", Trigger.DOUBLE, 400, 200);
            Check("Ctrl+D не считается нажатием Ctrl", "None",
                Seq(t, 0, S(LCTRL, true, 0), S(D, true, 20), S(D, false, 60), S(LCTRL, false, 80),
                          S(LCTRL, true, 200), S(LCTRL, false, 240)));

            log.AppendLine("== Одно сочетание: и нажать, и держать ==");
            var tapHold = new Trigger("Ctrl+Space", Trigger.TAP, 400, 200);
            Check("нажатие: сразу сигнал о начале", "Down",
                Seq(tapHold, 0, S(0xA2, true, 0), S(0x20, true, 20)));
            Check("быстро отпустил — это переключатель", "Toggle",
                Seq(tapHold, 0, S(0x20, false, 120), S(0xA2, false, 140)));
            var tapHold2 = new Trigger("Ctrl+Space", Trigger.TAP, 400, 200);
            Check("подержал — это рация", "Up",
                Seq(tapHold2, 0, S(0xA2, true, 0), S(0x20, true, 20),
                                 S(0x20, false, 900), S(0xA2, false, 920)));

            log.AppendLine("== Пробел не должен пропадать при сочетании Ctrl+Space ==");
            var eat = new Trigger("Ctrl+Space", Trigger.HOLD, 400, 200);
            eat.Feed(0x20, true, 0);      // одинокий пробел — сочетание не собрано
            Check("одинокий пробел не глушится", "False", eat.ShouldSwallow(0x20, true).ToString());
            eat.Feed(0x20, false, 30);
            eat.Feed(0xA2, true, 100);    // Ctrl
            eat.Feed(0x20, true, 120);    // теперь сочетание собрано
            Check("пробел в составе сочетания глушится", "True", eat.ShouldSwallow(0x20, true).ToString());
            eat.Feed(0x20, false, 800);
            eat.Feed(0xA2, false, 820);
            Check("после отпускания снова не глушим", "False", eat.ShouldSwallow(0x20, true).ToString());

            log.AppendLine("== Остановка одиночным нажатием ==");
            // Старт — двойным Ctrl+Alt, остановка — одиночным: это отдельный распознаватель.
            var starter = new Trigger("Ctrl+Alt", Trigger.DOUBLE, 400, 200);
            var stopper = new Trigger("Ctrl+Alt", Trigger.TAP, 400, 200);
            string pairA = "";
            foreach (var ev in new[] { S(0xA2, true, 0), S(0xA4, true, 20), S(0xA4, false, 60), S(0xA2, false, 80),
                                       S(0xA2, true, 200), S(0xA4, true, 220), S(0xA4, false, 260), S(0xA2, false, 280) })
            {
                Fire f = starter.Feed(ev.Vk, ev.Down, ev.At);
                if (f != Fire.None) pairA = f.ToString();
            }
            Check("двойное нажатие запускает", "Toggle", pairA);
            Check("одиночное нажатие даёт сигнал остановки", "Toggle",
                Seq(stopper, 0, S(0xA2, true, 2000), S(0xA4, true, 2020),
                                S(0xA4, false, 2060), S(0xA2, false, 2080)));
            // Удержание того же сочетания — это рация, а не «одиночное нажатие».
            Check("удержание даёт сигнал окончания, а не переключение", "Up",
                Seq(new Trigger("Ctrl+Alt", Trigger.TAP, 400, 200), 0,
                    S(0xA2, true, 0), S(0xA4, true, 20), S(0xA4, false, 1500), S(0xA2, false, 1520)));

            log.AppendLine("== Окно «Выбор клавиши»: сочетания с зажатым модификатором ==");
            // Ровно то, что не получалось задать в настройках.
            var g1 = new Gesture("", "tap");
            g1.Press("Ctrl", 0); g1.Press("Space", 40); g1.Release("Space", 100);
            g1.Press("Space", 200); g1.Release("Space", 260); g1.Release("Ctrl", 300);
            Check("держу Ctrl, дважды Space — клавиши", "Ctrl+Space", g1.Key);
            Check("держу Ctrl, дважды Space — способ", "double", g1.Type);

            var g2 = new Gesture("", "tap");
            g2.Press("Ctrl", 0); g2.Press("Alt", 30); g2.Release("Alt", 90);
            g2.Press("Alt", 200); g2.Release("Alt", 250); g2.Release("Ctrl", 280);
            Check("держу Ctrl, дважды Alt — клавиши", "Ctrl+Alt", g2.Key);
            Check("держу Ctrl, дважды Alt — способ", "double", g2.Type);

            var g3 = new Gesture("", "tap");
            g3.Press("Ctrl", 0); g3.Press("Space", 20); g3.Release("Space", 600); g3.Release("Ctrl", 640);
            Check("зажал Ctrl+Space — клавиши", "Ctrl+Space", g3.Key);
            Check("зажал Ctrl+Space — это удержание", "hold", g3.Type);

            var g4 = new Gesture("", "tap");
            g4.Press("Ctrl", 0); g4.Release("Ctrl", 60); g4.Press("Ctrl", 200); g4.Release("Ctrl", 250);
            Check("дважды Ctrl — клавиши", "Ctrl", g4.Key);
            Check("дважды Ctrl — способ", "double", g4.Type);

            var g5 = new Gesture("", "tap");
            g5.Press("Space", 0); g5.Press("Ctrl", 30); g5.Release("Ctrl", 90); g5.Release("Space", 120);
            Check("модификатор пишется первым, как ни нажми", "Ctrl+Space", g5.Key);

            var g6 = new Gesture("", "tap");
            g6.Press("Ctrl", 0); g6.Press("Alt", 20); g6.Press("Space", 40);
            g6.Release("Space", 90); g6.Release("Alt", 120); g6.Release("Ctrl", 150);
            Check("сочетание из трёх клавиш", "Ctrl+Alt+Space", g6.Key);
            Check("хвост отпускания не портит запись", "tap", g6.Type);

            log.AppendLine("== Те же сочетания в работе ==");
            var w1 = new Trigger("Ctrl+Space", Trigger.DOUBLE, 400, 200);
            Check("держу Ctrl, дважды Space — запись пошла", "Toggle",
                Seq(w1, 0, S(LCTRL, true, 0), S(SPACE, true, 40), S(SPACE, false, 100),
                           S(SPACE, true, 200), S(SPACE, false, 260)));
            var w2 = new Trigger("Ctrl+Alt", Trigger.DOUBLE, 400, 200);
            Check("держу Ctrl, дважды Alt — запись пошла", "Toggle",
                Seq(w2, 0, S(LCTRL, true, 0), S(LALT, true, 30), S(LALT, false, 90),
                           S(LALT, true, 200), S(LALT, false, 250)));
            var w3 = new Trigger("Ctrl+Space", Trigger.HOLD, 400, 200);
            Check("зажал Ctrl+Space — начало", "Down",
                Seq(w3, 0, S(LCTRL, true, 0), S(SPACE, true, 30)));
            Check("отпустил Space — отправка", "Up", Seq(w3, 0, S(SPACE, false, 900)));

            log.AppendLine("== Звуковые сигналы ==");
            byte[] wav = Sound.Wav(520, 700, 170, 0.22);
            Check("это настоящий WAV", "RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Check("длина в заголовке сходится", (wav.Length - 8).ToString(),
                BitConverter.ToInt32(wav, 4).ToString());
            Check("частота 44100", "44100", BitConverter.ToInt32(wav, 24).ToString());
            // Щелчок в наушниках — это скачок от нуля и обратно. Волна должна
            // начинаться и заканчиваться в тишине.
            Check("начинается с тишины", "0", BitConverter.ToInt16(wav, 44).ToString());
            int last = Math.Abs(BitConverter.ToInt16(wav, wav.Length - 2));
            Check("заканчивается тишиной", "true", (last < 400).ToString().ToLowerInvariant());
            int peak = 0;
            for (int i = 44; i + 1 < wav.Length; i += 2)
                peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(wav, i)));
            Check("громкость не в потолок", "true",
                (peak > 3000 && peak < 9000).ToString().ToLowerInvariant());

            log.AppendLine("== Два способа на ОДНИХ клавишах: Ctrl+Space ==");
            // Способ А — держать Ctrl+Space. Способ Б — держать Ctrl и дважды нажать Space.
            // Раньше короткое нажатие Ctrl+Space способ А считал случайным касанием
            // и отменял запись, начатую способом Б.
            Check("держу Ctrl, дважды Space — запись пошла", "старт",
                Rig(Tap(0xA2, 0, 2000),              // Ctrl зажат всё время
                    Tap(0x20, 100, 160), Tap(0x20, 260, 320)));

            Check("дважды Space — старт, одиночное Ctrl+Space — стоп", "старт стоп",
                Rig(Tap(0xA2, 0, 5000),
                    Tap(0x20, 100, 160), Tap(0x20, 260, 320),
                    Tap(0x20, 2000, 2060)));

            Check("дважды Space — старт, дважды Space — стоп", "старт стоп",
                Rig(Tap(0xA2, 0, 5000),
                    Tap(0x20, 100, 160), Tap(0x20, 260, 320),
                    Tap(0x20, 2000, 2060), Tap(0x20, 2160, 2220)));

            Check("зажал Ctrl+Space — запись всё время удержания", "старт стоп",
                Rig(Tap(0xA2, 0, 3100), Tap(0x20, 40, 3000)));

            Check("чиркнул Ctrl+Space вхолостую — ничего не началось", "",
                Rig(Tap(0xA2, 0, 200), Tap(0x20, 40, 90)));

            log.AppendLine("== Язык интерфейса ==");
            L.Cur = "en";
            Check("английский перевод", "Save", L.T("Сохранить"));
            Check("турецкий не подставляется", "Settings", L.T("Настройки"));
            L.Cur = "tr";
            Check("турецкий перевод", "Kaydet", L.T("Сохранить"));
            // Непереведённая строка должна остаться русской, а не пропасть.
            Check("без перевода — русский текст", "Абырвалг", L.T("Абырвалг"));
            L.Cur = "ru";
            Check("по-русски ничего не меняется", "Сохранить", L.T("Сохранить"));

            log.AppendLine("== Подпись способа запуска ==");
            Check("двойное", "двойное нажатие Ctrl", Config.Label("double", "Ctrl"));
            Check("удержание", "удержание RCtrl", Config.Label("hold", "RCtrl"));
            Check("одиночное", "нажатие Ctrl+Alt+Space", Config.Label("tap", "Ctrl+Alt+Space"));
            Check("два способа вместе", "удержание Ctrl+Space или двойное нажатие Ctrl+Space",
                new Config().TriggerLabel);
            Check("второй способ выключен", "удержание Ctrl+Space",
                new Config { Trigger2On = false }.TriggerLabel);

            log.AppendLine("== Два способа работают одновременно ==");
            var hold = new Trigger("Ctrl+Space", Trigger.HOLD, 400, 200);
            var toggle = new Trigger("Ctrl+Alt", Trigger.DOUBLE, 400, 200);
            Check("удержание Ctrl+Space срабатывает", "Down",
                Seq(hold, 0, S(0xA2, true, 0), S(0x20, true, 30)));
            Check("а второй способ на это не реагирует", "None",
                Seq(toggle, 0, S(0xA2, true, 0), S(0x20, true, 30), S(0x20, false, 400), S(0xA2, false, 420)));
            Check("двойной Ctrl+Alt срабатывает", "Toggle",
                Seq(toggle, 0, S(0xA2, true, 600), S(0xA4, true, 620), S(0xA4, false, 660), S(0xA2, false, 680),
                              S(0xA2, true, 800), S(0xA4, true, 820), S(0xA4, false, 860), S(0xA2, false, 880)));
            // Тот же набор нажатий не должен трогать удержание Ctrl+Space: пробела там нет.
            var hold2 = new Trigger("Ctrl+Space", Trigger.HOLD, 400, 200);
            Check("а удержание на это не реагирует", "None",
                Seq(hold2, 0, S(0xA2, true, 600), S(0xA4, true, 620), S(0xA4, false, 660), S(0xA2, false, 680),
                              S(0xA2, true, 800), S(0xA4, true, 820), S(0xA4, false, 860), S(0xA2, false, 880)));

            try { Directory.Delete(dir, true); } catch { }
            log.AppendLine();
            log.AppendLine("== Запись через waveIn: заголовок WAV ==");
            {
                byte[] wavBytes = Recorder.Wav(new byte[32000 * 3]);   // ровно 3 секунды
                // Папку самопроверки к этому месту уже могли удалить соседние проверки.
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, "rec.wav");
                File.WriteAllBytes(tmp, wavBytes);
                Check("размер файла", (44 + 32000 * 3).ToString(), new FileInfo(tmp).Length.ToString());
                Check("RIFF/WAVE", "RIFFWAVE", System.Text.Encoding.ASCII.GetString(wavBytes, 0, 4) + System.Text.Encoding.ASCII.GetString(wavBytes, 8, 4));
                Check("частота 16000", "16000", BitConverter.ToInt32(wavBytes, 24).ToString());
                Check("байт в секунду 32000", "32000", BitConverter.ToInt32(wavBytes, 28).ToString());
                Check("16 бит", "16", BitConverter.ToInt16(wavBytes, 34).ToString());
                Check("моно", "1", BitConverter.ToInt16(wavBytes, 22).ToString());
                Check("длина по заголовку", "3.0", TrayApp.SecondsOf(tmp).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }

            log.AppendLine("== Микрофон: уровень и пересчёт частоты ==");
            {
                // Тишина, полный размах и половина: -100, около 0 и около -6 дБ.
                Check("тишина", "-100", Recorder.LevelDb(new byte[3200]).ToString("0"));
                var loud = new byte[3200]; var half = new byte[3200];
                for (int i = 0; i < 1600; i++)
                {
                    short a = (short)(i % 2 == 0 ? 32767 : -32767), b = (short)(i % 2 == 0 ? 16384 : -16384);
                    loud[i * 2] = (byte)(a & 0xFF); loud[i * 2 + 1] = (byte)((a >> 8) & 0xFF);
                    half[i * 2] = (byte)(b & 0xFF); half[i * 2 + 1] = (byte)((b >> 8) & 0xFF);
                }
                Check("полный размах", "0", Recorder.LevelDb(loud).ToString("0"));
                Check("половина размаха", "-6", Recorder.LevelDb(half).ToString("0"));

                // Гарнитура отдала 48 кГц: после пересчёта длина втрое меньше, тон тот же.
                int from = 48000, n = from / 10;                   // 0,1 с синуса 440 Гц
                var src = new byte[n * 2];
                for (int i = 0; i < n; i++)
                {
                    short v = (short)(Math.Sin(2 * Math.PI * 440 * i / from) * 20000);
                    src[i * 2] = (byte)(v & 0xFF); src[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }
                byte[] dst = Recorder.Resample(src, from, 16000);
                Check("48 кГц → 16 кГц: длина", (1600 * 2).ToString(), dst.Length.ToString());
                int zero = 0;
                for (int i = 2; i < dst.Length; i += 2)
                {
                    short a = BitConverter.ToInt16(dst, i - 2), b = BitConverter.ToInt16(dst, i);
                    if ((a < 0) != (b < 0)) zero++;
                }
                // 440 Гц за 0,1 с — 44 периода, 88 переходов через ноль (±2).
                Check("тон сохранён (переходы через ноль)", "True", (zero >= 86 && zero <= 90).ToString());
                Check("8 кГц → 16 кГц: длина удваивается", "3200", Recorder.Resample(new byte[1600], 8000, 16000).Length.ToString());
                Check("16 кГц не трогаем", "True", object.ReferenceEquals(src, Recorder.Resample(src, 16000, 16000)).ToString());
            }

            log.AppendLine("== Очередь неотправленных записей ==");
            {
                string qdir = Path.Combine(dir, "outbox-test");
                if (Directory.Exists(qdir)) Directory.Delete(qdir, true);
                long clock = 1000;
                var box = new Outbox(qdir, () => clock);
                Func<string, string> mk = name => { string f = Path.Combine(dir, name); File.WriteAllBytes(f, new byte[] { 1, 2, 3 }); return f; };
                string a = mk("a.wav"); box.Add(a, "Telegram"); clock += 10;
                box.Add(mk("b.wav"), "Яндекс Браузер/почта"); clock += 10;
                box.Add(mk("c.wav"), "Outlook");
                Check("исходный файл перенесён, не скопирован", "False", File.Exists(a).ToString());
                Check("три записи в очереди", "3", box.Count.ToString());
                Check("старые первыми", "Telegram", box.Items()[0].Context);
                Check("кириллица в контексте не ломает имя", "3", box.Items().Count.ToString());
                box.Remove(box.Items()[0]);
                Check("после удаления — две", "2", box.Count.ToString());
                // 30.11.2026: очередь 20, длинные (от минуты) не вытесняются, живут 7 дней.
                Func<string, double, string> mkSec = (name, sec) =>
                {
                    string f = Path.Combine(dir, name);
                    File.WriteAllBytes(f, Recorder.Wav(new byte[(int)(sec * 32000)]));
                    return f;
                };
                box.Add(mkSec("long.wav", 70), "Long"); clock += 10;
                for (int i = 0; i < 25; i++) { box.Add(mk("s" + i + ".wav"), "S" + i); clock += 10; }
                Check("в очереди не больше двадцати", "20", box.Count.ToString());
                Check("длинная запись не вытеснена коротками", "True", box.Items().Exists(x => x.Context == "Long").ToString());
                Check("длина записи читается по файлу", "70", box.Items().Find(x => x.Context == "Long").Seconds.ToString("0"));
                clock += 24L * 60 * 60 * 1000 + 1;
                Check("через сутки записи ещё на месте", "20", box.Count.ToString());
                clock += Outbox.MaxAgeMs;
                Check("записи старше 7 дней выброшены", "0", box.Count.ToString());
                File.WriteAllText(Path.Combine(qdir, "без-метки.wav"), "x");
                Check("чужой файл не считается записью", "0", box.Count.ToString());

                // Длинная распознанная запись — копия в «kept» на 7 дней.
                string kw = mkSec("k.wav", 61);
                box.Keep(kw, "Telegram");
                Check("копия длинной записи сохранена, исходник на месте", "1 True", box.Kept().Count + " " + File.Exists(kw));
                box.Keep(kw, "Telegram", true);
                Check("перенос в kept убирает исходник", "2 False", box.Kept().Count + " " + File.Exists(kw));

                // Сбой посреди записи: сырой звук на диске становится записью в очереди.
                string spill = box.NewSpill(48000);
                File.WriteAllBytes(spill, new byte[48000 * 2 * 3]);          // 3 с на 48 кГц
                File.WriteAllBytes(box.NewSpill(16000), new byte[100]);       // огрызок
                Check("свежий файл записи не трогаем (его пишет другая копия)", "0", box.RecoverSpills().ToString());
                Check("оборванная запись найдена", "1", box.RecoverSpills(null, 0).ToString());
                var rec2 = box.Items();
                Check("в очереди как WAV 16 кГц на 3 с", "1 3", rec2.Count + " " + rec2[0].Seconds.ToString("0"));
                Check("файлы записи убраны, огрызок тоже", "0", Directory.GetFiles(box.SpillDir).Length.ToString());

                // Журнал текстов и проверка «мало текста».
                box.Journal("первый текст", 196, "browser");
                box.Journal("второй", 12, "Telegram", "из очереди");
                string j = File.ReadAllText(box.JournalPath);
                Check("журнал текстов: оба текста по порядку", "True", (j.IndexOf("первый текст") >= 0 && j.IndexOf("второй") > j.IndexOf("первый текст")).ToString());
                Check("журнал: длина и пометка", "True", (j.Contains("| 196 с | browser") && j.Contains("| из очереди")).ToString());
                Check("139 с и 131 знак — мало", "True", Outbox.TooShort(new string('x', 131), 138.7).ToString());
                Check("196 с и 2211 знаков — нормально", "False", Outbox.TooShort(new string('x', 2211), 196).ToString());
                Check("короткая запись не проверяется", "False", Outbox.TooShort("да", 5).ToString());
                Directory.Delete(qdir, true);
                foreach (string extra in new[] { box.KeptDir, box.SpillDir }) if (Directory.Exists(extra)) Directory.Delete(extra, true);
                foreach (string extra in new[] { box.JournalPath }) if (File.Exists(extra)) File.Delete(extra);
            }

            log.AppendLine("== Офлайн: чтение WAV в отсчёты ==");
            {
                Directory.CreateDirectory(dir);
                var samples = new byte[32000 * 2];   // 2 секунды
                for (int i = 0; i < 32000; i++) { short v = (short)(i % 2 == 0 ? 16384 : -16384); samples[i * 2] = (byte)(v & 0xFF); samples[i * 2 + 1] = (byte)((v >> 8) & 0xFF); }
                string w = Path.Combine(dir, "pcm.wav"); File.WriteAllBytes(w, Recorder.Wav(samples));
                float[] pcm = Offline.ReadPcm(w);
                Check("число отсчётов", "32000", pcm.Length.ToString());
                Check("амплитуда ±0.5", "True", (Math.Abs(pcm[0] - 0.5f) < 0.001f && Math.Abs(pcm[1] + 0.5f) < 0.001f).ToString());
                Check("модель по умолчанию — small", "ggml-small-q5_1.bin", Offline.ModelName);
                var c2 = new Config { Path = path, Engine = "auto" }; c2.Save();
                Check("режим распознавания сохраняется", "auto", LoadFrom(path).Engine);
                Check("по умолчанию — онлайн", "online", new Config().Engine);
            }

            log.AppendLine("== Название устройства без имени компьютера ==");
            {
                string lbl = LoginForm.DeviceLabel();
                Check("имя компьютера не уходит", "False", lbl.ToUpperInvariant().Contains(Environment.MachineName.ToUpperInvariant()).ToString());
                Check("вид: «Компьютер XXXX» или «Ноутбук XXXX»", "True",
                      System.Text.RegularExpressions.Regex.IsMatch(lbl, "^(Компьютер|Ноутбук|Computer|Laptop|Bilgisayar|Dizüstü) [0-9A-F]{4}$").ToString());
                Check("устойчиво между вызовами", lbl, LoginForm.DeviceLabel());
            }

            log.AppendLine("== Клавиши глушатся парами (залипший Ctrl) ==");
            {
                const int kCtrl = 0xA2, kSpace = 0x20;
                var g = new KeyGate();
                // Ctrl вниз — распознаватель ещё не хочет глушить: пропускаем.
                Check("Ctrl вниз проходит", "False", g.Swallow(kCtrl, true, false).ToString());
                // Space вниз — сочетание собрано, глушим.
                Check("Space вниз съеден", "True", g.Swallow(kSpace, true, true).ToString());
                // Отпустили Ctrl РАНЬШЕ Space: распознаватель хотел бы съесть, но вниз мы его пропустили.
                Check("Ctrl вверх проходит, хотя сочетание ещё собрано", "False", g.Swallow(kCtrl, false, true).ToString());
                Check("Space вверх съеден", "True", g.Swallow(kSpace, false, false).ToString());
                Check("ничего не зависло", "0", g.Pending.ToString());
                // Обратный порядок: Space вверх, потом Ctrl.
                g.Swallow(kCtrl, true, false); g.Swallow(kSpace, true, true);
                Check("Space вверх съеден (обратный порядок)", "True", g.Swallow(kSpace, false, true).ToString());
                Check("Ctrl вверх проходит (обратный порядок)", "False", g.Swallow(kCtrl, false, false).ToString());
                // Автоповтор зажатого Space не просачивается.
                g.Swallow(kSpace, true, true);
                Check("автоповтор съеденной клавиши съеден", "True", g.Swallow(kSpace, true, false).ToString());
                g.Swallow(kSpace, false, false);
            }

            log.AppendLine("== Отмена мышью по полоске записи ==");
            {
                var r = new Router();
                // Запись начата удержанием, человек щёлкнул мышью по полоске.
                Check("удержание начало запись", "Arm", r.Feed("A", "DOWN", Router.Idle, 1000).ToString());
                r.Started("A", 1200);
                r.Dropped(1500);
                // Отпускание тех же клавиш уже ничего не останавливает.
                Check("отпускание после отмены мышью", "None", r.Feed("A", "UP", Router.Idle, 1600).ToString());
                // И не начинает новую запись сразу же.
                Check("сразу после отмены новая не начинается", "None",
                      r.Feed("A", "TOGGLE", Router.Idle, 1700).ToString());
                Check("через секунду можно снова", "Start",
                      r.Feed("A", "TOGGLE", Router.Idle, 1500 + Router.RestartGuardMs + 50).ToString());
            }
            log.AppendLine("  (сигнал отмены) длина " +
                Sound.Wav(480, 300, 160, 0.18).Length + " байт");
            Check("сигнал отмены собирается", "True",
                  (Sound.Wav(480, 300, 160, 0.18).Length > 1000).ToString());
            Check("сигнал вставки собирается и короче сигнала записи", "True",
                  (Sound.Wav(1050, 1250, 70, 0.16).Length > 1000 &&
                   Sound.Wav(1050, 1250, 70, 0.16).Length < Sound.Wav(520, 700, 170, 0.22).Length).ToString());

            log.AppendLine("== Пробел перед вставленным текстом ==");
            // Слева буква — текст прилип бы, нужен пробел.
            Check("после слова", " ", Spacing.Lead('о', "Привет", true));
            Check("после точки", " ", Spacing.Lead('.', "Привет", true));
            Check("после запятой", " ", Spacing.Lead(',', "если успеем", true));
            Check("после пробела", "", Spacing.Lead(' ', "Привет", true));
            Check("после переноса строки", "", Spacing.Lead('\n', "Привет", true));
            Check("пустое поле", "", Spacing.Lead(Spacing.Start, "Привет", true));
            Check("не знаем, что слева", " ", Spacing.Lead(Spacing.Unknown, "Привет", true));
            Check("после открывающей скобки", "", Spacing.Lead('(', "если успеем", true));
            Check("после дефиса", "", Spacing.Lead('-', "то", true));
            // Знак препинания в начале диктовки пробелом не отделяют.
            Check("текст начинается с запятой", "", Spacing.Lead('о', ", если успеем", true));
            Check("текст начинается с точки", "", Spacing.Lead('о', ".", true));
            Check("текст начинается с пробела", "", Spacing.Lead('о', " Привет", true));
            Check("настройка выключена", "", Spacing.Lead('о', "Привет", false));
            Check("пустой текст", "", Spacing.Lead('о', "", true));
            Check("пробел после текста", " ", Spacing.Trail("Привет"));
            Check("после переноса строки хвостового пробела нет", "", Spacing.Trail("Привет\n"));
            Check("после пробела второй не нужен", "", Spacing.Trail("Привет "));
            Check("пустой текст без хвоста", "", Spacing.Trail(""));

            log.AppendLine("Итог: " + passed + " успешно, " + failed + " провалено");
            Console.WriteLine(log.ToString());
            return failed > 0 ? 1 : 0;
        }


        /// <summary>Нажатие клавиши: код, когда нажали, когда отпустили.</summary>
        class Press { public int Vk, Down, Up; }

        static Press Tap(int vk, int down, int up) { return new Press { Vk = vk, Down = down, Up = up }; }

        /// <summary>
        /// Прогон всей связки как в жизни: два способа на одних клавишах плюс
        /// распознаватель одиночного нажатия, всё через Router. Возвращает,
        /// что случилось с записью: «старт», «стоп», «отмена».
        /// </summary>
        static string Rig(params Press[] presses)
        {
            var machines = new[]
            {
                new Trigger("Ctrl+Space", Trigger.HOLD, 400, 200),    // A — держать
                new Trigger("Ctrl+Space", Trigger.DOUBLE, 400, 200),  // B — дважды
                new Trigger("Ctrl+Space", Trigger.TAP, 400, 200),     // S — закончить одиночным
            };
            var tags = new[] { "A", "B", "S" };
            var router = new Router();
            var events = new System.Collections.Generic.List<Press>();
            foreach (var p in presses) events.Add(p);

            var moments = new System.Collections.Generic.List<int[]>();   // время, код, нажали?
            foreach (var p in events)
            {
                moments.Add(new[] { p.Down, p.Vk, 1 });
                moments.Add(new[] { p.Up, p.Vk, 0 });
            }
            moments.Sort(delegate(int[] a, int[] b) { return a[0].CompareTo(b[0]); });

            int state = Router.Idle, startedAt = 0, pendingAt = -1;
            var said = new StringBuilder();
            int last = moments.Count > 0 ? moments[moments.Count - 1][0] : 0;
            int at = 0, next = 0;
            while (at <= last + 400)
            {
                // отложенный старт удержания
                if (pendingAt >= 0 && at >= pendingAt)
                {
                    pendingAt = -1;
                    if (state == Router.Idle)
                    {
                        router.Started(router.PendingTag, at);
                        state = Router.Rec; startedAt = at;
                        if (said.Length > 0) said.Append(' ');
                        said.Append("старт");
                    }
                }
                while (next < moments.Count && moments[next][0] == at)
                {
                    int[] m = moments[next++];
                    for (int i = 0; i < machines.Length; i++)
                    {
                        Fire f = machines[i].Feed(m[1], m[2] == 1, at);
                        if (f == Fire.None) continue;
                        Act a = router.Feed(tags[i], f.ToString().ToUpperInvariant(), state, at);
                        if (a == Act.Arm) pendingAt = at + 200;
                        else if (a == Act.Disarm) pendingAt = -1;
                        else if (a == Act.Start)
                        {
                            pendingAt = -1; state = Router.Rec; startedAt = at;
                            if (said.Length > 0) said.Append(' ');
                            said.Append("старт");
                        }
                        else if (a == Act.Stop)
                        {
                            pendingAt = -1; state = Router.Idle;
                            if (said.Length > 0) said.Append(' ');
                            said.Append("стоп");
                        }
                        else if (a == Act.Cancel)
                        {
                            state = Router.Idle;
                            if (said.Length > 0) said.Append(' ');
                            said.Append("отмена");
                        }
                    }
                }
                at++;
            }
            return said.ToString();
        }

        /// <summary>Одно событие клавиатуры для проверки.</summary>
        class Ev { public int Vk; public bool Down; public int At; }

        static Ev S(int vk, bool down, int at) { return new Ev { Vk = vk, Down = down, At = at }; }

        /// <summary>Прогнать последовательность нажатий и вернуть последнее срабатывание.</summary>
        static string Seq(Trigger t, int unused, params Ev[] events)
        {
            Fire last = Fire.None;
            foreach (var e in events)
            {
                Fire f = t.Feed(e.Vk, e.Down, e.At);
                if (f != Fire.None) last = f;
            }
            return last.ToString();
        }

        /// <summary>Config.Load() читает путь сам, для проверки нужен произвольный файл.</summary>
        static Config LoadFrom(string path) { return Config.LoadPath(path); }
    }
}
