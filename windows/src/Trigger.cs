// Распознавание того, что человек нажал: одна клавиша или сочетание, один раз,
// дважды подряд или с удержанием. Вынесено отдельно от системного перехватчика,
// чтобы это можно было проверить тестами без Windows (VoiceType.exe --selftest).
using System;
using System.Collections.Generic;

namespace VoiceType
{
    /// <summary>Что произошло с триггером.</summary>
    public enum Fire { None, Toggle, Down, Up, Cancel }

    /// <summary>
    /// Клавиши глушим ТОЛЬКО парами: отпускание съедаем лишь той клавиши, нажатие
    /// которой съели. Иначе система видит «Ctrl нажат» без «Ctrl отпущен» — и у человека
    /// после диктовки колесо масштабирует вместо прокрутки, пока он не нажмёт Ctrl ещё
    /// раз (01.10.2026: отпускал Ctrl раньше Space, и отпускание Ctrl съедалось).
    /// Вынесено отдельно, чтобы проверять без Windows.
    /// </summary>
    public class KeyGate
    {
        readonly HashSet<int> eaten = new HashSet<int>();

        /// <summary>true — событие надо проглотить. wantEat — что хотят распознаватели.</summary>
        public bool Swallow(int vk, bool down, bool wantEat)
        {
            if (down)
            {
                if (eaten.Contains(vk)) return true;      // автоповтор съеденной клавиши
                if (!wantEat) return false;
                eaten.Add(vk);
                return true;
            }
            return eaten.Remove(vk);                      // вверх — только если съели вниз
        }

        public int Pending { get { return eaten.Count; } }
    }

    public class Trigger
    {
        public const string TAP = "tap";        // нажал один раз — начал, ещё раз — закончил
        public const string DOUBLE = "double";  // два быстрых нажатия
        public const string HOLD = "hold";      // держит, пока говорит

        readonly List<int[]> required = new List<int[]>();  // коды клавиш сочетания
        readonly HashSet<int> pressed = new HashSet<int>();
        readonly string mode;
        readonly int doubleMs, holdMs;

        bool active;          // сочетание собрано целиком
        int activeSince;      // когда собралось
        int lastCompleted;    // когда в прошлый раз отпустили
        int taps;
        bool extraKey;        // во время сочетания нажали что-то лишнее
        bool eating;          // сочетание собрано — только сейчас можно глушить клавиши

        /// <summary>Дольше этого — считаем, что человек «держит», а не «нажал».</summary>
        const int HoldAsTalk = 450;

        public Trigger(string keySpec, string mode, int doubleMs, int holdMs)
        {
            this.mode = (mode == "combo" ? TAP : mode) ?? TAP;   // старое имя режима
            this.doubleMs = doubleMs > 0 ? doubleMs : 400;
            this.holdMs = holdMs;
            foreach (string part in (keySpec ?? "").Split(new[] { '+' }))
            {
                string p = part.Trim();
                if (p.Length == 0) continue;
                required.Add(Keys2.Codes(p));      // варианты кода: Ctrl — левый и правый
            }
            if (required.Count == 0) required.Add(Keys2.Codes("Ctrl"));
        }

        /// <summary>Входит ли код в сочетание.</summary>
        bool Belongs(int vk)
        {
            foreach (var codes in required)
                foreach (int c in codes)
                    if (c == vk) return true;
            return false;
        }

        bool Complete()
        {
            foreach (var codes in required)
            {
                bool any = false;
                foreach (int c in codes) if (pressed.Contains(c)) { any = true; break; }
                if (!any) return false;
            }
            return true;
        }

        /// <summary>
        /// Скормить событие клавиатуры. Возвращает, что из этого вышло.
        /// now — системное время в миллисекундах.
        /// </summary>
        public Fire Feed(int vk, bool down, int now)
        {
            if (down)
            {
                if (!Belongs(vk))
                {
                    // Нажали постороннюю клавишу — значит, это обычная работа, а не триггер.
                    if (active || pressed.Count > 0) extraKey = true;
                    return Fire.None;
                }
                if (!pressed.Add(vk)) return Fire.None;       // автоповтор
                if (!active && Complete())
                {
                    active = true;
                    eating = true;
                    activeSince = now;
                    extraKey = false;
                    if (mode == HOLD || mode == TAP) return Fire.Down;
                }
                return Fire.None;
            }

            // отпускание
            pressed.Remove(vk);
            if (pressed.Count == 0) eating = false;
            if (!Belongs(vk) || !active) { if (pressed.Count == 0) extraKey = false; return Fire.None; }
            if (Complete()) return Fire.None;                 // часть сочетания ещё зажата

            active = false;
            int heldFor = now - activeSince;
            bool clean = !extraKey;
            extraKey = false;

            if (mode == HOLD)
                return heldFor >= holdMs ? Fire.Up : Fire.Cancel;

            if (!clean) { taps = 0; return Fire.None; }

            if (mode == DOUBLE)
            {
                taps = (lastCompleted != 0 && now - lastCompleted <= doubleMs) ? taps + 1 : 1;
                lastCompleted = now;
                if (taps >= 2) { taps = 0; lastCompleted = 0; return Fire.Toggle; }
                return Fire.None;
            }

            // TAP: короткое нажатие — переключатель, долгое удержание — как рация.
            // Так одно сочетание закрывает оба сценария, и не нужно гадать, какой выбрать.
            lastCompleted = now;
            return heldFor >= HoldAsTalk ? Fire.Up : Fire.Toggle;
        }

        /// <summary>
        /// Глушить ли клавишу. Только в режиме удержания, только свои клавиши и только
        /// когда сочетание уже собрано целиком. Иначе при сочетании Ctrl+Space
        /// программа съедала вообще все пробелы в системе.
        /// </summary>
        public bool ShouldSwallow(int vk, bool swallow)
        {
            return swallow && mode == HOLD && eating && Belongs(vk);
        }

        public string Describe()
        {
            string keys = string.Join("+", Names());
            if (mode == HOLD) return "удержание " + keys;
            if (mode == DOUBLE) return "двойное нажатие " + keys;
            return keys;
        }

        string[] Names()
        {
            var list = new List<string>();
            foreach (var codes in required) list.Add(Keys2.NameOfCode(codes[0]));
            return list.ToArray();
        }
    }
}
