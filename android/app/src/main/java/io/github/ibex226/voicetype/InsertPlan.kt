package io.github.ibex226.voicetype

/**
 * Правила вставки текста в чужое поле — отдельно от Android.
 *
 * Здесь нет ни одного обращения к системе: на вход подаётся снимок поля, на выходе
 * решение, что делать. Так эти правила можно прогнать тестами на обычной машине
 * (`./gradlew test`), а не ловить ошибки на телефоне.
 *
 * Причина, по которой правила вынесены сюда: вставка трижды портила текст.
 * Сначала переписывание поля стирало предыдущие диктовки в браузере, потом —
 * пересланную ссылку в Telegram, а страховка от второго случая начала дописывать
 * подсказку поля («Сообщение») перед диктовкой. Каждый раз это выяснялось только
 * по жалобе. Теперь каждый из этих случаев — отдельная проверка в тестах.
 */
object InsertPlan {

    /** Всё, что мы знаем о поле в момент вставки. */
    data class Field(
        /** Что отдаёт узел. Пусто — поле молчит, а не обязательно пустое. */
        val text: String = "",
        /** Система сама сказала: сейчас показывается подсказка, текста нет. */
        val showsHint: Boolean = false,
        /** Сама подсказка («Сообщение», «Message»). */
        val hint: String = "",
        val selStart: Int = -1,
        val selEnd: Int = -1,
    )

    /** Что делать дальше. */
    sealed class Step {
        /** Переписать поле целиком — только там, где терять нечего. */
        data class Write(val value: String, val cursor: Int) : Step()
        /** Не трогать поле: текст останется в буфере, человек вставит сам. */
        object Refuse : Step()
    }

    /**
     * Показывает ли поле подсказку вместо текста. Пустого `text` для этого мало:
     * узел молчит и тогда, когда приложение просто не отдаёт содержимое.
     */
    fun hintOnly(f: Field): Boolean =
        f.showsHint || (f.hint.isNotEmpty() && f.hint == f.text)

    /**
     * Что в поле было ДО нашей вставки — с точки зрения человека.
     *
     * Подсказка содержимым не считается: иначе она попадёт в текст. Именно так
     * «Сообщение» оказывалось перед диктовкой в Telegram.
     */
    fun previous(f: Field): String = if (hintOnly(f)) "" else f.text

    /** Что стоит слева от курсора — для решения о пробеле. */
    fun charBeforeCaret(f: Field): Char? {
        val raw = previous(f)
        if (raw.isEmpty()) return null
        val at = f.selStart
        return when {
            at > 0 -> raw.getOrNull(at - 1)
            // Курсора не видно: считаем, что он в конце — так набирают почти всегда.
            at < 0 -> raw.lastOrNull()
            else -> null
        }
    }

    /** Текст вставки вместе с отделяющим пробелом спереди и пробелом сзади. */
    fun toPaste(f: Field, text: String): String =
        Spacing.lead(charBeforeCaret(f), text) + text + Spacing.trail(text)

    /**
     * Вставка у курсора не прошла — что делать. Переписываем поле, только если
     * точно ничего не потеряем.
     */
    fun afterPasteFailed(f: Field, text: String): Step {
        if (hintOnly(f)) return Step.Write(text, text.length)
        // Поле молчит: писать его целиком нельзя — так стиралась пересланная ссылка.
        if (f.text.isEmpty()) return Step.Refuse

        val raw = f.text
        val start = (if (f.selStart < 0) raw.length else f.selStart).coerceIn(0, raw.length)
        val end = (if (f.selEnd < 0) start else f.selEnd).coerceIn(start, raw.length)
        val prefix = raw.substring(0, start)
        val suffix = raw.substring(end)
        val glue = Spacing.lead(prefix.lastOrNull(), text)
        val value = prefix + glue + text + suffix
        return Step.Write(value, (prefix + glue + text).length)
    }

    /**
     * Вставка прошла — но не съела ли она то, что было в поле? Возвращает, чем
     * поле нужно починить, или null, если всё в порядке.
     */
    fun repair(before: Field, afterText: String, text: String): Step.Write? {
        val old = previous(before).trim()
        if (old.isEmpty()) return null                  // терять было нечего
        // Чиним, только когда курсор СТОЯЛ внутри текста: значит текст был настоящий.
        // У поля с подсказкой курсор в нуле, и приложение не обязано признаваться,
        // что показывает подсказку, — без этой проверки «Сообщение» снова попало бы
        // в текст, только другим путём.
        if (before.selStart <= 0) return null
        if (!afterText.contains(text.trim())) return null  // наша вставка не долетела — чинить нечего
        // Прежний текст на месте, если уцелели ОБЕ его половины — до курсора и после.
        // Искать его целиком нельзя: вставка в середину разрывает его надвое, и
        // страховка считала текст пропавшим, переписывая поле со вставкой В КОНЦЕ —
        // ровно так диктовка и «улетала в конец». Курсор в начале
        // не страдал: там страховка не включается.
        val full = previous(before)
        val cut = before.selStart.coerceIn(0, full.length)
        val cutEnd = (if (before.selEnd < 0) cut else before.selEnd).coerceIn(cut, full.length)
        val head = full.substring(0, cut).trim(); val tail = full.substring(cutEnd).trim()
        if ((head.isEmpty() || afterText.contains(head)) && (tail.isEmpty() || afterText.contains(tail))) return null
        val keep = previous(before)
        val value = keep + Spacing.lead(keep.lastOrNull(), text) + text
        return Step.Write(value, value.length)
    }
}
