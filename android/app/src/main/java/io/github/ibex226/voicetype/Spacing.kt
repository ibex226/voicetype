package io.github.ibex226.voicetype

/**
 * Нужен ли пробел перед вставляемым текстом.
 *
 * Правило одно на все клиенты (в Windows-версии это `Spacing.cs`): диктовка не
 * должна прилипать к предыдущему слову, но и лишний пробел перед точкой или
 * запятой появляться не должен.
 *
 * На Android поле видно честно — есть и его текст, и позиция курсора, поэтому
 * гадать не приходится: `before` — это ровно тот символ, что слева от курсора,
 * или null, если курсор в начале.
 */
object Spacing {
    private const val CLOSERS = ".,!?;:)]}»…%’"
    private const val OPENERS = "([{«“‘/\\-"

    /**
     * Пробел ПОСЛЕ вставленного текста: следующая диктовка не должна прилипать
     * к этой. После переноса строки пробел не нужен.
     */
    fun trail(text: String): String {
        if (text.isEmpty()) return ""
        val last = text.last()
        return if (last.isWhitespace()) "" else " "
    }

    fun lead(before: Char?, text: String): String {
        if (text.isEmpty()) return ""
        val first = text[0]
        if (first.isWhitespace()) return ""
        if (CLOSERS.indexOf(first) >= 0) return ""

        if (before == null) return ""               // начало поля
        if (before.isWhitespace()) return ""
        if (OPENERS.indexOf(before) >= 0) return ""
        return " "
    }
}
