package io.github.ibex226.voicetype

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.text.InputType
import android.widget.EditText
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import com.google.android.material.appbar.MaterialToolbar
import com.google.android.material.button.MaterialButton
import com.google.android.material.chip.ChipGroup
import com.google.android.material.materialswitch.MaterialSwitch
import com.google.android.material.textfield.TextInputEditText
import kotlin.concurrent.thread

/** Адрес, токен, язык, режим и лимит записи — всё, что не нужно на главном экране. */
class SettingsActivity : AppCompatActivity() {

    private lateinit var prefs: Prefs
    private lateinit var status: TextView

    private val langIds = mapOf(R.id.langRu to "ru", R.id.langEn to "en",
                                R.id.langTr to "tr", R.id.langAuto to "auto")
    private val showIds = mapOf(R.id.showKeyboard to "keyboard", R.id.showField to "field",
                                R.id.showAlways to "always")
    private val translateIds = mapOf(R.id.trOff to "", R.id.trRu to "ru",
                                     R.id.trEn to "en", R.id.trTr to "tr")
    private val micIds = mapOf(R.id.micAuto to "auto", R.id.micPhone to "phone",
                               R.id.micHeadset to "headset")
    private val modeIds = mapOf(R.id.modeClean to "clean", R.id.modePunct to "punct",
                                R.id.modeRaw to "raw")
    private val sizeIds = mapOf(R.id.size48 to 48, R.id.size56 to 56,
                                R.id.size72 to 72, R.id.size88 to 88)
    private val limitIds = mapOf(R.id.limit30 to 30, R.id.limit60 to 60,
                                 R.id.limit120 to 120, R.id.limit300 to 300)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_settings)
        prefs = Prefs(this)
        findViewById<MaterialToolbar>(R.id.toolbar).setNavigationOnClickListener { finish() }

        val url = findViewById<TextInputEditText>(R.id.serverUrl)
        val login = findViewById<TextInputEditText>(R.id.login)
        val password = findViewById<TextInputEditText>(R.id.password)
        status = findViewById(R.id.status)
        url.setText(prefs.serverUrl)
        login.setText(prefs.username)
        if (prefs.configured && prefs.username.isNotBlank())
            status.text = getString(R.string.signed_in, prefs.username)

        findViewById<MaterialButton>(R.id.reportBtn).setOnClickListener { askReport() }
        select(R.id.showGroup, showIds, prefs.showMode)
        listen(R.id.showGroup) { id ->
            showIds[id]?.let { prefs.showMode = it }
            // Кнопка на экране должна отреагировать сразу, а не через сторожевой таймер.
            sendBroadcast(Intent(OverlayService.ACTION_RELOAD).setPackage(packageName))
        }

        select(R.id.sizeGroup, sizeIds, prefs.bubbleSize)
        listen(R.id.sizeGroup) { id ->
            sizeIds[id]?.let {
                prefs.bubbleSize = it
                // Перерисовываем сразу, чтобы размер было видно, не перезапуская кнопку руками.
                if (OverlayService.running) {
                    startService(Intent(this, OverlayService::class.java)
                        .setAction(OverlayService.ACTION_RELOAD))
                }
            }
        }

        findViewById<MaterialButton>(R.id.batteryBtn).setOnClickListener { batteryHelp() }

        val sounds = findViewById<MaterialSwitch>(R.id.soundsSwitch)
        sounds.isChecked = prefs.sounds
        sounds.setOnCheckedChangeListener { _, on -> prefs.sounds = on }

        select(R.id.langGroup, langIds, prefs.lang)
        select(R.id.translateGroup, translateIds, prefs.translateTo)
        select(R.id.modeGroup, modeIds, prefs.mode)
        select(R.id.micGroup, micIds, prefs.mic)
        listen(R.id.micGroup) { id -> micIds[id]?.let { prefs.mic = it } }
        select(R.id.limitGroup, limitIds, prefs.maxSeconds)

        listen(R.id.langGroup) { id -> langIds[id]?.let { prefs.lang = it } }
        listen(R.id.translateGroup) { id -> translateIds[id]?.let { prefs.translateTo = it } }
        listen(R.id.modeGroup) { id -> modeIds[id]?.let { prefs.mode = it } }
        listen(R.id.limitGroup) { id -> limitIds[id]?.let { prefs.maxSeconds = it } }

        findViewById<MaterialButton>(R.id.save).setOnClickListener {
            prefs.serverUrl = url.text.toString()
            val user = login.text.toString().trim()
            val pass = password.text.toString()
            if (prefs.serverUrl.isBlank() || user.isBlank() || pass.isBlank()) {
                status.setText(R.string.fill_all)
                return@setOnClickListener
            }
            status.setText(R.string.signing_in)
            doLogin(user, pass, "", "") { password.setText("") }
        }
        findViewById<MaterialButton>(R.id.check).setOnClickListener {
            prefs.serverUrl = url.text.toString()
            url.setText(prefs.serverUrl)          // показываем адрес уже исправленным
            status.setText(R.string.checking)
            thread {
                val api = ApiClient(prefs, getString(R.string.logged_out))
                // Сначала сам сервер — этот запрос не требует входа. Раньше проверка
                // сразу лезла с токеном, и обычное «нужно войти» выглядело как поломка связи.
                val msg = try {
                    api.health()
                    when {
                        prefs.token.isBlank() -> getString(R.string.server_ok_no_login)
                        else -> try {
                            getString(R.string.server_ok_as, api.me())
                        } catch (e: Exception) {
                            prefs.token = ""
                            getString(R.string.server_ok_login_expired)
                        }
                    }
                } catch (e: Exception) {
                    getString(R.string.server_bad, e.message ?: "")
                }
                runOnUiThread { status.text = msg }
            }
        }

        findViewById<MaterialButton>(R.id.permMic).setOnClickListener {
            ActivityCompat.requestPermissions(this, arrayOf(Manifest.permission.RECORD_AUDIO), 10)
        }
        findViewById<MaterialButton>(R.id.permOverlay).setOnClickListener {
            startActivity(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                Uri.parse("package:$packageName")))
        }
        findViewById<MaterialButton>(R.id.permAccess).setOnClickListener {
            if (InsertService.enabled) AccessHelp.openAccessibility(this)
            else AccessHelp.dialog(this)
        }
    }

    /** Вход с поддержкой капчи: сервер просит её после двух промахов. */
    private fun doLogin(user: String, pass: String, capId: String, capAnswer: String,
                        onDone: () -> Unit) {
        thread {
            try {
                val (token, name) = ApiClient(prefs, getString(R.string.logged_out)).login(
                    user, pass, prefs.deviceLabel(this), capId, capAnswer)
                prefs.token = token
                prefs.username = name
                runOnUiThread {
                    onDone()
                    status.text = getString(R.string.signed_in, name)
                }
            } catch (e: ApiClient.LoginError) {
                runOnUiThread {
                    status.text = e.message + if (e.locked) "" else
                        "  " + getString(R.string.attempts_left, e.left)
                    if (e.captchaId != null && !e.locked) {
                        askCaptcha(e.captchaQuestion ?: "Проверка") { answer ->
                            status.setText(R.string.signing_in)
                            doLogin(user, pass, e.captchaId, answer, onDone)
                        }
                    }
                }
            } catch (e: Exception) {
                runOnUiThread { status.text = getString(R.string.sign_in_failed, e.message ?: "") }
            }
        }
    }

    private fun askCaptcha(question: String, onAnswer: (String) -> Unit) {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_NUMBER
            setPadding(48, 32, 48, 32)
        }
        androidx.appcompat.app.AlertDialog.Builder(this)
            .setTitle(R.string.captcha_title)
            .setMessage(question)
            .setView(input)
            .setPositiveButton(R.string.captcha_answer) { _, _ -> onAnswer(input.text.toString()) }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }

    /**
     * Прошивки Samsung, Xiaomi и прочих усыпляют фоновые приложения, и кнопка пропадает.
     * Шаги у каждого производителя свои — показываем те, что подходят этому телефону.
     */
    private fun batteryHelp() {
        val steps = when (Build.MANUFACTURER.lowercase()) {
            "samsung" -> R.string.battery_samsung
            "xiaomi", "redmi", "poco" -> R.string.battery_xiaomi
            "huawei", "honor" -> R.string.battery_huawei
            "oppo", "realme", "oneplus", "vivo" -> R.string.battery_bbk
            else -> R.string.battery_stock
        }
        androidx.appcompat.app.AlertDialog.Builder(this)
            .setTitle(R.string.battery_setup)
            .setMessage(getString(steps) + "\n\n" + getString(R.string.battery_common))
            .setPositiveButton(R.string.battery_open) { _, _ -> openBattery() }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }

    private fun openBattery() {
        val tries = listOf(
            Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS),
            Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")),
        )
        for (i in tries) if (runCatching { startActivity(i) }.isSuccess) return
    }

    override fun onResume() {
        super.onResume()
        findViewById<TextView>(R.id.micNow).setText(
            if (MicRoute(this).headsetConnected()) R.string.mic_headset_on else R.string.mic_headset_off)
        mark(R.id.permMic, getString(R.string.perm_mic_full), ContextCompat.checkSelfPermission(
            this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
        mark(R.id.permOverlay, getString(R.string.perm_overlay_full), Settings.canDrawOverlays(this))
        mark(R.id.permAccess, getString(R.string.perm_insert_full), InsertService.enabled)
    }

    /** Слова человека + сведения об устройстве и последнее падение уходят обращением. */
    private fun askReport() {
        if (!prefs.configured) { toast(getString(R.string.toast_configure_first)); return }
        val box = android.widget.EditText(this).apply {
            hint = getString(R.string.report_hint); minLines = 3; setPadding(48, 32, 48, 32)
        }
        com.google.android.material.dialog.MaterialAlertDialogBuilder(this)
            .setTitle(R.string.report_title)
            .setView(box)
            .setNegativeButton(android.R.string.cancel, null)
            .setPositiveButton(R.string.report_send) { _, _ ->
                val text = box.text.toString().trim()
                if (text.isEmpty()) { toast(getString(R.string.report_empty)); return@setPositiveButton }
                val extra = buildString {
                    append("model=").append(android.os.Build.MODEL).append(" android=").append(android.os.Build.VERSION.SDK_INT)
                    append(" version=").append(BuildConfig.VERSION_NAME).append('\n')
                    append("access=").append(InsertService.enabled).append(" showMode=").append(prefs.showMode)
                    append(" mic=").append(prefs.mic).append(" lang=").append(prefs.lang).append(" translate=").append(prefs.translateTo).append('\n')
                    val crash = java.io.File(filesDir, "last_crash.txt")
                    if (crash.exists()) append("\n=== последнее падение ===\n").append(crash.readText().take(8000))
                }
                Thread {
                    val r = ApiClient(prefs).report(text, extra)
                    runOnUiThread {
                        toast(r.fold({ getString(R.string.report_sent, it) },
                                     { getString(R.string.report_failed, it.message ?: "") }))
                    }
                }.start()
            }.show()
    }

    private fun toast(msg: String) = android.widget.Toast.makeText(this, msg, android.widget.Toast.LENGTH_LONG).show()

    private fun mark(id: Int, label: String, ok: Boolean) {
        findViewById<MaterialButton>(id).text = label + if (ok) "  ✅" else "  ❌"
    }

    private fun <T> select(groupId: Int, ids: Map<Int, T>, value: T) {
        ids.entries.firstOrNull { it.value == value }?.let {
            findViewById<ChipGroup>(groupId).check(it.key)
        }
    }

    private fun listen(groupId: Int, onPick: (Int) -> Unit) {
        findViewById<ChipGroup>(groupId)
            .setOnCheckedStateChangeListener { _, ids -> ids.firstOrNull()?.let(onPick) }
    }
}
