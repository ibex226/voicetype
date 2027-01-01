package io.github.ibex226.voicetype

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.core.content.ContextCompat

/**
 * После перезагрузки телефона и после обновления приложения Android гасит наш сервис,
 * и плавающая кнопка молча пропадает. Поднимаем её обратно, если она была включена.
 */
class RestartReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val action = intent.action ?: return
        if (action != Intent.ACTION_BOOT_COMPLETED && action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        val prefs = Prefs(context)
        if (!prefs.bubbleWanted || !prefs.configured) return
        if (!Settings.canDrawOverlays(context)) return
        // Android может отказать в запуске из фона — это не повод падать.
        runCatching {
            ContextCompat.startForegroundService(context, Intent(context, OverlayService::class.java))
        }
    }
}
