package io.github.ibex226.voicetype

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * Проверка правил вставки. Каждый случай здесь — это чья-то реальная жалоба:
 * стёртая ссылка в Telegram, затёртые диктовки в браузере, слово «Сообщение»
 * перед текстом. Ни один из них больше не должен вернуться незамеченным.
 */
class InsertPlanTest {

    private val hintField = InsertPlan.Field(text = "Сообщение", showsHint = true, hint = "Сообщение")
    // Ссылка вставлена в поле, курсор в конце — так это и выглядит в Telegram.
    private val linkField = InsertPlan.Field(text = "https://t.me/example/123", selStart = 24, selEnd = 24)
    private val mute = InsertPlan.Field(text = "")

    // ── подсказка не должна попадать в текст ──────────────────────────────
    @Test fun `подсказка не считается содержимым`() {
        assertEquals("", InsertPlan.previous(hintField))
    }

    @Test fun `подсказку не дописываем перед диктовкой`() {
        // Ровно жалоба 22.09: в поле «Сообщение», вставили текст — и «Сообщение»
        // оказалось приклеено спереди.
        assertNull(InsertPlan.repair(hintField, "Привет, как дела", "Привет, как дела"))
    }

    @Test fun `в пустом поле пробел перед текстом не нужен, а после — есть`() {
        assertEquals("Привет ", InsertPlan.toPaste(hintField, "Привет"))
    }

    @Test fun `после переноса строки хвостовой пробел не ставится`() {
        assertEquals("Привет\n", InsertPlan.toPaste(hintField, "Привет\n"))
    }

    // ── пересланную ссылку терять нельзя ─────────────────────────────────
    @Test fun `вставка съела ссылку — возвращаем её обратно`() {
        val fixed = InsertPlan.repair(linkField, "мой комментарий", "мой комментарий")
        assertEquals("https://t.me/example/123 мой комментарий", (fixed as InsertPlan.Step.Write).value)
    }

    @Test fun `ссылка на месте — чинить нечего`() {
        assertNull(InsertPlan.repair(linkField,
            "https://t.me/example/123 мой комментарий", "мой комментарий"))
    }

    @Test fun `подсказка без признака подсказки тоже не дописывается`() {
        // Приложение не сказало isShowingHintText, а в поле видна подсказка.
        // Признак — курсор в нуле: настоящий текст человек чем-то закончил.
        val sneaky = InsertPlan.Field(text = "Сообщение", selStart = 0, selEnd = 0)
        assertNull(InsertPlan.repair(sneaky, "Привет", "Привет"))
    }

    @Test fun `курсор неизвестен — поле не чиним, чтобы не выдумать текст`() {
        val unknown = InsertPlan.Field(text = "Сообщение", selStart = -1, selEnd = -1)
        assertNull(InsertPlan.repair(unknown, "Привет", "Привет"))
    }

    @Test fun `молчащее поле целиком не переписываем`() {
        // Узел не отдаёт текст. Раньше это считалось пустотой — и поле затиралось.
        assertEquals(InsertPlan.Step.Refuse, InsertPlan.afterPasteFailed(mute, "текст"))
    }

    // ── когда вставка не прошла ──────────────────────────────────────────
    @Test fun `поле с подсказкой можно писать целиком`() {
        val step = InsertPlan.afterPasteFailed(hintField, "Привет") as InsertPlan.Step.Write
        assertEquals("Привет", step.value)
        assertEquals(6, step.cursor)
    }

    @Test fun `к видимому тексту дописываем в позицию курсора`() {
        val f = InsertPlan.Field(text = "Добрый день", selStart = 11, selEnd = 11)
        val step = InsertPlan.afterPasteFailed(f, "Иван") as InsertPlan.Step.Write
        assertEquals("Добрый день Иван", step.value)
    }

    @Test fun `курсор в середине — текст встаёт туда, хвост сохраняется`() {
        val f = InsertPlan.Field(text = "Добрый день, Иван", selStart = 11, selEnd = 11)
        val step = InsertPlan.afterPasteFailed(f, "коллеги") as InsertPlan.Step.Write
        assertEquals("Добрый день коллеги, Иван", step.value)
    }

    @Test fun `выделенный кусок заменяется`() {
        val f = InsertPlan.Field(text = "Добрый день, Иван", selStart = 13, selEnd = 17)
        val step = InsertPlan.afterPasteFailed(f, "Kerem") as InsertPlan.Step.Write
        assertEquals("Добрый день, Kerem", step.value)
    }

    // ── пробел между старым и новым ──────────────────────────────────────
    @Test fun `после слова ставим пробел`() {
        assertEquals(" привет ", InsertPlan.toPaste(
            InsertPlan.Field(text = "Добрый день", selStart = -1), "привет"))
    }

    @Test fun `перед запятой пробел не нужен`() {
        assertEquals(", если успеем ", InsertPlan.toPaste(
            InsertPlan.Field(text = "Добрый день", selStart = -1), ", если успеем"))
    }

    @Test fun `после пробела второй не добавляем`() {
        assertEquals("привет ", InsertPlan.toPaste(
            InsertPlan.Field(text = "Добрый день ", selStart = -1), "привет"))
    }

    @Test fun `курсор в начале непустого поля — пробела спереди нет`() {
        assertEquals("привет ", InsertPlan.toPaste(
            InsertPlan.Field(text = "день", selStart = 0, selEnd = 0), "привет"))
    }
}

class InsertPlanCaretTest {
    // Жалоба 02.10.2026: курсор в СЕРЕДИНЕ текста — диктовка улетала в конец.
    // Вставка у курсора прошла правильно, а страховка repair решила, что старый текст
    // «пропал» (его разорвала наша вставка), и переписала поле: старое + наше в конце.
    private val field = InsertPlan.Field(text = "Добрый день, Иван", selStart = 11, selEnd = 11)

    @Test fun `вставка в середину не считается потерей текста`() {
        assertNull(InsertPlan.repair(field, "Добрый день коллеги, Иван", "коллеги"))
    }

    @Test fun `вставка в начало не считается потерей`() {
        val f = InsertPlan.Field(text = "день, Иван", selStart = 0, selEnd = 0)
        assertNull(InsertPlan.repair(f, "Добрый день, Иван", "Добрый"))
    }

    @Test fun `настоящая потеря по-прежнему чинится`() {
        val fixed = InsertPlan.repair(field, "коллеги", "коллеги")
        assertEquals("Добрый день, Иван коллеги", (fixed as InsertPlan.Step.Write).value)
    }

    @Test fun `замена выделенного куска не считается потерей`() {
        val f = InsertPlan.Field(text = "Добрый день, Иван", selStart = 13, selEnd = 17)
        assertNull(InsertPlan.repair(f, "Добрый день, Kerem", "Kerem"))
    }
}
