package io.github.ibex226.voicetype

import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Очередь неотправленных записей — «исходящие», и всё, что страхует от потери звука.
 *
 * Нет сети — запись не пропадает и не блокирует кнопку: она ложится сюда, а человек
 * диктует следующую. Вернулась сеть — записи уходят по одной, старые первыми.
 * Каждая запись — файл в папке `outbox` плюс контекст (в какое приложение диктовали)
 * в имени файла.
 *
 * 30.11.2026 пользователь потерял две длинные диктовки. С тех пор:
 *  - очередь до 20 записей, длинные (от минуты) не вытесняются вовсе;
 *  - всё живёт 7 дней, а не сутки;
 *  - длинная запись после удачного распознавания лежит ещё 7 дней в `kept`;
 *  - запись идёт сразу в папку `recording` потоком AAC, который читается и после
 *    сбоя: упало приложение или телефон — при следующем запуске запись уйдёт;
 *  - каждый пришедший текст до вставки ложится в журнал `texts.txt`.
 *
 * Без Android-зависимостей — чтобы правила очереди проверялись тестами на машине.
 */
class Outbox(private val dir: File, private val now: () -> Long = System::currentTimeMillis) {
    companion object {
        const val MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000L
        /** Сколько держим в очереди. Длинные записи сверх этого не вытесняются. */
        const val MAX_ITEMS = 20
        /** С какой длины запись считается длинной и важной. */
        const val LONG_SEC = 60.0
        /** Запись идёт с битрейтом 48 кбит/с: по размеру файла видно длину. */
        const val BYTES_PER_SEC = 6000.0
        private const val SEP = "__"
        private val AUDIO = setOf("m4a", "aac")

        /**
         * Текста подозрительно мало для такой длины: обычная речь — 10–15 знаков
         * в секунду, а 30.11.2026 из 139 с вышел 131 знак. То же правило на сервере.
         */
        fun tooShort(text: String?, seconds: Double): Boolean =
            seconds >= 30 && (text ?: "").trim().length < seconds * 3
    }

    data class Item(val file: File, val createdAt: Long, val context: String) {
        val seconds: Double get() = file.length() / BYTES_PER_SEC
        val long: Boolean get() = seconds >= LONG_SEC
    }

    private val home: File = dir.absoluteFile.parentFile ?: dir
    /** Длинные записи, уже распознанные: на случай, если текст вышел плохим. */
    val keptDir = File(home, "kept")
    /** Сюда пишет микрофон; после сбоя здесь остаётся то, что успели сказать. */
    val spillDir = File(home, "recording")
    /** Журнал всех полученных текстов. */
    val journalFile = File(home, "texts.txt")

    init { dir.mkdirs() }

    private fun safe(context: String) = context.replace(Regex("[^A-Za-z0-9._-]"), "_").take(40)

    private fun moveOrCopy(from: File, to: File, keepSource: Boolean) {
        if (keepSource) { from.copyTo(to, overwrite = true); return }
        if (!from.renameTo(to)) { from.copyTo(to, overwrite = true); from.delete() }
    }

    private fun target(folder: File, stamp: Long, context: String, ext: String): File {
        var t = stamp
        var f = File(folder, "$t$SEP${safe(context)}.$ext")
        while (f.exists()) { t++; f = File(folder, "$t$SEP${safe(context)}.$ext") }
        return f
    }

    private fun ext(f: File) = f.extension.lowercase().takeIf { it in AUDIO } ?: "m4a"

    /** Положить запись в очередь. Файл переносится, не копируется. */
    fun add(audio: File, context: String, stamp: Long = 0): Item {
        val t = target(dir, if (stamp > 0) stamp else now(), context, ext(audio))
        moveOrCopy(audio, t, keepSource = false)
        trim()
        return Item(t, t.name.substringBefore(SEP).toLong(), context)
    }

