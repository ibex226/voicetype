// Разбор того, что человек нажал в окне «Выбор клавиши».
//
// Вынесено из окна отдельно, чтобы проверять тестами без Windows. Главная
// сложность — сочетания, где модификатор остаётся зажатым между нажатиями:
// «Ctrl и дважды Space». Прежний разбор очищал список зажатого при первом же
// отпускании, поэтому второй раз Space приходил уже без Ctrl — и вместо
// «двойной Ctrl+Space» в настройки попадал одинокий «Space». Отсюда и жалобы,
// что сочетание в настройках задать невозможно.
using System;
using System.Collections.Generic;

namespace VoiceType
{
    public class Gesture
    {
        public const int HoldMs = 350;     // дольше — это удержание
        public const int DoubleMs = 450;   // второе нажатие за это время — двойное

        readonly List<string> down = new List<string>();   // зажато прямо сейчас
        readonly List<string> peak = new List<string>();   // самый полный набор в этом жесте
        bool armed;                                        // после прошлого счёта было нажатие
        int peakAt, firedAt;
        string lastCombo = "";
        int taps;

        /// <summary>Что получилось: клавиши и способ (tap / double / hold).</summary>
        public string Key = "";
        public string Type = "tap";

        public Gesture(string key, string type)
        {
            Key = key ?? "";
            Type = type ?? "tap";
        }

        public void Press(string name, int now)
        {
            if (string.IsNullOrEmpty(name) || down.Contains(name)) return;   // автоповтор
            down.Add(name);
            if (down.Count >= peak.Count) Snapshot();
            peakAt = now;
            armed = true;
            Key = Join(peak);
        }

        public void Release(string name, int now)
        {
            if (!down.Remove(name)) return;
            // Нажатие засчитываем только когда распался полный набор — и только если
            // с прошлого раза было новое нажатие. Иначе отпускание оставшегося Ctrl
            // после «Ctrl+Space» записалось бы как отдельное нажатие «Ctrl».
            if (!armed || peak.Count == 0 || down.Count + 1 != peak.Count) { Snapshot(); return; }

            string combo = Join(peak);
            bool hold = now - peakAt >= HoldMs;
            taps = (combo == lastCombo && now - firedAt <= DoubleMs) ? taps + 1 : 1;
            lastCombo = combo;
            firedAt = now;
            armed = false;
            Key = combo;
            Type = hold ? "hold" : (taps >= 2 ? "double" : "tap");
            Snapshot();
        }

        void Snapshot()
        {
            peak.Clear();
            peak.AddRange(down);
        }

        /// <summary>Модификаторы всегда впереди: человек может нажать Space раньше Ctrl,
        /// но записать это надо как «Ctrl+Space».</summary>
        static readonly string[] Order = { "Ctrl", "RCtrl", "Alt", "RAlt", "Shift", "RShift", "Win" };

        static string Join(List<string> keys)
        {
            var mods = new List<string>();
            var rest = new List<string>();
            foreach (string k in keys)
            {
                if (Array.IndexOf(Order, k) >= 0) mods.Add(k); else rest.Add(k);
            }
            mods.Sort(delegate(string a, string b)
            {
                return Array.IndexOf(Order, a).CompareTo(Array.IndexOf(Order, b));
            });
            mods.AddRange(rest);
            return string.Join("+", mods.ToArray());
        }

        public static string Describe(string type)
        {
            if (type == "hold") return L.T("держать");
            if (type == "double") return L.T("нажать дважды");
            return L.T("нажать один раз");
        }
    }
}
