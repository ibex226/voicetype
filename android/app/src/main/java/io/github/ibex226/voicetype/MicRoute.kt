package io.github.ibex226.voicetype

import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.media.MediaRecorder
import android.os.Build
import android.os.SystemClock

/**
 * С какого микрофона писать: auto — как решит система, phone — встроенный,
 * headset — наушники (провод, USB, Bluetooth).
 *
 * Bluetooth-наушники отдают микрофон только в режиме разговора: на время записи
 * включаем его и сразу после записи возвращаем как было, иначе музыка останется
 * в «телефонном» качестве.
 */
class MicRoute(ctx: Context) {
    private val am = ctx.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    private var opened = false
    private var oldMode = AudioManager.MODE_NORMAL

    /** Микрофон для записи; null — оставить выбор системе. */
    var device: AudioDeviceInfo? = null
        private set

    /** Просили наушники, а их нет или они не ответили: пишем с телефона. */
    var headsetMissing = false
        private set

    fun headsetConnected(): Boolean = pick("headset", inputs().map { it.type }) != null

    /** Подготовить микрофон. С Bluetooth ждём до BT_WAIT_MS: иначе пропадут первые слова. */
    fun open(choice: String) {
        close()
        headsetMissing = false
        if (choice == "auto") return
        var type = pick(choice, inputs().map { it.type })
        if (type != null && isBluetooth(type) && !openBluetooth(type)) {
            close()
            type = null
        }
        if (choice == "headset" && type == null) {
            headsetMissing = true
            type = pick("phone", inputs().map { it.type })
        }
        device = inputs().firstOrNull { it.type == type }
    }

    fun apply(r: MediaRecorder) {
        val d = device ?: return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) runCatching { r.setPreferredDevice(d) }
    }

    /** Вернуть звук телефона в обычный режим. Вызывать можно сколько угодно раз. */
    fun close() {
        device = null
        if (!opened) return
        opened = false
        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) am.clearCommunicationDevice()
            else legacySco(false)
        }
        runCatching { am.mode = oldMode }
    }

    private fun inputs(): List<AudioDeviceInfo> =
        runCatching { am.getDevices(AudioManager.GET_DEVICES_INPUTS).toList() }.getOrDefault(emptyList())

    private fun openBluetooth(type: Int): Boolean {
        // Идёт звонок — чужой разговор не трогаем.
        if (am.mode != AudioManager.MODE_NORMAL) return false
        oldMode = am.mode
        opened = true
        return runCatching {
            am.mode = AudioManager.MODE_IN_COMMUNICATION
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                val out = am.availableCommunicationDevices.firstOrNull { it.type == type }
                out != null && am.setCommunicationDevice(out) &&
                    waitFor { am.communicationDevice?.type == type }
            } else {
                legacySco(true)
                @Suppress("DEPRECATION")
                waitFor { am.isBluetoothScoOn }
            }
        }.getOrDefault(false)
    }

    @Suppress("DEPRECATION")
    private fun legacySco(on: Boolean) {
        if (on) am.startBluetoothSco() else am.stopBluetoothSco()
    }

    private fun waitFor(ready: () -> Boolean): Boolean {
        val until = SystemClock.elapsedRealtime() + BT_WAIT_MS
        while (!ready()) {
            if (SystemClock.elapsedRealtime() >= until) return false
            SystemClock.sleep(50)
        }
        return true
    }

    companion object {
        private const val BT_WAIT_MS = 1500L

        /** Провод и USB раньше Bluetooth: звук чище и ждать соединения не нужно. */
        private val HEADSETS = listOf(
            AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_USB_HEADSET,
            AudioDeviceInfo.TYPE_USB_DEVICE, TYPE_BLE, AudioDeviceInfo.TYPE_BLUETOOTH_SCO)

        /** TYPE_BLE_HEADSET: константа есть с Android 12, число то же. */
        private const val TYPE_BLE = 26

        fun isBluetooth(type: Int) = type == TYPE_BLE || type == AudioDeviceInfo.TYPE_BLUETOOTH_SCO

        /** Правило выбора без Android: его гоняет MicRouteTest. */
        fun pick(choice: String, types: List<Int>): Int? = when (choice) {
            "phone" -> AudioDeviceInfo.TYPE_BUILTIN_MIC.takeIf { it in types }
            "headset" -> HEADSETS.firstOrNull { it in types }
            else -> null
        }
    }
}