    /** Сверх MAX_ITEMS выбрасываем самые старые короткие. Длинные не трогаем. */
    private fun trim() {
        val all = items()
        var extra = all.size - MAX_ITEMS
        for (it in all) {
            if (extra <= 0) break
            if (it.long) continue
            it.file.delete(); extra--
        }
    }

    /** Все записи, старые первыми. Просроченные удаляются по дороге. */
    fun items(): List<Item> = list(dir)

    private fun list(folder: File): List<Item> {
        val cutoff = now() - MAX_AGE_MS
        return (folder.listFiles() ?: emptyArray())
            .filter { it.isFile && it.extension.lowercase() in AUDIO }
            .mapNotNull { f ->
                val stamp = f.name.substringBefore(SEP).toLongOrNull() ?: return@mapNotNull null
                if (stamp < cutoff) { f.delete(); return@mapNotNull null }
                Item(f, stamp, f.nameWithoutExtension.substringAfter(SEP, "").replace('_', ' '))
            }
            .sortedBy { it.createdAt }
    }

    fun size(): Int = items().size
    fun isEmpty(): Boolean = size() == 0
    fun remove(item: Item) { item.file.delete() }
    fun clear() { items().forEach { it.file.delete() } }

    // ------------------------------------------------------------ длинные записи
    /** Длинная запись распознана — звук держим 7 дней, чтобы распознать заново. */
    fun keep(audio: File, context: String, move: Boolean = false) {
        keptDir.mkdirs()
        moveOrCopy(audio, target(keptDir, now(), context, ext(audio)), keepSource = !move)
        list(keptDir)        // заодно вычистить просроченные
    }

    fun kept(): List<Item> = list(keptDir)

    // ------------------------------------------------------------ звук на диске во время записи
    fun newSpill(): File { spillDir.mkdirs(); return File(spillDir, "${now()}.aac") }

    /**
     * Записи, оборванные сбоем, — в очередь. Вызывать, когда микрофон не пишет.
     * [busy] — файл, который пишется прямо сейчас: его не трогаем.
     */
    fun recoverSpills(busy: File? = null): Int {
        var n = 0
        for (f in spillDir.listFiles() ?: emptyArray()) {
            if (!f.isFile || f.absolutePath == busy?.absolutePath) continue
            val stamp = f.nameWithoutExtension.toLongOrNull()
            // Меньше секунды или чужой файл — нечего спасать.
            if (stamp == null || f.length() < BYTES_PER_SEC) { f.delete(); continue }
            add(f, "recovered", stamp); n++
        }
        return n
    }

    // ------------------------------------------------------------ журнал текстов
    /** Записать текст в журнал ДО вставки: что бы ни случилось дальше, он есть. */
    fun journal(text: String, seconds: Double, context: String, note: String = "") {
        runCatching {
            if (journalFile.length() > 2_000_000) {
                val old = File(home, "texts.old.txt"); old.delete(); journalFile.renameTo(old)
            }
            val at = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.ROOT).format(Date(now()))
            journalFile.appendText("$at | ${"%.0f".format(Locale.ROOT, seconds)} с | $context" +
                (if (note.isNotEmpty()) " | $note" else "") + "\n$text\n\n")
        }
    }

    /** Последние записи журнала, свежие первыми — для экрана «Журнал текстов». */
    fun journalTail(maxChars: Int = 30_000): String {
        val all = runCatching { journalFile.readText() }.getOrDefault("")
        // Делим по строкам-заголовкам: в самом тексте тоже бывают пустые строки.
        val blocks = all.split(Regex("(?m)^(?=\\d{4}-\\d\\d-\\d\\d \\d\\d:\\d\\d:\\d\\d \\| )"))
            .filter { it.isNotBlank() }.reversed()
        val sb = StringBuilder()
        for (b in blocks) { if (sb.length + b.length > maxChars) break; sb.append(b.trim()).append("\n\n") }
        return sb.toString().trim()
    }
}
