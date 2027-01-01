// Нужен ли пробел перед вставляемым текстом.
//
// «если курсор стоит на конце слова или знака препинания, то есть нет
// пробела, текст прилипает к предыдущему». Правило вынесено отдельно от окон
// и от WinAPI, чтобы его можно было прогнать тестами без Windows.
//
// Что слева от курсора, программа видит не всегда: у чужого окна содержимое
// поля не спросить. В обычных полях Windows (Блокнот, строка адреса, диалоги)
// спросить можно — там решаем по факту. В браузере и Electron нельзя — там
// ставим пробел, потому что слипшиеся слова портят текст, а лишний пробел нет.
namespace VoiceType
{
    static class Spacing
    {
        /// <summary>Слева от курсора ничего нет — поле пустое или курсор в начале.</summary>
        public const char Start = '\0';

        /// <summary>Что слева, выяснить не удалось.</summary>
        public const char Unknown = '￿';

        /// <summary>
        /// Пробел ПОСЛЕ вставленного текста: следующая диктовка не должна прилипать
        /// к этой. После переноса строки пробел не нужен.
        /// </summary>
        public static string Trail(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            char last = text[text.Length - 1];
            return char.IsWhiteSpace(last) ? "" : " ";
        }

        /// <summary>Пробел, который надо дописать перед текстом: " " или пустая строка.</summary>
        public static string Lead(char left, string text, bool enabled)
        {
            if (!enabled || string.IsNullOrEmpty(text)) return "";

            // Текст сам начинается с пробела или переноса — добавлять нечего.
            char first = text[0];
            if (first == ' ' || first == '\t' || first == '\n' || first == '\r') return "";

            // Знак препинания приклеивается к предыдущему слову, это нормальная речь:
            // «…в пятницу» + «, если успеем» — пробел тут только помешает.
            if (".,!?;:)]}»…%’".IndexOf(first) >= 0) return "";

            if (left == Start) return "";               // начало поля — пробел не нужен
            if (left == Unknown) return " ";            // не знаем — лучше отделить

            if (left == ' ' || left == '\t' || left == '\n' || left == '\r') return "";
            // После открывающей скобки или кавычки пробел не ставят.
            if ("([{«“‘/\\-".IndexOf(left) >= 0) return "";

            return " ";
        }
    }
}
