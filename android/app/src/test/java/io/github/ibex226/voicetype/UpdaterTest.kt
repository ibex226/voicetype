package io.github.ibex226.voicetype

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Сравнение версий для обновления из приложения (с 0.44). */
class UpdaterTest {
    @Test fun newer() {
        assertTrue(Updater.isNewer("0.44", "0.43"))
        assertTrue(Updater.isNewer("0.100", "0.99"))
        assertTrue(Updater.isNewer("1.0", "0.99"))
    }
    @Test fun notNewer() {
        assertFalse(Updater.isNewer("0.43", "0.43"))
        assertFalse(Updater.isNewer("0.9", "0.43"))
        assertFalse(Updater.isNewer("0.43", "0.43.0"))
    }
}
