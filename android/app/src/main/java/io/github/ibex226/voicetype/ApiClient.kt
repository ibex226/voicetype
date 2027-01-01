package io.github.ibex226.voicetype

import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.asRequestBody
import org.json.JSONObject
import java.io.File
import java.util.concurrent.TimeUnit

class ApiClient(private val prefs: Prefs, private val loggedOutText: String = "") {
    private val http = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(90, TimeUnit.SECONDS)
        .writeTimeout(60, TimeUnit.SECONDS)
        .build()

    /** Текст и пометка сервера «текста мало для такой длины» (с 30.11.2026). */
    data class Dictated(val text: String, val suspect: Boolean, val unclear: Boolean = false)

    /** Returns cleaned text. Throws on error. */
    fun dictate(audio: File, context: String): Dictated {
        val type = if (audio.extension.equals("aac", true)) "audio/aac" else "audio/mp4"
        val body = MultipartBody.Builder().setType(MultipartBody.FORM)
            .addFormDataPart("audio", audio.name, audio.asRequestBody(type.toMediaType()))
            .addFormDataPart("mode", prefs.mode)
            .addFormDataPart("lang", prefs.lang)
            .addFormDataPart("translate_to", prefs.translateTo)
            .addFormDataPart("context", context)
            // Версию шлём, чтобы в кабинете было видно, у кого что стоит: иначе на
            // вопрос «а это уже исправлено в моей сборке?» ответить нечем.
            .addFormDataPart("client", "android " + BuildConfig.VERSION_NAME)
            .build()
        val req = Request.Builder()
            .url(prefs.serverUrl + "/v1/dictate")
            .header("Authorization", "Bearer " + prefs.token)
            .post(body)
            .build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (r.code == 401 || r.code == 403) {
                prefs.token = ""
                throw LoggedOut(loggedOutText.ifBlank { "Signed out" })
            }
            if (!r.isSuccessful) {
                // сервер объясняет отказ по-человечески: лимит, токен, язык
                val detail = runCatching { JSONObject(s).optString("detail") }.getOrNull()
                throw RuntimeException(
                    if (!detail.isNullOrBlank()) detail else "HTTP ${r.code}: ${s.take(200)}")
            }
            val j = JSONObject(s)
            return Dictated(j.optString("text", "").trim(), j.optBoolean("suspect", false),
                j.optBoolean("unclear", false))
        }
    }

    /** Ошибка входа с подробностями: сколько попыток осталось и нужна ли капча. */
    /** Токен устройства больше не принимают: сменили пароль или отозвали устройство. */
    class LoggedOut(message: String) : RuntimeException(message)

    class LoginError(
        message: String,
        val left: Int,
        val locked: Boolean,
        val captchaId: String?,
        val captchaQuestion: String?,
    ) : RuntimeException(message)

    /** Логин и пароль меняем на токен устройства: пароль на телефоне не остаётся. */
    fun login(
        username: String,
        password: String,
        device: String,
        captchaId: String = "",
        captchaAnswer: String = "",
    ): Pair<String, String> {
        val payload = JSONObject()
            .put("username", username)
            .put("password", password)
            .put("device", device)
            // Род устройства: сервер считает лимит отдельно для телефонов и компьютеров.
            .put("kind", "android")
            .put("captcha_id", captchaId)
            .put("captcha_answer", captchaAnswer)
            .toString()
        val req = Request.Builder()
            .url(prefs.serverUrl + "/v1/login")
            .post(payload.toRequestBody("application/json".toMediaType()))
            .build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (r.code == 401) {
                val d = JSONObject(s).optJSONObject("detail")
                val cap = d?.optJSONObject("captcha")
                throw LoginError(
                    d?.optString("message") ?: "Неверный логин или пароль",
                    d?.optInt("left", 0) ?: 0,
                    d?.optBoolean("locked", false) ?: false,
                    cap?.optString("id"),
                    cap?.optString("question"),
                )
            }
            // 409 — устройств уже пять. Сервер объясняет словами, какие заняли место;
            // показываем это человеку, а не «HTTP 409».
            if (r.code == 409) {
                val d = JSONObject(s).optJSONObject("detail")
                throw RuntimeException(d?.optString("message")
                    ?: "Слишком много устройств — уберите лишние в кабинете")
            }
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}: ${s.take(200)}")
            val j = JSONObject(s)
            return j.getString("token") to j.optString("user", username)
        }
    }

    fun me(): String {
        val req = Request.Builder()
            .url(prefs.serverUrl + "/v1/me")
            .header("Authorization", "Bearer " + prefs.token)
            .get().build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}: ${s.take(200)}")
            return JSONObject(s).optString("user", "")
        }
    }

    /** Остаток недельного лимита: (осталось, лимит, предупреждать) в секундах. */
    fun quota(): Triple<Int, Int, Boolean> {
        val req = Request.Builder()
            .url(prefs.serverUrl + "/v1/quota")
            .header("Authorization", "Bearer " + prefs.token)
            .get().build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (r.code == 401 || r.code == 403) {
                prefs.token = ""
                throw LoggedOut(loggedOutText.ifBlank { "Signed out" })
            }
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}")
            val j = JSONObject(s)
            if (j.optBoolean("unlimited", false)) return Triple(-1, -1, false)
            return Triple(j.optInt("left_sec", 0), j.optInt("limit_sec", 0),
                j.optBoolean("warn", false))
        }
    }

    /**
     * Работает ли сервер прямо сейчас. Во время обновления он честно говорит
     * «я на паузе» — лучше показать это человеку до диктовки, чем после.
     * Токен не нужен: ответ одинаков для всех и ничего не раскрывает.
     */
    /** «Сообщить о проблеме»: слова человека, сведения об устройстве и последнее падение. */
    fun report(text: String, extra: String): Result<Int> = runCatching {
        val json = org.json.JSONObject()
            .put("text", text)
            .put("log", extra)
            .put("device", android.os.Build.MODEL ?: "")   // в обращении модель нужна: без неё сбой не разобрать
            .put("version", "android " + BuildConfig.VERSION_NAME)
        val req = Request.Builder()
            .url(prefs.serverUrl.trimEnd('/') + "/v1/report?source=android")
            .header("Authorization", "Bearer " + prefs.token)
            .post(json.toString().toRequestBody("application/json".toMediaType()))
            .build()
        http.newCall(req).execute().use { r ->
            val body = r.body?.string() ?: ""
            if (!r.isSuccessful) error("сервер вернул ${r.code}")
            JSONObject(body).optInt("case", 0)
        }
    }

    fun status(): Pair<Boolean, String> {
        val req = Request.Builder().url(prefs.serverUrl + "/v1/status").get().build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (!r.isSuccessful) return false to ""
            val j = JSONObject(s)
            return j.optBoolean("paused", false) to j.optString("message", "")
        }
    }

    fun health(): String {
        val req = Request.Builder().url(prefs.serverUrl + "/health").get().build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}: ${s.take(200)}")
            return s
        }
    }

    /** Версия и размер последней сборки Android на сервере (GET /v1/app). null — не выложена. */
    fun latestApk(): Pair<String, Long>? {
        val req = Request.Builder().url(prefs.serverUrl + "/v1/app")
            .header("Authorization", "Bearer " + prefs.token).get().build()
        http.newCall(req).execute().use { r ->
            val s = r.body?.string() ?: ""
            if (r.code == 401 || r.code == 403) {
                prefs.token = ""
                throw LoggedOut(loggedOutText.ifBlank { "Signed out" })
            }
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}")
            val a = JSONObject(s).optJSONObject("android") ?: return null
            val v = a.optString("version", "")
            if (v.isBlank()) return null
            return v to a.optLong("size", 0L)
        }
    }

    /** Скачивает APK в файл; onProgress — доля 0..100. Пишет во временный файл, потом переименовывает. */
    fun downloadApk(dest: File, expectedSize: Long, onProgress: (Int) -> Unit) {
        val client = http.newBuilder().readTimeout(120, TimeUnit.SECONDS).build()
        val req = Request.Builder().url(prefs.serverUrl + "/download/android")
            .header("Authorization", "Bearer " + prefs.token).get().build()
        client.newCall(req).execute().use { r ->
            if (r.code == 401 || r.code == 403) {
                prefs.token = ""
                throw LoggedOut(loggedOutText.ifBlank { "Signed out" })
            }
            if (!r.isSuccessful) throw RuntimeException("HTTP ${r.code}")
            val body = r.body ?: throw RuntimeException("empty")
            val total = if (body.contentLength() > 0) body.contentLength() else expectedSize
            val tmp = File(dest.parentFile, dest.name + ".part")
            var done = 0L
            var last = -1
            body.byteStream().use { input ->
                tmp.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        out.write(buf, 0, n)
                        done += n
                        if (total > 0) {
                            val pct = (done * 100 / total).toInt().coerceIn(0, 100)
                            if (pct != last) { last = pct; onProgress(pct) }
                        }
                    }
                }
            }
            if (done < 100_000 || (total > 0 && done != total)) {
                tmp.delete()
                throw RuntimeException("incomplete download")
            }
            dest.delete()
            if (!tmp.renameTo(dest)) throw RuntimeException("rename failed")
        }
    }
}
