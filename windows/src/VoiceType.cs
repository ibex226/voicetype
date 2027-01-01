// VoiceType для Windows — диктовка голосом в активное поле ввода.
// Один исполняемый файл, живёт в трее. PowerShell и сторонние библиотеки не нужны:
// всё на .NET Framework, который есть в любой Windows 10/11.
//
// Сборка (на Linux, через mono):
//   mcs -target:winexe -out:VoiceType.exe src/VoiceType.cs \
//       -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Net.Http.dll -r:System.Web.Extensions.dll

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VoiceType
{
    // ---------------------------------------------------------------- фирменные цвета
    static class Brand
    {
        public static readonly Color Navy = Color.FromArgb(0x1F, 0x36, 0x5C);
        public static readonly Color NavyDark = Color.FromArgb(0x16, 0x29, 0x4A);
        public static readonly Color Orange = Color.FromArgb(0xEE, 0x9A, 0x00);
        public static readonly Color OrangeDark = Color.FromArgb(0xD1, 0x88, 0x00);
        public static readonly Color Rec = Color.FromArgb(0xE5, 0x39, 0x35);
        public static readonly Color RecDark = Color.FromArgb(0xB7, 0x1C, 0x1C);
        public static readonly Color Ink = Color.FromArgb(0x16, 0x22, 0x3A);
        public static readonly Color Muted = Color.FromArgb(0x6B, 0x78, 0x90);
        public static readonly Color Line = Color.FromArgb(0xDD, 0xE4, 0xEF);
        public static readonly Color Bg = Color.White;
    }

    // ---------------------------------------------------------------- настройки
    class Config
    {
        public string Server = "http://127.0.0.1:8787";
        public string Token = "";
        public string Mode = "clean";          // clean | punct | raw
        public string Lang = "ru";             // ru | tr | en | auto
        /// <summary>Переводчик: пусто — выключен, иначе код языка, на который переводить.</summary>
        public string TranslateTo = "";
        /// <summary>Имя микрофона из списка Windows; пусто — тот, что выбран в Windows основным.</summary>
        public string Mic = "";
        /// <summary>Где распознавать: online | offline | auto (офлайн, когда сети нет).</summary>
        public string Engine = "online";
        public string UiLang = "ru";           // язык самой программы: ru | en | tr
        // Два независимых способа включить запись — как в Wispr Flow.
        public string TriggerType = "hold";     // tap | double | hold
        public string TriggerKey = "Ctrl+Space";
        public string Trigger2Type = "double";
        // Оба способа намеренно на одних клавишах: держать Ctrl+Space — рация,
        // держать Ctrl и дважды нажать Space — запись без удержания.
        public string Trigger2Key = "Ctrl+Space";
        public bool Trigger2On = true;
        /// <summary>Идущую запись можно закончить одиночным нажатием того же сочетания.</summary>
        public bool StopBySingle = true;
        public int DoubleTapMs = 350;
        public int HoldMinMs = 200;
        public bool SwallowKey = true;
        public bool Sounds = true;
        public bool AutoPaste = true;
        public bool RestoreClipboard = false;
        /// <summary>Отделять вставленный текст пробелом от того, что уже написано.</summary>
        public bool SpaceBefore = true;
        /// <summary>Отменять начатую запись клавишей Esc.</summary>
        public bool EscCancel = true;
        public bool StartWithWindows = false;

        public string Path;

        static string Str(Dictionary<string, object> d, string key, string def)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : def;
        }
        static int Int(Dictionary<string, object> d, string key, int def)
        {
            object v; int n;
            if (d != null && d.TryGetValue(key, out v) && v != null && int.TryParse(v.ToString(), out n)) return n;
            return def;
        }
        static bool Bool(Dictionary<string, object> d, string key, bool def)
        {
            object v; bool b;
            if (d != null && d.TryGetValue(key, out v) && v != null && bool.TryParse(v.ToString(), out b)) return b;
            return def;
        }

        /// <summary>Рядом с программой, иначе в профиле пользователя.</summary>
        public static string FindPath()
        {
            string local = System.IO.Path.Combine(AppDir(), "config.json");
            if (File.Exists(local)) return local;
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoiceType");
            Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, "config.json");
        }

        public static string AppDir()
        {
            return System.IO.Path.GetDirectoryName(Application.ExecutablePath);
        }

        public static Config Load() { return LoadPath(FindPath()); }

        public static Config LoadPath(string path)
        {
            var c = new Config();
            c.Path = path;
            if (!File.Exists(c.Path)) return c;
            try
            {
                var root = (Dictionary<string, object>)new JavaScriptSerializer()
                    .DeserializeObject(File.ReadAllText(c.Path, Encoding.UTF8));
                c.Server = Str(root, "server", c.Server);
                c.Token = Str(root, "token", c.Token);
                c.Mode = Str(root, "mode", c.Mode);
                c.Lang = Str(root, "lang", c.Lang);
                c.TranslateTo = Str(root, "translateTo", c.TranslateTo);
                c.Mic = Str(root, "mic", c.Mic);
                c.Engine = Str(root, "engine", c.Engine);
                c.UiLang = Str(root, "ui_lang", c.UiLang);
                c.Sounds = Bool(root, "sounds", c.Sounds);
                c.AutoPaste = Bool(root, "autoPaste", c.AutoPaste);
            c.SpaceBefore = Bool(root, "spaceBefore", c.SpaceBefore);
            c.EscCancel = Bool(root, "escCancel", c.EscCancel);
                c.RestoreClipboard = Bool(root, "restoreClipboard", c.RestoreClipboard);

                object t;
                if (root.TryGetValue("trigger", out t) && t is Dictionary<string, object>)
                {
                    var tr = (Dictionary<string, object>)t;
                    c.TriggerType = Str(tr, "type", c.TriggerType);
                    c.TriggerKey = Str(tr, "key", c.TriggerKey);
                    c.DoubleTapMs = Int(tr, "doubleTapMs", c.DoubleTapMs);
                    c.HoldMinMs = Int(tr, "holdMinMs", c.HoldMinMs);
                    c.SwallowKey = Bool(tr, "swallowKey", c.SwallowKey);
                }
                object t2;
                if (root.TryGetValue("trigger2", out t2) && t2 is Dictionary<string, object>)
                {
                    var tr = (Dictionary<string, object>)t2;
                    c.Trigger2Type = Str(tr, "type", c.Trigger2Type);
                    c.Trigger2Key = Str(tr, "key", c.Trigger2Key);
                    c.Trigger2On = Bool(tr, "on", c.Trigger2On);
                    c.StopBySingle = Bool(tr, "stopBySingle", c.StopBySingle);
                }
                else
                {
                    // Конфиг от старой версии на PowerShell: там был только hotkey.
                    string hk = Str(root, "hotkey", "");
                    if (hk.Length > 0)
                    {
                        c.TriggerKey = hk;
                        // «ctrl_r» без плюса — это одна клавиша: раньше её удерживали.
                        c.TriggerType = hk.Contains("+") ? "combo" : "hold";
                    }
                    // Старое имя поля для адреса сервера.
                    string legacy = Str(root, "server_url", "");
                    if (legacy.Length > 0) c.Server = legacy;
                }
            }
            catch { /* битый файл — работаем на значениях по умолчанию */ }
            c.StartWithWindows = Autostart.Enabled;
            return c;
        }

        static string Esc(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"server\": \"" + Esc(Server) + "\",");
            sb.AppendLine("  \"token\": \"" + Esc(Token) + "\",");
            sb.AppendLine("  \"mode\": \"" + Esc(Mode) + "\",");
            sb.AppendLine("  \"lang\": \"" + Esc(Lang) + "\",");
            sb.AppendLine("  \"translateTo\": \"" + Esc(TranslateTo) + "\",");
            sb.AppendLine("  \"mic\": \"" + Esc(Mic) + "\",");
            sb.AppendLine("  \"engine\": \"" + Esc(Engine) + "\",");
            sb.AppendLine("  \"ui_lang\": \"" + Esc(UiLang) + "\",");
            sb.AppendLine("  \"trigger\": {");
            sb.AppendLine("    \"type\": \"" + Esc(TriggerType) + "\",");
            sb.AppendLine("    \"key\": \"" + Esc(TriggerKey) + "\",");
            sb.AppendLine("    \"doubleTapMs\": " + DoubleTapMs + ",");
            sb.AppendLine("    \"holdMinMs\": " + HoldMinMs + ",");
            sb.AppendLine("    \"swallowKey\": " + (SwallowKey ? "true" : "false"));
            sb.AppendLine("  },");
            sb.AppendLine("  \"trigger2\": {");
            sb.AppendLine("    \"type\": \"" + Esc(Trigger2Type) + "\",");
            sb.AppendLine("    \"key\": \"" + Esc(Trigger2Key) + "\",");
            sb.AppendLine("    \"on\": " + (Trigger2On ? "true" : "false") + ",");
            sb.AppendLine("    \"stopBySingle\": " + (StopBySingle ? "true" : "false"));
            sb.AppendLine("  },");
            sb.AppendLine("  \"sounds\": " + (Sounds ? "true" : "false") + ",");
            sb.AppendLine("  \"autoPaste\": " + (AutoPaste ? "true" : "false") + ",");
            sb.AppendLine("  \"spaceBefore\": " + (SpaceBefore ? "true" : "false") + ",");
            sb.AppendLine("  \"escCancel\": " + (EscCancel ? "true" : "false") + ",");
            sb.AppendLine("  \"restoreClipboard\": " + (RestoreClipboard ? "true" : "false"));
            sb.AppendLine("}");
            File.WriteAllText(Path, sb.ToString(), new UTF8Encoding(false));
            Autostart.Enabled = StartWithWindows;
        }

        public static string Label(string type, string key)
        {
            if (type == "double") return L.T("двойное нажатие ") + key;
            if (type == "hold") return L.T("удержание ") + key;
            return L.T("нажатие ") + key;
        }

        public string TriggerLabel
        {
            get
            {
                string one = Label(TriggerType, TriggerKey);
                return Trigger2On ? one + L.T(" или ") + Label(Trigger2Type, Trigger2Key) : one;
            }
        }
    }

    /// <summary>Автозапуск — обычная запись в реестре, без ярлыков и планировщика.</summary>
    static class Autostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "VoiceType";

        public static bool Enabled
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Key))
                        return k != null && k.GetValue(Name) != null;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Key, true))
                    {
                        if (k == null) return;
                        if (value) k.SetValue(Name, "\"" + Application.ExecutablePath + "\" --autostart");
                        else if (k.GetValue(Name) != null) k.DeleteValue(Name);
                    }
                }
                catch { }
            }
        }
    }

    // ---------------------------------------------------------------- WinAPI
    static class Win
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern int mciSendStringW(string cmd, StringBuilder ret, int len, IntPtr h);

        public static string Mci(string cmd)
        {
            var sb = new StringBuilder(512);
            int r = mciSendStringW(cmd, sb, 511, IntPtr.Zero);
            return r == 0 ? sb.ToString() : "MCI_ERR_" + r;
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        const uint KEYUP = 0x0002, EXTENDED = 0x0001;

        static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        /// <summary>Правые Ctrl/Alt и обе Windows — «расширенные» клавиши, без этого флага
        /// система принимает их за левые и модификатор остаётся зажатым.</summary>
        static bool Ext(int vk) { return vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C; }

        static void Key(int vk, bool down)
        {
            uint f = (Ext(vk) ? EXTENDED : 0u) | (down ? 0u : KEYUP);
            keybd_event((byte)vk, 0, f, IntPtr.Zero);
        }

        static readonly int[] Mods = { 0x5B, 0x5C, 0xA4, 0xA5, 0xA0, 0xA1, 0xA2, 0xA3 };
        static readonly int[] ModsAny = { 0x12, 0x10, 0x11 };

        /// <summary>Какие модификаторы человек держит прямо сейчас — строкой, для журнала.</summary>
        public static string HeldModifiers()
        {
            var sb = new StringBuilder();
            foreach (int vk in Mods)
                if (IsDown(vk)) { if (sb.Length > 0) sb.Append('+'); sb.Append(Keys2.NameOfCode(vk)); }
            if (sb.Length == 0)
                foreach (int vk in ModsAny)
                    if (IsDown(vk)) { if (sb.Length > 0) sb.Append('+'); sb.Append(Keys2.NameOfCode(vk)); }
            return sb.ToString();
        }

        /// <summary>
        /// Подождать, пока человек сам отпустит клавиши. Это надёжнее, чем отпускать их
        /// за него: в систему не уходит ни одного придуманного нажатия, а значит нечему
        /// и сработать не так.
        /// </summary>
        public static bool WaitModifiersReleased(int ms)
        {
            int until = Environment.TickCount + ms;
            while (Environment.TickCount < until)
            {
                if (HeldModifiers().Length == 0) return true;
                System.Threading.Thread.Sleep(25);
            }
            return HeldModifiers().Length == 0;
        }

        /// <summary>
        /// Отпустить модификаторы за человека — только если он держит их слишком долго.
        /// Windows и Alt отпускаем «под прикрытием» короткого Ctrl: для системы одиночное
        /// нажатие-отпускание Win — это «Пуск», а Alt — меню окна. И то и другое уводит
        /// активное окно из-под текста; именно так окно и «сворачивалось».
        /// </summary>
        public static string ReleaseModifiers()
        {
            var freed = new StringBuilder();
            bool lone = IsDown(0x5B) || IsDown(0x5C) || IsDown(0xA4) || IsDown(0xA5) || IsDown(0x12);
            if (lone) { Key(0xA2, true); Key(0xA2, false); }
            foreach (int vk in Mods)
                if (IsDown(vk))
                {
                    Key(vk, false);
                    if (freed.Length > 0) freed.Append('+');
                    freed.Append(Keys2.NameOfCode(vk));
                }
            foreach (int vk in ModsAny)
                if (IsDown(vk))
                {
                    Key(vk, false);
                    if (freed.Length > 0) freed.Append('+');
                    freed.Append(Keys2.NameOfCode(vk));
                }
            return freed.ToString();
        }

        // ---- что стоит слева от курсора в ЧУЖОМ поле ввода
        [StructLayout(LayoutKind.Sequential)]
        struct GuiThreadInfo
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public int caretLeft, caretTop, caretRight, caretBottom;
        }

        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(int tid, ref GuiThreadInfo gti);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        static extern IntPtr SendAsk(IntPtr h, int msg, IntPtr wp, IntPtr lp, int flags, int ms, out IntPtr res);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        static extern IntPtr SendAskText(IntPtr h, int msg, IntPtr wp, StringBuilder lp, int flags, int ms, out IntPtr res);

        /// <summary>
        /// Символ слева от курсора в поле, куда пойдёт текст. Нужен, чтобы диктовка
        /// не прилипала к предыдущему слову.
        ///
        /// Работает только с обычными полями Windows (Блокнот, строка адреса, диалоги):
        /// они отвечают на вопрос о своём содержимом даже чужой программе. Браузер,
        /// Electron и Qt рисуют поля сами и не отвечают — для них возвращается
        /// «не знаю», и решение принимает Spacing по общему правилу.
        /// Спрашиваем с таймаутом: зависшее окно не должно задерживать вставку.
        /// </summary>
        public static char CharBeforeCaret()
        {
            const int EM_GETSEL = 0x00B0, WM_GETTEXTLENGTH = 0x000E, WM_GETTEXT = 0x000D;
            const int SMTO_ABORTIFHUNG = 0x0002;
            try
            {
                int pid;
                int tid = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                if (tid == 0) return Spacing.Unknown;

                var gti = new GuiThreadInfo();
                gti.cbSize = Marshal.SizeOf(typeof(GuiThreadInfo));
                if (!GetGUIThreadInfo(tid, ref gti)) return Spacing.Unknown;

                IntPtr box = gti.hwndFocus != IntPtr.Zero ? gti.hwndFocus : gti.hwndCaret;
                if (box == IntPtr.Zero) return Spacing.Unknown;
                if (ClassOf(box).ToLowerInvariant().IndexOf("edit") < 0) return Spacing.Unknown;

                IntPtr res;
                if (SendAsk(box, EM_GETSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res) == IntPtr.Zero)
                    return Spacing.Unknown;
                int caret = (int)(res.ToInt64() & 0xFFFF);
                if (caret == 0) return Spacing.Start;

                if (SendAsk(box, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res) == IntPtr.Zero)
                    return Spacing.Unknown;
                int len = (int)res.ToInt64();
                if (len <= 0) return Spacing.Start;

                var sb = new StringBuilder(len + 2);
                if (SendAskText(box, WM_GETTEXT, (IntPtr)(len + 1), sb, SMTO_ABORTIFHUNG, 250, out res) == IntPtr.Zero)
                    return Spacing.Unknown;
                string text = sb.ToString();
                if (text.Length == 0) return Spacing.Start;
                if (caret > text.Length) caret = text.Length;
                return text[caret - 1];
            }
            catch { return Spacing.Unknown; }
        }

        /// <summary>
        /// Вставка через настоящие нажатия Ctrl+V. SendKeys иногда молча не срабатывает —
        /// особенно если окно только что получило фокус или рядом висит чужой перехватчик.
        /// </summary>
        public static void PasteCtrlV()
        {
            const int VK_CONTROL = 0xA2, VK_V = 0x56;
            Key(VK_CONTROL, true);
            Key(VK_V, true);
            System.Threading.Thread.Sleep(30);
            Key(VK_V, false);
            Key(VK_CONTROL, false);
        }

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(160);
            GetClassNameW(h, sb, 159);
            return sb.ToString();
        }

        public static string TitleOf(IntPtr h)
        {
            var sb = new StringBuilder(300);
            GetWindowTextW(h, sb, 299);
            return sb.ToString();
        }

        /// <summary>Окно словами — чтобы по журналу было видно, куда ушёл текст.</summary>
        /// <summary>
        /// Окно для журнала — ТОЛЬКО класс, без заголовка. Заголовок («Mail —
        /// name@…», название чата) — это чужие данные, и в обращениях им не место;
        /// для разбора «куда ушёл текст» хватает класса (Chrome_WidgetWin_1, Qt…).
        /// Решение 26.09.2026 по итогам инвентаризации для страницы приватности.
        /// </summary>
        public static string Describe(IntPtr h)
        {
            if (h == IntPtr.Zero) return "нет окна";
            try { return ClassOf(h); }
            catch { return h.ToInt64().ToString(); }
        }

        /// <summary>
        /// Можно ли переводить фокус на это окно. Рабочий стол (Progman, WorkerW) и панель
        /// задач брать в фокус нельзя: для Windows это команда «показать рабочий стол» —
        /// все окна уходят с экрана. Своё окно тоже не трогаем.
        /// </summary>
        public static bool CanFocus(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            try
            {
                if (!IsWindow(h)) return false;
                string cls = ClassOf(h);
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                    cls == "Shell_SecondaryTrayWnd" || cls == "Button" ||
                    cls == "SysListView32" || cls == "DV2ControlHost") return false;
                int pid;
                GetWindowThreadProcessId(h, out pid);
                return pid != System.Diagnostics.Process.GetCurrentProcess().Id;
            }
            catch { return false; }
        }

        public static string ForegroundApp()
        {
            try
            {
                int pid;
                GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                return System.Diagnostics.Process.GetProcessById(pid).ProcessName;
            }
            catch { return ""; }
        }
    }

    /// <summary>Сочетание клавиш — через системную регистрацию, чужие окна его не видят.</summary>
    class HotKey : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        const int WM_HOTKEY = 0x0312;

        public event EventHandler Pressed;

        public HotKey(uint mod, uint vk)
        {
            CreateHandle(new CreateParams());
            if (!RegisterHotKey(Handle, 1, mod, vk))
                throw new Exception("Сочетание клавиш занято другой программой");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && Pressed != null) Pressed(this, EventArgs.Empty);
            base.WndProc(ref m);
        }

        public void Dispose() { UnregisterHotKey(Handle, 1); DestroyHandle(); }
    }

    /// <summary>
    /// Двойное нажатие и удержание ловит низкоуровневый хук: RegisterHotKey не умеет
    /// отслеживать одиночный Ctrl. Хук живёт на своём потоке со своим циклом сообщений,
    /// иначе Windows снимет его, пока программа ждёт ответ сервера.
    /// </summary>
    static class Trig
    {
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc cb, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string n);

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int LLKHF_INJECTED = 0x10;

        static IntPtr hook = IntPtr.Zero;
        static HookProc proc;              // держим ссылку: иначе сборщик мусора съест делегат
        static Trigger[] machines = new Trigger[0];
        static string[] tags = new string[0];
        static bool swallow;
        static bool installed;
        static bool escEaten;              // Esc проглотили на нажатии — глушим и отпускание

        /// <summary>
        /// Идёт ли запись прямо сейчас. Пока идёт — Esc отменяет её и НЕ доходит
        /// до чужого окна: иначе одно нажатие и запись выбросит, и диалог под курсором
        /// закроет. В покое Esc не трогаем вовсе — это обычная клавиша.
        /// </summary>
        public static volatile bool Recording;

        /// <summary>Настройка: ловить ли Esc во время записи.</summary>
        public static volatile bool EscCancels = true;

        static readonly ConcurrentQueue<string> events = new ConcurrentQueue<string>();
        static readonly KeyGate gate = new KeyGate();

        /// <summary>Почему не удалось поставить перехват — показываем пользователю.</summary>
        public static string LastError = "";

        public static string Next()
        {
            string s;
            return events.TryDequeue(out s) ? s : null;
        }

        /// <summary>
        /// Ставит перехват клавиш. Вызывается заново после каждого «Сохранить»,
        /// поэтому перехватчик ставим ОДИН раз, а дальше только подменяем распознаватели.
        ///
        /// Раньше каждое сохранение вешало ещё один перехват и перезаписывало ссылку на
        /// обработчик. Старый перехват оставался в системе, его обработчик становился
        /// мусором, сборщик мусора его убирал — и при следующем нажатии любой клавиши
        /// Windows звала то, чего уже нет. Отсюда NullReferenceException через минуту
        /// после повторного сохранения настроек.
        /// </summary>
        public static void Start(Trigger[] list, string[] names, bool swallowKeys)
        {
            machines = list;
            tags = names;
            swallow = swallowKeys;
            if (installed) return;          // перехват уже стоит — хватит одного
            installed = true;
            var th = new Thread(delegate()
            {
                // Если систему перехватить не дали (антивирус, политика, чужая ОС) —
                // сообщаем об этом, но приложение не роняем.
                try
                {
                    proc = new HookProc(Cb);
                    hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
                    if (hook == IntPtr.Zero)
                    {
                        installed = false;
                        LastError = "система не дала перехватить клавиши";
                        events.Enqueue("HOOKFAIL");
                        return;
                    }
                    Application.Run();
                }
                catch (Exception e)
                {
                    installed = false;
                    LastError = e.Message;
                    events.Enqueue("HOOKFAIL");
                }
            });
            th.IsBackground = true;
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        static IntPtr Cb(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && machines.Length > 0)
            {
                int vk = Marshal.ReadInt32(l);
                int flags = Marshal.ReadInt32(l, 8);
                int msg = (int)w;
                bool down = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool up = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
                // Свои же нажатия (вставка через Ctrl+V) в расчёт не берём.
                if ((flags & LLKHF_INJECTED) == 0 && (down || up))
                {
                    int now = Environment.TickCount;
                    bool eat = false;

                    const int VK_ESCAPE = 0x1B;
                    if (vk == VK_ESCAPE && EscCancels)
                    {
                        if (down && Recording)
                        {
                            escEaten = true;
                            events.Enqueue("ESC:CANCEL");
                            return (IntPtr)1;
                        }
                        // Отпускание глушим только если проглотили само нажатие,
                        // иначе окно получит «отпустили Esc», которого не нажимали.
                        if (up && escEaten)
                        {
                            escEaten = false;
                            return (IntPtr)1;
                        }
                    }

                    var list = machines;
                    var names = tags;
                    for (int i = 0; i < list.Length && i < names.Length; i++)
                    {
                        if (list[i] == null) continue;
                        Fire f = Fire.None;
                        try { f = list[i].Feed(vk, down, now); } catch { }
                        if (f != Fire.None) events.Enqueue(names[i] + ":" + f.ToString().ToUpperInvariant());
                        try { if (list[i].ShouldSwallow(vk, swallow)) eat = true; } catch { }
                    }
                    // Парность: что пропустили вниз — пропускаем и вверх, и наоборот.
                    if (gate.Swallow(vk, down, eat)) return (IntPtr)1;
                }
            }
            return CallNextHookEx(hook, code, w, l);
        }
    }

    /// <summary>Имена клавиш из настроек в коды Windows.</summary>
    static class Keys2
    {
        /// <summary>Старые конфиги звали клавиши иначе: ctrl_r, alt_l, right ctrl.</summary>
        static string Normalize(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant().Replace(" ", "");
            switch (n)
            {
                case "ctrl_r": case "rightctrl": case "control_r": return "rctrl";
                case "ctrl_l": case "leftctrl": case "control_l": return "lctrl";
                case "alt_r": case "rightalt": return "ralt";
                case "alt_l": case "leftalt": return "lalt";
                case "shift_r": case "rightshift": return "rshift";
                case "shift_l": case "leftshift": return "lshift";
                case "control": return "ctrl";
                case "caps_lock": return "capslock";
            }
            return n;
        }

        public static int[] Codes(string name)
        {
            string n = Normalize(name);
            switch (n)
            {
                case "ctrl": return new[] { 0xA2, 0xA3 };
                case "lctrl": return new[] { 0xA2 };
                case "rctrl": return new[] { 0xA3 };
                case "alt": return new[] { 0xA4, 0xA5 };
                case "lalt": return new[] { 0xA4 };
                case "ralt": return new[] { 0xA5 };
                case "shift": return new[] { 0xA0, 0xA1 };
                case "lshift": return new[] { 0xA0 };
                case "rshift": return new[] { 0xA1 };
                case "win": return new[] { 0x5B, 0x5C };
                case "caps":
                case "capslock": return new[] { 0x14 };
                case "space": return new[] { 0x20 };
                case "tab": return new[] { 0x09 };
                case "enter": return new[] { 0x0D };
                case "esc":
                case "escape": return new[] { 0x1B };
                case "insert": return new[] { 0x2D };
                case "delete": return new[] { 0x2E };
                case "home": return new[] { 0x24 };
                case "end": return new[] { 0x23 };
                case "pageup": return new[] { 0x21 };
                case "pagedown": return new[] { 0x22 };
            }
            if (n.Length >= 2 && n[0] == 'f')
            {
                int num;
                if (int.TryParse(n.Substring(1), out num) && num >= 1 && num <= 24)
                    return new[] { 0x70 + num - 1 };
            }
            if (n.Length == 1)
            {
                char c = char.ToUpperInvariant(n[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return new[] { (int)c };
            }
            throw new Exception("Неизвестная клавиша: " + name);
        }

        /// <summary>Имя по коду — для подписей в меню и трее.</summary>
        public static string NameOfCode(int vk)
        {
            switch (vk)
            {
                case 0xA2: return "Ctrl";
                case 0xA3: return "RCtrl";
                case 0xA4: return "Alt";
                case 0xA5: return "RAlt";
                case 0xA0: return "Shift";
                case 0xA1: return "RShift";
                case 0x5B: case 0x5C: return "Win";
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x10: return "Shift";
                case 0x14: return "CapsLock";
                case 0x20: return "Space";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
            }
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);
            if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return ((char)vk).ToString();
            return "клавиша " + vk;
        }

        /// <summary>Обобщённый код модификатора — им проверяем «зажато ли».</summary>
        public static int ModCode(string name)
        {
            switch (Normalize(name))
            {
                case "ctrl": return 0x11;
                case "lctrl": return 0xA2;
                case "rctrl": return 0xA3;
                case "alt": return 0x12;
                case "lalt": return 0xA4;
                case "ralt": return 0xA5;
                case "shift": return 0x10;
                case "lshift": return 0xA0;
                case "rshift": return 0xA1;
                case "win": return 0x5B;
            }
            return 0;
        }

        /// <summary>Сочетание вида Ctrl+Alt+Space — маска модификаторов и код клавиши.</summary>
        public static void ParseCombo(string s, out uint mod, out uint vk)
        {
            uint m = 0, k = 0;
            foreach (string part in (s ?? "").Split(new[] { '+' }))
            {
                string p = Normalize(part);
                if (p.Length == 0) continue;
                if (p == "alt") m |= 1;
                else if (p == "ctrl") m |= 2;
                else if (p == "shift") m |= 4;
                else if (p == "win") m |= 8;
                else k = (uint)Codes(part)[0];
            }
            mod = m; vk = k;
        }
    }
    /// <summary>
    /// Журнал запуска рядом с настройками. Нужен ровно для одного случая: программу
    /// запустили, а на экране ничего нет — по журналу видно, до какого шага она дошла.
    /// </summary>
    static class Log
    {
        static readonly string path = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(Config.FindPath()) ?? System.IO.Path.GetTempPath(),
            "start.log");

        public static void Say(string step)
        {
            try
            {
                System.IO.File.AppendAllText(path,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + step + Environment.NewLine);
            }
            catch { }
        }

        public static string Path { get { return path; } }
    }

    // ---------------------------------------------------------------- программа
    static class Program
    {
        static System.Threading.Mutex only;

        /// <summary>
        /// Если прошлый запуск не закончился словом «выход» — программа упала.
        /// Отправляем журнал разработчику сами: иначе причина так и останется на машине.
        /// </summary>
        /// <summary>Последняя строка журнала до нынешнего запуска; null — журнала не было.</summary>
        static string prevLastLine;

        static void ReadPrevLastLine()
        {
            try
            {
                if (!System.IO.File.Exists(Log.Path)) return;
                string[] lines = System.IO.File.ReadAllLines(Log.Path);
                for (int i = lines.Length - 1; i >= 0; i--)
                    if (lines[i].Trim().Length > 0) { prevLastLine = lines[i]; return; }
            }
            catch { }
        }

        static void CheckPreviousRun()
        {
            try
            {
                if (!System.IO.File.Exists(Log.Path)) return;
                string[] lines = System.IO.File.ReadAllLines(Log.Path);
                if (lines.Length == 0) return;
                // Смотрим строку, которая была последней ДО нашей записи «запуск»:
                // иначе любой перезапуск выглядел как обрыв и слал журнал (обращения #31, #36…#55).
                string last = prevLastLine ?? "";
                bool clean = prevLastLine == null || last.Contains("выход");
                // Журнал не должен расти бесконечно.
                if (lines.Length > 400)
                {
                    var keep = new string[200];
                    Array.Copy(lines, lines.Length - 200, keep, 0, 200);
                    System.IO.File.WriteAllLines(Log.Path, keep);
                }
                if (!clean)
                {
                    Log.Say("прошлый запуск оборвался — отправляю журнал");
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate { Diag.SendLogAndExit(); });
                }
            }
            catch { }
        }

        /// <summary>
        /// Вторая проверка на запущенную копию — через файл с номером процесса.
        /// Системный замок ведёт себя по-разному на разных сборках среды, а это работает везде.
        /// </summary>
        /// <summary>Номер уже работающей копии, 0 — её нет.</summary>
        static int runningPid;

        /// <summary>Закрыть прежнюю копию. Сначала вежливо, потом жёстко.</summary>
        static bool StopOld()
        {
            if (runningPid == 0) return true;
            try
            {
                var p = System.Diagnostics.Process.GetProcessById(runningPid);
                p.CloseMainWindow();
                if (!p.WaitForExit(3000))
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                System.Threading.Thread.Sleep(400);
                return p.HasExited;
            }
            catch (Exception e)
            {
                Log.Say("не смог закрыть старую копию: " + e.Message);
                return false;
            }
        }

        static bool AlreadyRunning()
        {
            try
            {
                string path = System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(Config.FindPath()) ?? System.IO.Path.GetTempPath(),
                    "running.pid");
                int mine = System.Diagnostics.Process.GetCurrentProcess().Id;
                if (System.IO.File.Exists(path))
                {
                    int pid;
                    if (int.TryParse(System.IO.File.ReadAllText(path).Trim(), out pid) && pid != mine)
                    {
                        try
                        {
                            var p = System.Diagnostics.Process.GetProcessById(pid);
                            if (!p.HasExited) { runningPid = pid; return true; }
                        }
                        catch { /* процесса нет — файл остался от прошлого раза */ }
                    }
                }
                System.IO.File.WriteAllText(path, mine.ToString());
            }
            catch { }
            return false;
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool autostart = false;
            foreach (var a in args)
            {
                if (a == "--selftest") return SelfTest.Run();
                if (a == "--sendlog") return Diag.SendLogAndExit();
                // Сигналы можно выложить файлами и послушать: VoiceType.exe --tone
                // Проверка обновления без замены файла: видно, что сервер отдаёт
                // и каким выйдет сценарий подмены.
                if (a == "--update-check")
                {
                    var c = Config.Load();
                    Console.WriteLine("моя сборка:    " + Build.Stamp + "  (" + Build.When + ")");
                    long srv = Update.ServerStamp(c);
                    Console.WriteLine("на сервере:    " + srv);
                    Console.WriteLine("есть новее:    " + (Update.Available(c) ? "да" : "нет"));
                    if (args.Length > 1 && args[1] == "--run")
                    {
                        string err;
                        bool ok = Update.Run(c, out err);
                        Console.WriteLine("скачивание и подмена: " + (ok ? "запущено" : "не вышло: " + err));
                    }
                    Console.WriteLine("--- сценарий подмены ---");
                    Console.WriteLine(Update.Script(@"C:\VoiceType\VoiceType.exe",
                                                    @"C:\Temp\VoiceType-new.exe"));
                    return 0;
                }
                if (a == "--tone")
                {
                    System.IO.File.WriteAllBytes("tone-start.wav", Sound.Wav(520, 700, 170, 0.22));
                    System.IO.File.WriteAllBytes("tone-stop.wav", Sound.Wav(700, 520, 190, 0.20));
                    System.IO.File.WriteAllBytes("tone-cancel.wav", Sound.Wav(480, 300, 160, 0.18));
                    System.IO.File.WriteAllBytes("tone-pasted.wav", Sound.Wav(1050, 1250, 70, 0.16));
                    Console.WriteLine("записаны tone-start.wav, tone-stop.wav и tone-cancel.wav");
                    return 0;
                }
                // Полоска записи сама по себе — посмотреть, как она выглядит и как
                // ведёт себя под мышью. Иначе её видно только во время настоящей записи.
                if (a == "--indicator")
                {
                    Application.EnableVisualStyles();
                    var ind = new Indicator();
                    ind.OnCancel = delegate
                    {
                        Console.WriteLine("щёлкнули по полоске — запись отменена");
                        ind.Done();
                        Application.Exit();
                    };
                    ind.ShowRecording();
                    Application.Run();
                    return 0;
                }
                if (a == "--autostart") autostart = true;
            }
            try
            {
                ReadPrevLastLine();
                Log.Say("запуск" + (autostart ? " (автозапуск)" : " вручную") +
                        ", версия .NET " + Environment.Version);

                // .NET Framework по умолчанию стучится по устаревшему TLS, а сервер такой
                // не принимает: любой запрос падал с «One or more errors occurred».
                // В старом клиенте на PowerShell эта строка была, при переписывании потерялась.
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol =
                        (System.Net.SecurityProtocolType)3072 |      // TLS 1.2
                        (System.Net.SecurityProtocolType)12288;      // TLS 1.3
                }
                catch
                {
                    try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; }
                    catch { }
                }

                Net.Tune();

                CheckPreviousRun();

                // Вторая копия не нужна: два значка в трее и двойная реакция на клавиши.
                bool first;
                only = new System.Threading.Mutex(true, "VoiceType.SingleInstance", out first);
                if (!first || AlreadyRunning())
                {
                    // Человек чаще всего запускает вторую копию именно потому, что
                    // поставил новую версию. Предлагаем закрыть старую и продолжить —
                    // иначе он видит «уже работает», а работает у него прежняя сборка.
                    Log.Say("программа уже работает, предлагаю закрыть старую копию");
                    var answer = MessageBox.Show(
                        "VoiceType уже работает — скорее всего, прежняя версия.\n\n" +
                        "Закрыть её и запустить эту?",
                        "VoiceType", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes || !StopOld())
                    {
                        MessageBox.Show(
                            "Оставил как есть. Значок работающей программы — в трее у часов," +
                            " рядом стрелка вверх.\nПравый клик по значку — «Выход».",
                            "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    }
                    if (only != null) { try { only.Dispose(); } catch { } }
                    only = new System.Threading.Mutex(true, "VoiceType.SingleInstance", out first);
                    Log.Say("старая копия закрыта, продолжаю");
                }
                Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs te)
                {
                    Log.Say("ОШИБКА в окне: " + te.Exception);
                    MessageBox.Show("Сбой: " + te.Exception.Message + "\n\nПодробности: " + Log.Path,
                        "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs ue)
                {
                    Log.Say("ОШИБКА: " + ue.ExceptionObject);
                };
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // Пишем, КАКОЙ файл запущен и когда он собран: при разборе
                // «почему не обновилось» это первое, что нужно знать.
                Log.Say("файл: " + Application.ExecutablePath);
                Log.Say("сборка: " + Build.When + " (" + Build.Stamp + ")");
                Log.Say("создаю значок в трее");
                var app = new TrayApp(autostart);
                Log.Say("готов, жду нажатий");
                Application.Run(app);
                Log.Say("выход");
                return 0;
            }
            catch (Exception e)
            {
                // Без этого окна человек видит просто «ничего не произошло».
                Log.Say("ОШИБКА: " + e);
                MessageBox.Show("VoiceType не смог запуститься:\n\n" + e.Message +
                    "\n\nПодробности записаны в файл:\n" + Log.Path,
                    "VoiceType", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
