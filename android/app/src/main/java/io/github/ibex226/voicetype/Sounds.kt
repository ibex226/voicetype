package io.github.ibex226.voicetype

import android.media.AudioManager
import android.media.ToneGenerator

/**
 * Тихие служебные сигналы: старт записи, предупреждение за 5 секунд до автостопа
 * и короткое подтверждение, когда текст готов. Без файлов — системный тон-генератор.
 */
object Sounds {
    private const val VOLUME = 45          // из 100: слышно, но не режет ухо

    private fun play(tone: Int, ms: Int) {
        try {
            val tg = ToneGenerator(AudioManager.STREAM_NOTIFICATION, VOLUME)
            tg.startTone(tone, ms)
            Thread {
                Thread.sleep((ms + 120).toLong())
                runCatching { tg.release() }
            }.start()
        } catch (_: Exception) {
        }
    }

    /** Запись пошла. */
    fun start() = play(ToneGenerator.TONE_PROP_BEEP, 90)

    /** Пять секунд до автостопа: двойной сигнал. */
    fun warning() = play(ToneGenerator.TONE_PROP_BEEP2, 220)

    /** Текст распознан и вставлен. */
    fun done() = play(ToneGenerator.TONE_PROP_ACK, 120)

    /** Что-то пошло не так. */
    fun error() = play(ToneGenerator.TONE_SUP_ERROR, 200)
}
