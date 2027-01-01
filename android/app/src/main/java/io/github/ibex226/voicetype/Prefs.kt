package io.github.ibex226.voicetype

import android.content.Context

class Prefs(ctx: Context) {
    private val sp = ctx.getSharedPreferences("voicetype", Context.MODE_PRIVATE)

    var serverUrl: String
        get() = sp.getString("server_url", "") ?: ""
        set(v) = sp.edit().putString("server_url", normalizeUrl(v)).apply()

    /**
     * Адрес вводят руками, поэтому чиним частые промахи: без схемы дописываем https,
     * а http меняем на https — сервер всё равно на нём, и незашифрованный адрес
     * приведёт только к лишнему перенаправлению. Локальные адреса не трогаем.
     */
    private fun normalizeUrl(raw: String): String {
        var v = raw.trim().trimEnd('/')
        if (v.isEmpty()) return ""
        val local = Regex("^(https?://)?(localhost|127\\.|10\\.|192\\.168\\.|172\\.(1[6-9]|2\\d|3[01])\\.)")
            .containsMatchIn(v)
        v = when {
            local -> if (v.startsWith("http")) v else "http://$v"
            v.startsWith("http://") -> "https://" + v.removePrefix("http://")
            v.startsWith("https://") -> v
            else -> "https://$v"
        }
        return v
    }

    var token: String
        get() = sp.getString("token", "") ?: ""
        set(v) = sp.edit().putString("token", v.trim()).apply()

    /** Под каким логином вошли — для показа на экране. */
    var username: String
        get() = sp.getString("username", "") ?: ""
        set(v) = sp.edit().putString("username", v.trim()).apply()

    /** clean | punct | raw */
    var mode: String
        get() = sp.getString("mode", "clean") ?: "clean"
        set(v) = sp.edit().putString("mode", v).apply()

    /** auto | ru | en | tr — язык распознавания. На «авто» Whisper иногда уходит в чужой язык. */
    /**
     * Название устройства для сервера: «Телефон 4F2A» / «Планшет 91C0», а не модель.
     * Номер — от модели и серийника, необратимо; хватает, чтобы отозвать нужный ключ.
     * Решение 26.09.2026 по итогам инвентаризации для страницы приватности.
     */
    fun deviceLabel(ctx: android.content.Context): String {
        val tablet = (ctx.resources.configuration.screenLayout and
            android.content.res.Configuration.SCREENLAYOUT_SIZE_MASK) >= android.content.res.Configuration.SCREENLAYOUT_SIZE_LARGE
        val kind = ctx.getString(if (tablet) R.string.device_tablet else R.string.device_phone)
        val seed = "voicetype:" + android.os.Build.MODEL + ":" + android.os.Build.FINGERPRINT
        val tag = runCatching {
            java.security.MessageDigest.getInstance("SHA-256").digest(seed.toByteArray())
                .take(2).joinToString("") { "%02X".format(it) }
        }.getOrDefault("")
        return if (tag.isEmpty()) kind else "$kind $tag"
    }

    var lang: String
        get() = sp.getString("lang", "ru") ?: "ru"
        set(v) = sp.edit().putString("lang", v).apply()

    /** Переводчик: пусто — выключен, иначе код языка, на который переводить. */
    var translateTo: String
        get() = sp.getString("translate_to", "") ?: ""
        set(v) = sp.edit().putString("translate_to", v).apply()

    /** auto | phone | headset — с какого микрофона писать. */
    var mic: String
        get() = sp.getString("mic", "auto") ?: "auto"
        set(v) = sp.edit().putString("mic", v).apply()

    /** Запись обрывается сама через столько секунд. */
    var maxSeconds: Int
        get() = sp.getInt("max_seconds", 60)
        set(v) = sp.edit().putInt("max_seconds", v).apply()

    /** Пользователь включал кнопку — поднимаем её после перезагрузки и обновления. */
    var bubbleWanted: Boolean
        get() = sp.getBoolean("bubble_wanted", false)
        set(v) = sp.edit().putBoolean("bubble_wanted", v).apply()

    /** Размер плавающей кнопки в dp: на планшете стандартные 56 слишком мелкие. */
    var bubbleSize: Int
        get() = sp.getInt("bubble_size", 56)
        set(v) = sp.edit().putInt("bubble_size", v).apply()

    /**
     * Когда показывать кнопку: keyboard — вместе с экранной клавиатурой (как в Wispr
     * Flow), field — когда на экране есть поле ввода, always — всегда.
     * По умолчанию — с клавиатурой: в Telegram поле ввода есть всегда, и кнопка
     * висела с первой секунды, мешая. Старая галочка
     * «только в поле ввода», если её выключали, переезжает в «всегда».
     */
    var showMode: String
        get() = sp.getString("show_mode", null)
            ?: if (sp.contains("follow_field") && !sp.getBoolean("follow_field", true)) "always" else "keyboard"
        set(v) = sp.edit().putString("show_mode", v).apply()

    var sounds: Boolean
        get() = sp.getBoolean("sounds", true)
        set(v) = sp.edit().putBoolean("sounds", v).apply()

    /** ru | en | tr — язык интерфейса. */
    var uiLang: String
        get() = sp.getString("ui_lang", "ru") ?: "ru"
        set(v) = sp.edit().putString("ui_lang", v).apply()

    var bubbleX: Int
        get() = sp.getInt("bubble_x", 0)
        set(v) = sp.edit().putInt("bubble_x", v).apply()

    var bubbleY: Int
        get() = sp.getInt("bubble_y", 300)
        set(v) = sp.edit().putInt("bubble_y", v).apply()

    /** Обновление: «Позже» для версии молчит сутки; фоновая проверка — раз в сутки. */
    var updSnoozeVer: String
        get() = sp.getString("upd_snooze_ver", "") ?: ""
        set(v) = sp.edit().putString("upd_snooze_ver", v).apply()

    var updSnoozeUntil: Long
        get() = sp.getLong("upd_snooze_until", 0L)
        set(v) = sp.edit().putLong("upd_snooze_until", v).apply()

    var updLastCheck: Long
        get() = sp.getLong("upd_last_check", 0L)
        set(v) = sp.edit().putLong("upd_last_check", v).apply()

    val configured get() = serverUrl.isNotBlank() && token.isNotBlank()
}
