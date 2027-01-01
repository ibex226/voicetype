package io.github.ibex226.voicetype

import android.app.Application
import android.os.Build
import java.io.File
import java.io.PrintWriter
import java.io.StringWriter
import java.net.HttpURLConnection
import java.net.URL
import kotlin.concurrent.thread

/**
 * Ловит падения приложения и сохраняет их в файл, а при следующем запуске отправляет
 * на сервер. Без этого о сбое известно только то, что он был: пользователь видит
 * «произошёл сбой», а причина остаётся на его телефоне.
 */
class VoiceTypeApp : Application() {

    override fun onCreate() {
        super.onCreate()
        val previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { t, e ->
            runCatching { save(t, e) }
            previous?.uncaughtException(t, e)
        }
        sendSaved()
    }

    private fun crashFile() = File(filesDir, "last_crash.txt")

    private fun save(t: Thread, e: Throwable) {
        val sw = StringWriter()
        e.printStackTrace(PrintWriter(sw))
        val info = buildString {
            append("version=").append(
                runCatching { packageManager.getPackageInfo(packageName, 0).versionName }
                    .getOrDefault("?")).append('\n')
            append("device=").append(Build.MANUFACTURER).append(' ').append(Build.MODEL)
                .append(" android=").append(Build.VERSION.SDK_INT).append('\n')
            append("thread=").append(t.name).append('\n')
            append(sw.toString())
        }
        crashFile().writeText(info)
    }

    /** Отчёт уходит при следующем запуске: в момент падения сеть уже не дождаться. */
    private fun sendSaved() {
        val f = crashFile()
        if (!f.exists()) return
        val prefs = Prefs(this)
        if (!prefs.configured) return
        thread {
            runCatching {
                val url = URL(prefs.serverUrl.trimEnd('/') + "/v1/crash")
                (url.openConnection() as HttpURLConnection).apply {
                    requestMethod = "POST"
                    connectTimeout = 5000
                    readTimeout = 5000
                    doOutput = true
                    setRequestProperty("Authorization", "Bearer " + prefs.token)
                    setRequestProperty("Content-Type", "text/plain; charset=utf-8")
                    outputStream.use { it.write(f.readText().toByteArray()) }
                    if (responseCode in 200..299) f.delete()
                    disconnect()
                }
            }
        }
    }
}
