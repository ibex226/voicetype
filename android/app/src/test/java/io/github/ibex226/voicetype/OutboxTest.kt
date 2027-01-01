package io.github.ibex226.voicetype

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files

class OutboxTest {
    private fun tmp() = Files.createTempDirectory("outbox").toFile()
    private fun audio(dir: File, name: String) = File(dir, name).apply { writeBytes(byteArrayOf(1, 2, 3)) }

    @Test fun `записи отдаются старыми вперёд`() {
        var clock = 1_000L
        val box = Outbox(File(tmp(), "out")) { clock }
        val src = tmp()
        box.add(audio(src, "a.m4a"), "Telegram"); clock += 10
        box.add(audio(src, "b.m4a"), "WhatsApp"); clock += 10
        box.add(audio(src, "c.m4a"), "Outlook")
        assertEquals(listOf("Telegram", "WhatsApp", "Outlook"), box.items().map { it.context })
        assertEquals(3, box.size())
    }

    @Test fun `исходный файл переносится, а не остаётся рядом`() {
        val box = Outbox(File(tmp(), "out"))
        val src = tmp(); val f = audio(src, "a.m4a")
        box.add(f, "x")
        assertFalse(f.exists())
        assertEquals(1, box.size())
    }

    @Test fun `удалённая запись исчезает из очереди`() {
        val box = Outbox(File(tmp(), "out"))
        box.add(audio(tmp(), "a.m4a"), "x")
        box.remove(box.items().first())
        assertTrue(box.isEmpty())
    }

    @Test fun `записи живут неделю, потом выбрасываются сами`() {
        var clock = 0L
        val box = Outbox(File(tmp(), "out")) { clock }
        box.add(audio(tmp(), "old.m4a"), "x")
        clock = 24 * 60 * 60 * 1000L + 1
        assertEquals(1, box.size())
        clock = Outbox.MAX_AGE_MS + 1
        box.add(audio(tmp(), "fresh.m4a"), "y")
        assertEquals(listOf("y"), box.items().map { it.context })
    }

    @Test fun `контекст с пробелами и кириллицей не ломает имя файла`() {
        val box = Outbox(File(tmp(), "out"))
        box.add(audio(tmp(), "a.m4a"), "Яндекс Браузер/почта")
        assertEquals(1, box.size())
        assertTrue(box.items().first().file.exists())
    }

    @Test fun `в очереди не больше двадцати — лишние короткие вытесняются, длинная остаётся`() {
        var clock = 0L
        val box = Outbox(File(tmp(), "out")) { clock }
        // 70 с при 48 кбит/с — длинная, её не вытесняет ничто.
        box.add(File(tmp(), "long.aac").apply { writeBytes(ByteArray(70 * 6000)) }, "Long")
        for (n in 1..25) { clock += 10; box.add(audio(tmp(), "s$n.m4a"), "s$n") }
        assertEquals(20, box.size())
        assertTrue(box.items().any { it.context == "Long" })
        assertEquals(70.0, box.items().first { it.context == "Long" }.seconds, 0.1)
        assertEquals("s25", box.items().last().context)
        assertTrue(box.items().first { it.context == "Long" }.file.name.endsWith(".aac"))
    }

    @Test fun `длинная запись после распознавания сохраняется на неделю`() {
        val box = Outbox(File(tmp(), "out"))
        val f = File(tmp(), "a.aac").apply { writeBytes(ByteArray(61 * 6000)) }
        box.keep(f, "Telegram")
        assertTrue(f.exists())
        box.keep(f, "Telegram", move = true)
        assertFalse(f.exists())
        assertEquals(2, box.kept().size)
        assertEquals(0, box.size())
    }

    @Test fun `оборванная запись после сбоя попадает в очередь`() {
        var clock = 5_000L
        val box = Outbox(File(tmp(), "out")) { clock }
        val crashed = box.newSpill().apply { writeBytes(ByteArray(30 * 6000)) }
        clock += 10
        val writing = box.newSpill().apply { writeBytes(ByteArray(30 * 6000)) }
        box.spillDir.resolve("999.aac").writeBytes(byteArrayOf(1, 2))      // огрызок
        assertEquals(1, box.recoverSpills(busy = writing))
        assertEquals(listOf("recovered"), box.items().map { it.context })
        assertEquals(5_000L, box.items().first().createdAt)
        assertFalse(crashed.exists())
        assertTrue(writing.exists())
        assertEquals(1, box.spillDir.listFiles()!!.size)
    }

    @Test fun `журнал хранит тексты, свежие показываются первыми`() {
        val box = Outbox(File(tmp(), "out"))
        box.journal("первый\n\nабзац два", 196.0, "browser")
        box.journal("второй", 12.0, "Telegram", "из очереди")
        val all = box.journalFile.readText()
        assertTrue(all.contains("| 196 с | browser\nпервый"))
        assertTrue(all.contains("| 12 с | Telegram | из очереди\nвторой"))
        val tail = box.journalTail()
        assertTrue(tail.indexOf("второй") < tail.indexOf("первый"))
        assertTrue(tail.contains("первый\n\nабзац два"))
    }

    @Test fun `мало текста для длинной записи — подозрительно`() {
        assertTrue(Outbox.tooShort("x".repeat(131), 138.7))
        assertFalse(Outbox.tooShort("x".repeat(2211), 196.0))
        assertFalse(Outbox.tooShort("да", 5.0))
        assertTrue(Outbox.tooShort("", 60.0))
    }

    @Test fun `чужие файлы в папке не считаются записями`() {
        val d = File(tmp(), "out"); val box = Outbox(d)
        File(d, "мусор.txt").writeText("x"); File(d, "без-метки.m4a").writeBytes(byteArrayOf(1))
        assertEquals(0, box.size())
    }
}
