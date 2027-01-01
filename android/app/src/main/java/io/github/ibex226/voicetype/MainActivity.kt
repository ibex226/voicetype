package io.github.ibex226.voicetype

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.View
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import kotlin.concurrent.thread
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.os.LocaleListCompat
import com.google.android.material.button.MaterialButton
import com.google.android.material.chip.ChipGroup

/** Главный экран: состояние, кнопка диктовки, отчёт, вход в настройки. */
class MainActivity : AppCompatActivity() {

    private lateinit var prefs: Prefs
    private lateinit var toggle: MaterialButton

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        prefs = Prefs(this)

        findViewById<View>(R.id.menuBtn).setOnClickListener { openSettings() }
        findViewById<MaterialButton>(R.id.openSettings).setOnClickListener { openSettings() }

        findViewById<MaterialButton>(R.id.usageTab).setOnClickListener {
            if (!prefs.configured) {
                Toast.makeText(this, R.string.need_login_first, Toast.LENGTH_SHORT).show()
                openSettings()
            } else {
                startActivity(Intent(this, UsageActivity::class.java))
            }
        }

        findViewById<MaterialButton>(R.id.textsLog).setOnClickListener { showTexts() }
        findViewById<MaterialButton>(R.id.checkUpdate).setOnClickListener {
            Updater.checkFromUi(this, prefs, manual = true)
        }

