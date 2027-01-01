package io.github.ibex226.voicetype

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import java.io.File
import kotlin.concurrent.thread

/**
 * Обновление приложения изнутри (с 0.44): версия берётся с сервера (GET /v1/app),
 * APK качается с /download/android и открывается в системном установщике.
 */
object Updater {
    const val EXTRA_UPDATE = "check_update"
    private const val DAY = 24 * 60 * 60 * 1000L
    private const val CHANNEL = "voicetype_update"

    /** Числовое сравнение: 0.44 новее 0.43, 0.100 новее 0.99, 1.0 новее 0.99. */
    fun isNewer(remote: String, local: String): Boolean {
        val a = remote.trim().split('.').map { it.toIntOrNull() ?: 0 }
        val b = local.trim().split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(a.size, b.size)) {
            val x = a.getOrElse(i) { 0 }
            val y = b.getOrElse(i) { 0 }
            if (x != y) return x > y
        }
        return false
    }

    data class Found(val version: String, val size: Long)

    /** Что на сервере новее нашей сборки. null — ничего нового или сервер недоступен. Вызывать не из UI-потока. */
    fun findNewer(ctx: Context, prefs: Prefs): Found? {
        if (!prefs.configured) return null
        val (v, size) = ApiClient(prefs).latestApk() ?: return null
        prefs.updLastCheck = System.currentTimeMillis()
        return if (isNewer(v, BuildConfig.VERSION_NAME)) Found(v, size) else null
    }

    fun snoozed(prefs: Prefs, version: String) =
        prefs.updSnoozeVer == version && System.currentTimeMillis() < prefs.updSnoozeUntil

    fun snooze(prefs: Prefs, version: String) {
        prefs.updSnoozeVer = version
        prefs.updSnoozeUntil = System.currentTimeMillis() + DAY
    }

    /** Раз в сутки: фоновая проверка. Если есть новое и не отложено — уведомление, которое открывает приложение. */
    fun backgroundCheck(ctx: Context, prefs: Prefs) {
        if (!prefs.configured) return
        if (System.currentTimeMillis() - prefs.updLastCheck < DAY) return
        thread {
            val f = runCatching { findNewer(ctx, prefs) }.getOrNull()
            if (f == null) {
                // сеть не ответила — попробуем через час, а не через сутки
                if (System.currentTimeMillis() - prefs.updLastCheck >= DAY) {
                    prefs.updLastCheck = System.currentTimeMillis() - DAY + 60 * 60 * 1000L
                }
                return@thread
            }
            if (snoozed(prefs, f.version)) return@thread
            snooze(prefs, f.version) // уведомление — раз в сутки, не чаще
            runCatching { notify(ctx, f.version) }
        }
    }

    private fun notify(ctx: Context, version: String) {
        val nm = ctx.getSystemService(NotificationManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            nm.createNotificationChannel(
                NotificationChannel(CHANNEL, ctx.getString(R.string.upd_channel), NotificationManager.IMPORTANCE_LOW))
        }
        val open = PendingIntent.getActivity(
            ctx, 3,
            Intent(ctx, MainActivity::class.java).putExtra(EXTRA_UPDATE, true)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = Notification.Builder(ctx, CHANNEL)
            .setSmallIcon(R.drawable.ic_mic)
            .setContentTitle(ctx.getString(R.string.upd_notif_title, version))
            .setContentText(ctx.getString(R.string.upd_notif_text))
            .setContentIntent(open)
            .setAutoCancel(true)
            .build()
        nm.notify(2, n)
    }

    /** Диалог «Вышло обновление X.XX. Обновить?» */
    fun showDialog(act: Activity, prefs: Prefs, f: Found) {
        if (act.isFinishing) return
        MaterialAlertDialogBuilder(act)
            .setTitle(act.getString(R.string.upd_dialog_title, f.version))
            .setMessage(R.string.upd_dialog_text)
            .setPositiveButton(R.string.upd_do) { _, _ -> startUpdate(act, prefs, f) }
            .setNegativeButton(R.string.upd_later) { _, _ -> snooze(prefs, f.version) }
            .setOnCancelListener { snooze(prefs, f.version) }
            .show()
    }

    /** Права на установку → скачивание → установщик. */
    private fun startUpdate(act: Activity, prefs: Prefs, f: Found) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !act.packageManager.canRequestPackageInstalls()) {
            MaterialAlertDialogBuilder(act)
                .setTitle(R.string.upd_perm_title)
                .setMessage(R.string.upd_perm_text)
                .setPositiveButton(R.string.upd_perm_open) { _, _ ->
                    act.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:" + act.packageName)))
                }
                .setNegativeButton(R.string.upd_later, null)
                .show()
            return
        }
        val dir = File(act.cacheDir, "updates").apply { mkdirs() }
        dir.listFiles()?.forEach { it.delete() }
        val dest = File(dir, "VoiceType-v${f.version}.apk")
        val msg = android.widget.TextView(act).apply {
            text = act.getString(R.string.upd_downloading, 0); setPadding(64, 40, 64, 16); textSize = 16f
        }
        val dlg = MaterialAlertDialogBuilder(act).setView(msg).setCancelable(false).show()
        thread {
            val r = runCatching {
                ApiClient(prefs, act.getString(R.string.logged_out)).downloadApk(dest, f.size) { pct ->
                    act.runOnUiThread { msg.text = act.getString(R.string.upd_downloading, pct) }
                }
            }
            act.runOnUiThread {
                runCatching { dlg.dismiss() }
                r.onSuccess { install(act, dest) }
                    .onFailure { android.widget.Toast.makeText(act, act.getString(R.string.upd_failed), android.widget.Toast.LENGTH_LONG).show() }
            }
        }
    }

    private fun install(act: Activity, apk: File) {
        val uri = FileProvider.getUriForFile(act, act.packageName + ".fileprovider", apk)
        val i = Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        runCatching { act.startActivity(i) }.onFailure {
            android.widget.Toast.makeText(act, act.getString(R.string.upd_failed), android.widget.Toast.LENGTH_LONG).show()
        }
    }

    /**
     * Проверка с экрана. manual=true — отвечает всегда («последняя версия» / ошибка) и не смотрит на «Позже».
     */
    fun checkFromUi(act: Activity, prefs: Prefs, manual: Boolean) {
        if (!prefs.configured) {
            if (manual) android.widget.Toast.makeText(act, R.string.need_login_first, android.widget.Toast.LENGTH_SHORT).show()
            return
        }
        thread {
            val r = runCatching { findNewer(act, prefs) }
            act.runOnUiThread {
                if (act.isFinishing) return@runOnUiThread
                r.onSuccess { f ->
                    when {
                        f != null && (manual || !snoozed(prefs, f.version)) -> showDialog(act, prefs, f)
                        f == null && manual -> android.widget.Toast.makeText(
                            act, act.getString(R.string.upd_latest, BuildConfig.VERSION_NAME),
                            android.widget.Toast.LENGTH_LONG).show()
                    }
                }.onFailure {
                    if (manual) android.widget.Toast.makeText(act, R.string.upd_check_failed, android.widget.Toast.LENGTH_LONG).show()
                }
            }
        }
    }
}
