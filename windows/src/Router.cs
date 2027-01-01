// Кто из способов запуска чем управляет.
//
// Два способа могут стоять на ОДНИХ И ТЕХ ЖЕ клавишах: «зажал Ctrl+Space — пишет,
// пока держу» и «держу Ctrl, дважды Space — пишет без удержания». Раньше это не
// работало: короткое нажатие Ctrl+Space способ «удержание» считал случайным касанием
// и отменял запись — ту самую, которую только что начал двойным нажатием другой способ.
// Правило простое: закончить или отменить запись может только тот способ, который её начал.
// Вынесено из окна отдельно, чтобы проверять тестами без Windows.
using System;

namespace VoiceType
{
    /// <summary>Что делать по итогу нажатия.</summary>
    public enum Act { None, Start, Stop, Cancel, Arm, Disarm }

    public class Router
    {
        public const int Idle = 0, Rec = 1, Busy = 2;

        /// <summary>Не даём второму нажатию стартовой пары тут же оборвать запись.</summary>
        public const int StopGuardMs = 900;

        /// <summary>И не даём второму нажатию пары, которой закончили, начать новую запись.</summary>
        public const int RestartGuardMs = 700;

        string startedBy = "", pendingTag = "";
        bool pending;
        int startedAt, stoppedAt = -100000;

        public bool Pending { get { return pending; } }
        public string PendingTag { get { return pendingTag; } }
        public string StartedBy { get { return startedBy; } }

        /// <summary>Запись реально пошла по отложенному старту от удержания.</summary>
        public void Started(string tag, int now)
        {
            startedBy = tag ?? "";
            startedAt = now;
            pending = false;
        }

        /// <summary>
        /// Запись оборвана не клавишами, а снаружи — мышью по полоске. Способ,
        /// который её начал, должен об этом узнать: иначе отпускание его клавиш
        /// попытается остановить уже несуществующую запись, а второе нажатие пары
        /// тут же начнёт новую.
        /// </summary>
        public void Dropped(int now)
        {
            startedBy = "";
            pending = false;
            stoppedAt = now;
        }

        /// <summary>tag — способ (A, B или S), what — DOWN / UP / TOGGLE / CANCEL.</summary>
        public Act Feed(string tag, string what, int state, int now)
        {
            tag = tag ?? "";
            // «S» — отдельный распознаватель одиночного нажатия: им можно только закончить.
            if (tag == "S")
            {
                if (what == "TOGGLE" && state == Rec && now - startedAt > StopGuardMs) return Stop(now);
                return Act.None;
            }

            switch (what)
            {
                case "TOGGLE":
                    pending = false;
                    if (state == Rec) return Stop(now);
                    // Запись только что закончили теми же клавишами — второе нажатие
                    // пары не должно тут же начинать новую.
                    if (state == Idle && now - stoppedAt >= RestartGuardMs)
                    {
                        startedBy = tag;
                        startedAt = now;
                        return Act.Start;
                    }
                    return Act.None;

                // В режиме удержания микрофон не хватаем сразу: обычное нажатие Ctrl
                // (копирование, вставка) не должно дёргать запись.
                case "DOWN":
                    if (state == Idle) { pending = true; pendingTag = tag; return Act.Arm; }
                    return Act.None;

                case "UP":
                    if (pending && pendingTag == tag) { pending = false; return Act.Disarm; }
                    if (state == Rec && startedBy == tag) return Stop(now);
                    return Act.None;

                case "CANCEL":
                    bool wasPending = pending && pendingTag == tag;
                    if (wasPending) pending = false;
                    // Отменить можно только СВОЮ запись: короткое Ctrl+Space не должно
                    // выбрасывать то, что начато двойным нажатием.
                    if (state == Rec && startedBy == tag)
                    {
                        startedBy = "";
                        stoppedAt = now;
                        return Act.Cancel;
                    }
                    // Отложенный старт снимаем обязательно, иначе запись начнётся
                    // через долю секунды после того, как её отменили.
                    return wasPending ? Act.Disarm : Act.None;
            }
            return Act.None;
        }

        Act Stop(int now)
        {
            startedBy = "";
            pending = false;
            stoppedAt = now;
            return Act.Stop;
        }
    }
}