        toggle = findViewById(R.id.toggleBubble)
        toggle.setOnClickListener {
            if (OverlayService.running) {
                startService(Intent(this, OverlayService::class.java)
                    .setAction(OverlayService.ACTION_STOP))
                toggle.postDelayed({ refresh() }, 300)
            } else {
                if (!prefs.configured) {
                    Toast.makeText(this, R.string.need_login_first, Toast.LENGTH_SHORT).show()
                    openSettings()
                    return@setOnClickListener
                }
                if (!hasMic()) {
                    ActivityCompat.requestPermissions(
                        this, arrayOf(Manifest.permission.RECORD_AUDIO), 10)
                    return@setOnClickListener
                }
                if (!Settings.canDrawOverlays(this)) {
                    startActivity(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                        Uri.parse("package:$packageName")))
                    return@setOnClickListener
                }
                if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(
                        this, Manifest.permission.POST_NOTIFICATIONS)
                    != PackageManager.PERMISSION_GRANTED) {
                    ActivityCompat.requestPermissions(
                        this, arrayOf(Manifest.permission.POST_NOTIFICATIONS), 11)
                }
                ContextCompat.startForegroundService(
                    this, Intent(this, OverlayService::class.java))
                toggle.postDelayed({ refresh() }, 300)
            }
        }

        findViewById<View>(R.id.accessWarn).setOnClickListener { AccessHelp.dialog(this) }

        setupLanguageButtons()
        showVersion()
        applySetupLink(intent)
        // При запуске приложения (не при повороте экрана) тихо смотрим, нет ли обновления.
        if (savedInstanceState == null)
            Updater.checkFromUi(this, prefs, manual = intent?.getBooleanExtra(Updater.EXTRA_UPDATE, false) == true)
    }

    /** Версия сборки внизу экрана — чтобы видеть, что именно установлено. */
    private fun showVersion() {
        val pi = packageManager.getPackageInfo(packageName, 0)
        val code = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) pi.longVersionCode
        else @Suppress("DEPRECATION") pi.versionCode.toLong()
        findViewById<TextView>(R.id.versionLine).text =
            getString(R.string.version_fmt, pi.versionName, code)
    }

    /** Язык приложения: русский по умолчанию, плюс английский и турецкий. */
    private fun setupLanguageButtons() {
        val ids = mapOf(R.id.uiRu to "ru", R.id.uiEn to "en", R.id.uiTr to "tr")
        val group = findViewById<ChipGroup>(R.id.uiLangGroup)
        val current = AppCompatDelegate.getApplicationLocales().toLanguageTags()
            .take(2).ifBlank { prefs.uiLang }
        ids.entries.firstOrNull { it.value == current }?.let { group.check(it.key) }
        group.setOnCheckedStateChangeListener { _, checked ->
            val lang = ids[checked.firstOrNull()] ?: return@setOnCheckedStateChangeListener
            if (lang == prefs.uiLang &&
                AppCompatDelegate.getApplicationLocales().toLanguageTags().startsWith(lang)) return@setOnCheckedStateChangeListener
            prefs.uiLang = lang
            AppCompatDelegate.setApplicationLocales(LocaleListCompat.forLanguageTags(lang))
        }
    }

    override fun onResume() {
        super.onResume()
        refresh()
        refreshPaused()
    }

    /**
     * Сервер может стоять на паузе, пока идёт обновление. Показываем это на видном
     * месте: иначе человек жмёт диктовку, ничего не происходит, и он решает,
     * что сломался телефон.
     */
    private fun refreshPaused() {
        if (!prefs.configured) return
        thread {
            val (paused, note) = try {
                ApiClient(prefs, getString(R.string.logged_out)).status()
            } catch (e: Exception) {
                false to ""
            }
            runOnUiThread {
                findViewById<View>(R.id.pausedCard).visibility =
                    if (paused) View.VISIBLE else View.GONE
                if (paused && note.isNotBlank())
                    findViewById<TextView>(R.id.pausedText).text = note
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.getBooleanExtra(Updater.EXTRA_UPDATE, false))
            Updater.checkFromUi(this, prefs, manual = true)
        if (applySetupLink(intent)) {
            Toast.makeText(this, R.string.qr_saved, Toast.LENGTH_SHORT).show()
            refresh()
        }
    }

    /** voicetype://setup?url=...&token=... (QR-код). true, если настройки изменились. */
    private fun applySetupLink(intent: Intent?): Boolean {
        val data = intent?.data ?: return false
        if (data.scheme != "voicetype" || data.host != "setup") return false
        val u = data.getQueryParameter("url") ?: return false
        val t = data.getQueryParameter("token") ?: return false
        prefs.serverUrl = u
        prefs.token = t
        return true
    }

    private fun openSettings() = startActivity(Intent(this, SettingsActivity::class.java))

    private fun hasMic() = ContextCompat.checkSelfPermission(
        this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    /** Остаток недельного лимита — с сервера, показываем прямо на карточке. */
    private fun refreshQuota() {
        if (!prefs.configured) return
        thread {
            val line = try {
                val (left, limit, warn) = ApiClient(prefs, getString(R.string.logged_out)).quota()
                when {
                    left < 0 -> getString(R.string.quota_unlimited)
                    left <= 0 -> getString(R.string.quota_over)
                    warn -> getString(R.string.quota_warn, fmt(left), fmt(limit))
                    else -> getString(R.string.quota_left, fmt(left), fmt(limit))
                }
            } catch (e: ApiClient.LoggedOut) {
                runOnUiThread { refresh() }
                getString(R.string.logged_out_line)
            } catch (e: Exception) {
                ""
            }
            runOnUiThread {
                val v = findViewById<TextView>(R.id.quotaLine)
                v.text = line
                v.visibility = if (line.isBlank()) View.GONE else View.VISIBLE
            }
        }
    }

    private fun fmt(sec: Int): String {
        val m = sec / 60
        val s = sec % 60
        return if (m > 0) getString(R.string.minutes_short, m) +
            (if (s > 0) " " + getString(R.string.seconds_short, s) else "")
        else getString(R.string.seconds_short, s)
    }

    private fun refresh() {
        val on = OverlayService.running
        toggle.setText(if (on) R.string.hide_bubble else R.string.show_bubble)
        findViewById<TextView>(R.id.stateLine).setText(
            if (on) R.string.bubble_on else R.string.bubble_off)
        findViewById<TextView>(R.id.serverLine).text =
            if (prefs.configured)
                (if (prefs.username.isNotBlank()) prefs.username + "  ·  " else "") +
                    prefs.serverUrl.removePrefix("https://") + "  ·  " + langLabel()
            else getString(R.string.not_logged_in)
        // Android гасит сервис спецвозможностей при каждом обновлении APK, и текст
        // начинает молча уходить в буфер. Предупреждаем на видном месте.
        findViewById<View>(R.id.accessWarn).visibility =
            if (InsertService.enabled) View.GONE else View.VISIBLE
        findViewById<TextView>(R.id.permLine).text = listOf(
            getString(R.string.perm_mic) + " " + mark(hasMic()),
            getString(R.string.perm_overlay) + " " + mark(Settings.canDrawOverlays(this)),
            getString(R.string.perm_insert) + " " + mark(InsertService.enabled),
            getString(R.string.record_limit, prefs.maxSeconds),
        ).joinToString("\n")
        refreshQuota()
    }

    private fun langLabel() = getString(when (prefs.lang) {
        "ru" -> R.string.stt_ru
        "en" -> R.string.stt_en
        "tr" -> R.string.stt_tr
        else -> R.string.stt_auto
    })

    private fun mark(ok: Boolean) = if (ok) "✅" else "❌"

    override fun onRequestPermissionsResult(
        requestCode: Int, permissions: Array<out String>, grantResults: IntArray
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        refresh()
    }

    // ------------------------------------------------------------ журнал текстов
    /**
     * Все полученные тексты, свежие сверху (30.11.2026: текст длинной диктовки
     * пропал при вставке — теперь он всегда остаётся здесь). Отсюда же — повторное
     * распознавание последней длинной записи, если текст вышел куцым.
     */
    private fun showTexts() {
        val box = Outbox(java.io.File(filesDir, "outbox"))
        val text = box.journalTail().ifBlank { getString(R.string.texts_log_empty) }
        val view = android.widget.TextView(this).apply {
            setText(text); setTextIsSelectable(true); setPadding(48, 24, 48, 24); textSize = 15f
        }
        val scroll = android.widget.ScrollView(this).apply { addView(view) }
        val d = com.google.android.material.dialog.MaterialAlertDialogBuilder(this)
            .setTitle(R.string.texts_log)
            .setView(scroll)
            .setPositiveButton(android.R.string.ok, null)
        if (box.kept().isNotEmpty()) d.setNeutralButton(R.string.recognize_again) { _, _ -> recognizeAgain(box) }
        d.show()
    }

    private fun recognizeAgain(box: Outbox) {
        val it = box.kept().lastOrNull() ?: return
        if (!prefs.configured) { Toast.makeText(this, R.string.need_login_first, Toast.LENGTH_SHORT).show(); return }
        Toast.makeText(this, R.string.toast_sending, Toast.LENGTH_SHORT).show()
        val api = ApiClient(prefs, getString(R.string.logged_out))
        kotlin.concurrent.thread {
            val r = runCatching { api.dictate(it.file, it.context) }
            runOnUiThread {
                r.onSuccess { d ->
                    if (d.text.isBlank()) {
                        Toast.makeText(this, R.string.toast_nothing_recognized, Toast.LENGTH_LONG).show()
                        return@onSuccess
                    }
                    box.journal(d.text, it.seconds, it.context, "распознано заново")
                    val cm = getSystemService(CLIPBOARD_SERVICE) as android.content.ClipboardManager
                    cm.setPrimaryClip(android.content.ClipData.newPlainText("VoiceType", d.text))
                    Toast.makeText(this, getString(R.string.toast_recognized_again, d.text.length), Toast.LENGTH_LONG).show()
                }.onFailure { e ->
                    Toast.makeText(this, e.message ?: e.toString(), Toast.LENGTH_LONG).show()
                }
            }
        }
    }
}
