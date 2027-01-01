package io.github.ibex226.voicetype

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.PixelFormat
import android.media.MediaRecorder
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.provider.Settings
import android.os.VibrationEffect
import android.os.Vibrator
import android.view.Gravity
import android.view.LayoutInflater
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.Toast
import java.io.File
import kotlin.concurrent.thread
import kotlin.math.abs

/**
 * Floating microphone bubble. Tap = start recording, tap again = stop and send.
 * Drag to move. Runs as a foreground service so Android keeps it alive.
 */
class OverlayService : Service() {

    companion object {
        const val ACTION_STOP = "io.github.ibex226.voicetype.STOP"
        /** Перерисовать кнопку — например, когда в настройках сменили её размер. */
        const val ACTION_RELOAD = "io.github.ibex226.voicetype.RELOAD"
        /** Предупреждать миганием за столько секунд до автостопа. */
        const val BLINK_FROM = 10
        const val BLINK_RED_FROM = 5
        /** Последние секунды отбиваем вибрацией — по одной на секунду. */
        const val PULSE_LAST = 2
        /** Долгим считаем нажатие дольше этого. */
        /** Через столько удержания кнопки начинается запись «пока держу». */
        const val HOLD_START_MS = 350L
        /** Отпустили раньше — это было не удержание, а нажатие: запись продолжается до следующего. */
        const val HOLD_MIN_MS = 1_000L
        /** Столько кнопка показывает вид «вставить» — дальше снова диктовка. */
        const val PASTE_HINT_MS = 2_500L
        /** А сам текст держим дольше: вставить его можно долгим нажатием. */
        const val KEEP_PENDING_MS = 180_000L
        @Volatile var running = false
    }

    private lateinit var wm: WindowManager
    private lateinit var prefs: Prefs
    private lateinit var api: ApiClient
    private var bubble: View? = null
    private var params: WindowManager.LayoutParams? = null
    private val ui = Handler(Looper.getMainLooper())

    /**
     * IDLE — готов, REC — пишет, BUSY — распознаёт,
     * PASTE — текст готов, но в поле не встал: нажатие вставит его ещё раз,
     * WARN — выключена автовставка, нажатие ведёт в настройки Android.
     */
    /** RETRY — запись есть, отправить не вышло (нет сети, сервер не ответил): нажатие шлёт её снова. */
    private enum class State { IDLE, REC, BUSY, PASTE, WARN, RETRY }

    /** Очередь неотправленных записей: нет сети — копятся, вернулась — уходят сами. */
    private lateinit var outbox: Outbox
    private var flushing = false
    private var netCallback: android.net.ConnectivityManager.NetworkCallback? = null
    private var state = State.IDLE
    /** Текст, который не удалось вставить: ждёт нажатия на кнопку. */
    private var pending: String? = null
    /**
     * Сколько кнопка стоит в виде «вставить». Было 30 секунд, и она ощущалась
     * зависшей: человек хочет диктовать дальше, а нажатие вставляет прошлый текст.
     * Теперь это короткая подсказка «текст в буфере» — показали и вернулись
     * к диктовке. Спасательный путь остался на долгом нажатии: сам текст
     * держим ещё несколько минут.
     */
    private val dropPending = Runnable { if (state == State.PASTE) setState(State.IDLE) }
    private val forgetPending = Runnable { pending = null }
    private var recorder: MediaRecorder? = null
    private val mic by lazy { MicRoute(this) }
    private var audioFile: File? = null
    private var recStartedAt = 0L
    private var notification: Notification? = null
    private var blinkOn = false
    private var warned = false
    private var lastPulse = -1L
    private val autoStop = Runnable { if (state == State.REC) stopAndSend() }

    /** Тикает раз в полсекунды, пока идёт запись: обратный отсчёт до автостопа. */
    private val tick = object : Runnable {
        override fun run() {
            if (state != State.REC) return
            val left = prefs.maxSeconds - (System.currentTimeMillis() - recStartedAt) / 1000
            // За PULSE_LAST секунд до конца — по короткому толчку на каждую секунду.
            if (left in 1..PULSE_LAST.toLong() && left != lastPulse) {
                lastPulse = left
                vibrate(70)
            }
            when {
                left <= BLINK_RED_FROM -> {
                    if (!warned) {
                        warned = true
                        if (prefs.sounds) Sounds.warning()
                        vibrate(60)
                    }
                    blinkOn = !blinkOn
                    bubble?.setBackgroundResource(
                        if (blinkOn) R.drawable.bubble_bg_warn else R.drawable.bubble_bg_rec)
                    bubble?.alpha = if (blinkOn) 1f else 0.45f
                }
                left <= BLINK_FROM -> {
                    blinkOn = !blinkOn
                    bubble?.setBackgroundResource(R.drawable.bubble_bg_rec)
                    bubble?.alpha = if (blinkOn) 1f else 0.5f
                }
                else -> {
                    bubble?.alpha = 1f
                }
            }
            ui.postDelayed(this, 500)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        wm = getSystemService(WINDOW_SERVICE) as WindowManager
        prefs = Prefs(this)
        api = ApiClient(prefs, getString(R.string.logged_out))
        outbox = Outbox(File(filesDir, "outbox"))
        // Прошлый раз приложение или телефон упали посреди записи — звук остался
        // в папке recording. Кладём в очередь: уйдёт сам, как только будет сеть.
        val found = runCatching { outbox.recoverSpills() }.getOrDefault(0)
        if (found > 0) ui.post { toast(getString(R.string.toast_recovered, found)) }
        watchNetwork()
        // Сначала кнопка, потом уведомление: пока на экране нет нашего окна, Android 14
        // считает приложение фоновым и не даёт поднять сервис, связанный с микрофоном.
        addBubble()
        startForegroundWithNotification()
        running = true
        prefs.bubbleWanted = true
        InsertService.instance?.let { hookInsertService(it) }
        ui.post(watchdog)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            prefs.bubbleWanted = false
            stopSelf()
            return START_NOT_STICKY
        }
        if (intent?.action == ACTION_RELOAD) {
            val was = state
            bubble?.let { runCatching { wm.removeView(it) } }
            addBubble()
            setState(was)
        }
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        ui.removeCallbacks(watchdog)
        ui.removeCallbacks(dropPending)
        ui.removeCallbacks(forgetPending)
        InsertService.instance?.onFieldChanged = null
        netCallback?.let { runCatching { (getSystemService(Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager).unregisterNetworkCallback(it) } }
        cancelRecording()
        bubble?.let { runCatching { wm.removeView(it) } }
        bubble = null
        super.onDestroy()
    }

    // ------------------------------------------------------------ bubble
    private fun addBubble() {
        val v = LayoutInflater.from(this).inflate(R.layout.bubble, null)
        // Размер задаём кодом: на планшете 56 dp из разметки выглядят как точка.
        val side = (prefs.bubbleSize * resources.displayMetrics.density).toInt()
        v.findViewById<ImageView>(R.id.icon).layoutParams =
            FrameLayout.LayoutParams(side / 2, side / 2, Gravity.CENTER)
        val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O)
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
        else @Suppress("DEPRECATION") WindowManager.LayoutParams.TYPE_PHONE
        val p = WindowManager.LayoutParams(
            side,
            side,
            type,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
            PixelFormat.TRANSLUCENT
        )
        p.gravity = Gravity.TOP or Gravity.START
        p.x = prefs.bubbleX
        p.y = prefs.bubbleY

        // Два способа записи с одной кнопки, как в Wispr Flow:
        //   нажал — пишет, нажал ещё раз — закончил;
        //   держишь — пишет, пока держишь, отпустил — распознавание.
        // Отпустили меньше чем через секунду — считаем это нажатием, запись продолжается.
        var downX = 0f; var downY = 0f; var startX = 0; var startY = 0; var moved = false
        var downAt = 0L
        var holdRecording = false
        val holdStart = Runnable {
            if (moved || (state != State.IDLE && state != State.PASTE && state != State.RETRY)) return@Runnable
            if (state == State.PASTE) ui.removeCallbacks(dropPending)
            if (state == State.RETRY) dropFailed()
            holdRecording = true
            startRecording()
            if (state != State.REC) holdRecording = false   // микрофон не дали
        }
        v.setOnTouchListener { view, e ->
            when (e.action) {
                MotionEvent.ACTION_DOWN -> {
                    downX = e.rawX; downY = e.rawY; startX = p.x; startY = p.y; moved = false
                    downAt = System.currentTimeMillis()
                    holdRecording = false
                    ui.postDelayed(holdStart, HOLD_START_MS)
                    true
                }
                MotionEvent.ACTION_MOVE -> {
                    if (holdRecording) return@setOnTouchListener true   // палец дрожит — не таскаем
                    val dx = e.rawX - downX; val dy = e.rawY - downY
                    if (abs(dx) > 12 || abs(dy) > 12) { moved = true; ui.removeCallbacks(holdStart) }
                    if (moved) {
                        p.x = startX + dx.toInt(); p.y = startY + dy.toInt()
                        wm.updateViewLayout(view, p)
                    }
                    true
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    ui.removeCallbacks(holdStart)
                    when {
                        holdRecording -> {
                            holdRecording = false
                            view.performClick()
                            // Держали как следует — закончили. Коротко — запись остаётся
                            // включённой, закончит следующее нажатие.
                            if (System.currentTimeMillis() - downAt >= HOLD_MIN_MS) stopAndSend()
                        }
                        moved -> { prefs.bubbleX = p.x; prefs.bubbleY = p.y }
                        e.action == MotionEvent.ACTION_UP -> { view.performClick(); onTap() }
                    }
                    true
                }
                else -> false
            }
        }
        wm.addView(v, p)
        bubble = v
        params = p
    }

    private fun setState(s0: State) {
        val s = if (s0 == State.RETRY && outbox.isEmpty()) State.IDLE else s0
        state = s
        syncBadge()
        bubble?.setBackgroundResource(
            when (s) {
                State.IDLE -> R.drawable.bubble_bg
                State.REC -> R.drawable.bubble_bg_rec
                State.BUSY -> R.drawable.bubble_bg_busy
                State.PASTE -> R.drawable.bubble_bg_paste
                State.WARN -> R.drawable.bubble_bg_warn
                State.RETRY -> R.drawable.bubble_bg_retry
            }
        )
        bubble?.findViewById<ImageView>(R.id.icon)?.setImageResource(
            when (s) {
                State.PASTE -> R.drawable.ic_paste
                State.WARN -> R.drawable.ic_warn
                State.RETRY -> R.drawable.ic_retry
                else -> R.drawable.ic_mic
            }
        )
        bubble?.alpha = if (s == State.BUSY) 0.7f else 1f
        if (s != State.REC) blinkOn = false
        syncVisibility()
    }

    /**
     * Когда кнопка на экране — по настройке: вместе с клавиатурой (по умолчанию),
     * когда есть поле ввода, или всегда. Пока идёт запись или распознавание — не прячем,
     * иначе диктовка оборвётся вслепую. Предупреждение и готовый к вставке текст
     * тоже показываем всегда. Нет службы спецвозможностей — показываем: иначе
     * человеку нечем понять, что она выключена.
     */
    private fun syncVisibility() {
        val v = bubble ?: return
        val svc = InsertService.instance
        val show = when {
            state != State.IDLE -> true
            prefs.showMode == "always" -> true
            svc == null -> true
            prefs.showMode == "field" -> runCatching { svc.canDictateHere() }.getOrDefault(true)
            else -> runCatching { svc.keyboardOpenForText() }.getOrDefault(true)
        }
        v.visibility = if (show) View.VISIBLE else View.GONE
    }

    /** Автовставка отключилась (Android гасит её после обновления) — показываем это на кнопке. */
    private fun checkAccessibility() {
        if (state == State.REC || state == State.BUSY || state == State.PASTE) return
        val ok = InsertService.enabled
        if (!ok && state != State.WARN) setState(State.WARN)
        else if (ok && state == State.WARN) setState(State.IDLE)
        else syncVisibility()
    }

    // Сервер на паузе (идёт обновление). Спрашиваем раз в две минуты, а не перед
    // каждой диктовкой: лишний запрос перед записью добавлял бы задержку.
    private var paused = false
    private var pauseNote = ""
    private var nextStatusAt = 0L

    private val watchdog = object : Runnable {
        override fun run() {
            // Сторожевой таймер обязан пережить любую ошибку: если он упадёт,
            // приложение уйдёт в цикл падений при каждом запуске.
            runCatching { checkAccessibility() }
            runCatching {
                InsertService.instance?.let { if (it.onFieldChanged == null) hookInsertService(it) }
            }
            runCatching { checkPaused() }
            runCatching { Updater.backgroundCheck(this@OverlayService, prefs) }
            runCatching { if ((state == State.IDLE || state == State.RETRY) && !outbox.isEmpty() && online()) flushOutbox(byHand = false) }
            ui.postDelayed(this, 2500)
        }
    }

    private fun checkPaused() {
        if (!prefs.configured || System.currentTimeMillis() < nextStatusAt) return
        nextStatusAt = System.currentTimeMillis() + 120_000
        thread {
            val (p, note) = try { api.status() } catch (e: Exception) { return@thread }
            ui.post {
                val was = paused
                paused = p
                pauseNote = note
                if (paused && !was) toast(pauseText())
            }
        }
    }

    private fun pauseText() =
        pauseNote.ifBlank { getString(R.string.paused_title) + ". " + getString(R.string.paused_default) }

    private fun hookInsertService(svc: InsertService) {
        svc.onFieldChanged = { ui.post { if (state == State.IDLE) syncVisibility() } }
    }

    private fun onTap() {
        when (state) {
            State.IDLE -> startRecording()
            State.REC -> stopAndSend()
            State.BUSY -> toast(getString(R.string.toast_processing))
            State.PASTE -> retryInsert()
            State.WARN -> openAccessibilitySettings()
            State.RETRY -> resend()
        }
    }

    /** Повторная попытка вставить последний распознанный текст. */
    private fun retryInsert() {
        val text = pending ?: run { setState(State.IDLE); return }
        val svc = InsertService.instance
        if (svc == null) { setState(State.WARN); return }
        if (svc.insert(text) == InsertService.Result.OK) {
            ui.removeCallbacks(dropPending)
            ui.removeCallbacks(forgetPending)
            pending = null
            vibrate(20)
            setState(State.IDLE)
        } else {
            copyToClipboard(text)
            toast(getString(R.string.toast_paste_manually))
        }
    }

    private fun openAccessibilitySettings() {
        val i = Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            putExtra(":settings:fragment_args_key",
                ComponentName(this@OverlayService, InsertService::class.java).flattenToString())
        }
        if (runCatching { startActivity(i) }.isFailure) {
            runCatching {
                startActivity(Intent(this, MainActivity::class.java)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            }
        }
    }

    // ------------------------------------------------------------ recording
    private fun startRecording() {
        dropFailed()
        if (!prefs.configured) {
            toast(getString(R.string.toast_configure_first))
            return
        }
        // Дать записать, чтобы потом сказать «не принято», — обман. Говорим сразу.
        if (paused) { toast(pauseText()); return }
        // Сигнал даём до включения микрофона, иначе он попадает в саму запись
        // и Whisper начинает выдумывать по нему первое слово.
        // Наушники подключаем раньше сигнала: услышал сигнал — можно говорить.
        useMicrophoneType()
        mic.open(prefs.mic)
        if (mic.headsetMissing) toast(getString(R.string.toast_no_headset))
        if (prefs.sounds) Sounds.start()
        // Пишем в filesDir (кэш система может вычистить) и потоком AAC: m4a после
        // сбоя не читается, а этот файл дочитывается до последней секунды.
        val f = outbox.newSpill()
        val r = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) MediaRecorder(this)
        else @Suppress("DEPRECATION") MediaRecorder()
        try {
            r.setAudioSource(MediaRecorder.AudioSource.VOICE_RECOGNITION)
            r.setOutputFormat(MediaRecorder.OutputFormat.AAC_ADTS)
            r.setAudioEncoder(MediaRecorder.AudioEncoder.AAC)
            r.setAudioSamplingRate(16000)
            r.setAudioEncodingBitRate(48000)
            r.setAudioChannels(1)
            r.setOutputFile(f.absolutePath)
            r.prepare()
            mic.apply(r)
            r.start()
        } catch (e: Exception) {
            r.release()
            mic.close()
            f.delete()
            toast(getString(R.string.toast_mic_unavailable, e.message ?: ""))
            return
        }
        recorder = r
        audioFile = f
        InsertService.instance?.captureTarget()
        recStartedAt = System.currentTimeMillis()
        warned = false
        lastPulse = -1L
        vibrate(30)
        setState(State.REC)
        blinkOn = false
        ui.postDelayed(autoStop, prefs.maxSeconds * 1000L)
        ui.postDelayed(tick, 500)
    }

    private fun cancelRecording() {
        ui.removeCallbacks(autoStop)
        ui.removeCallbacks(tick)
        recorder?.let { runCatching { it.stop() }; it.release() }
        recorder = null
        mic.close()
        audioFile?.delete()
        audioFile = null
    }

    private fun stopAndSend() {
        ui.removeCallbacks(autoStop)
        ui.removeCallbacks(tick)
        val r = recorder ?: return
        val f = audioFile
        recorder = null
        audioFile = null
        val seconds = (System.currentTimeMillis() - recStartedAt) / 1000.0
        try { r.stop() } catch (_: Exception) { }
        r.release()
        mic.close()
        vibrateTwice()
        if (f == null || seconds < 0.5 || !f.exists()) {
            f?.delete()
            setState(State.IDLE)
            return
        }
        // Capture foreground app BEFORE the request (context for the LLM)
        val ctx = InsertService.instance?.foregroundApp() ?: ""
        send(f, ctx, seconds)
    }

    /**
     * Отправить запись на распознавание. Не вышло — запись НЕ удаляем: она остаётся
     * на телефоне, кнопка становится «повторить» (стрелка по кругу). Вышел человек
     * из лифта, появилась сеть — одно нажатие, и та же запись уходит снова.
     * Удаляем файл только после ответа сервера или когда начали новую запись.
     */
    private fun send(f: File, ctx: String, seconds: Double) {
        setState(State.BUSY)
        thread {
            try {
                val r = api.dictate(f, ctx)
                val text = r.text
                // Текст — в журнал ДО вставки: что бы ни случилось дальше, он есть.
                if (text.isNotBlank()) outbox.journal(text, seconds, ctx)
                val suspect = r.suspect || Outbox.tooShort(text, seconds)
                // Длинную или подозрительную держим неделю: можно распознать заново.
                if (seconds >= Outbox.LONG_SEC || suspect) runCatching { outbox.keep(f, ctx, move = true) }
                f.delete()
                ui.post {
                    if (text.isBlank() && !r.unclear && seconds >= Outbox.LONG_SEC) toast(getString(R.string.toast_empty_kept))
                    deliver(text, r.unclear)
                    if (suspect && text.isNotBlank()) toast(getString(R.string.toast_suspect))
                }
            } catch (e: ApiClient.LoggedOut) {
                // Запись не выбрасываем: войдёт человек снова — она уйдёт из очереди.
                ui.post {
                    runCatching { outbox.add(f, ctx) }
                    toast(getString(R.string.toast_logged_out))
                    setState(State.IDLE)
                }
            } catch (e: Exception) {
                ui.post {
                    if (prefs.sounds) Sounds.error()
                    // Запись — в очередь. Кнопка остаётся свободной: можно диктовать
                    // следующее, а эта уйдёт сама, как только появится сеть.
                    outbox.add(f, ctx)
                    toast(getString(R.string.toast_queued, outbox.size()))
                    setState(State.RETRY)
                    // Сервер ушёл на паузу между нашими опросами — узнаём сразу.
                    nextStatusAt = 0
                }
            }
        }
    }

    /**
     * Отправить всё из очереди, старые первыми. Тексты — в буфер и историю на сервере;
     * в поле не вставляем: человек давно не там, где диктовал, текст ушёл бы не туда.
     * После доставки кнопка на 2,5 с становится «вставить» — одно нажатие, и последний
     * текст встаёт туда, где курсор сейчас.
     */
    private fun flushOutbox(byHand: Boolean) {
        if (flushing) return
        val items = outbox.items()
        if (items.isEmpty()) { if (state == State.RETRY) setState(State.IDLE); return }
        flushing = true
        if (byHand) toast(getString(R.string.toast_sending))
        setState(State.BUSY)
        thread {
            var done = 0; var last: String? = null; var failed = false
            for (it in items) {
                try {
                    val sec = it.seconds
                    val r = api.dictate(it.file, it.context)
                    val text = r.text
                    if (text.isNotBlank()) outbox.journal(text, sec, it.context, "из очереди, записано " +
                        java.text.SimpleDateFormat("dd.MM HH:mm", java.util.Locale.ROOT).format(java.util.Date(it.createdAt)))
                    if (sec >= Outbox.LONG_SEC || r.suspect || Outbox.tooShort(text, sec))
                        runCatching { outbox.keep(it.file, it.context, move = true) }
                    outbox.remove(it)
                    if (text.isNotBlank()) { last = text; done++ }
                } catch (e: ApiClient.LoggedOut) {
                    failed = true; break          // вышли из аккаунта — записи ждут входа
                } catch (e: Exception) {
                    failed = true; break          // сеть снова пропала — остальное подождёт
                }
            }
            ui.post {
                flushing = false
                if (last != null) {
                    copyToClipboard(last)
                    if (prefs.sounds) Sounds.done()
                    toast(getString(R.string.toast_queue_done, done))
                    pending = last
                    setState(State.PASTE)
                    ui.removeCallbacks(dropPending); ui.removeCallbacks(forgetPending)
                    ui.postDelayed(dropPending, PASTE_HINT_MS); ui.postDelayed(forgetPending, KEEP_PENDING_MS)
                } else setState(if (failed || !outbox.isEmpty()) State.RETRY else State.IDLE)
                if (failed && byHand) { if (prefs.sounds) Sounds.error(); toast(getString(R.string.toast_queued, outbox.size())) }
            }
        }
    }

    /** Кнопка «повторить»: отправить очередь прямо сейчас, не дожидаясь сети. */
    private fun resend() { vibrate(20); flushOutbox(byHand = true) }

    /** Новая запись начинается — очередь не трогаем: она уйдёт сама. */
    private fun dropFailed() { }

    private fun online(): Boolean = runCatching {
        val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager
        val caps = cm.getNetworkCapabilities(cm.activeNetwork) ?: return false
        caps.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
            caps.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_VALIDATED)
    }.getOrDefault(false)

    /** Появилась сеть — очередь уходит сама. */
    private fun watchNetwork() {
        val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager
        val cb = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) {
                ui.postDelayed({ if (state == State.IDLE || state == State.RETRY) flushOutbox(byHand = false) }, 1500)
            }
        }
        runCatching { cm.registerDefaultNetworkCallback(cb); netCallback = cb }
    }

    /** Цифра на кнопке: сколько записей ждут отправки. */
    private fun syncBadge() {
        val b = bubble?.findViewById<android.widget.TextView>(R.id.badge) ?: return
        val n = outbox.size()
        b.text = n.toString()
        b.visibility = if (n > 0) View.VISIBLE else View.GONE
    }

    private fun deliver(text: String, unclear: Boolean = false) {
        setState(if (outbox.isEmpty()) State.IDLE else State.RETRY)
        if (text.isBlank()) {
            if (prefs.sounds) Sounds.error()
            toast(getString(if (unclear) R.string.toast_unclear else R.string.toast_nothing))
            return
        }
        if (prefs.sounds) Sounds.done()
        val svc = InsertService.instance
        if (svc == null) {
            copyToClipboard(text)
            toast(getString(R.string.toast_copied))
            return
        }
        // Сразу после нажатия на кнопку фокус в поле иногда возвращается не мгновенно —
        // даём второй заход через четверть секунды, прежде чем сдаться и класть в буфер.
        val first = svc.insert(text)
        if (first == InsertService.Result.NO_FIELD) {
            ui.postDelayed({ report(svc.insert(text), text) }, 250)
        } else report(first, text)
    }

    private fun report(r: InsertService.Result, text: String) {
        if (r == InsertService.Result.OK) return
        // Текст никуда не делся: он в буфере, а кнопка превращается в «вставить»,
        // чтобы не лезть за ним в клавиатуру руками.
        copyToClipboard(text)
        pending = text
        setState(State.PASTE)
        ui.removeCallbacks(dropPending)
        ui.removeCallbacks(forgetPending)
        ui.postDelayed(dropPending, PASTE_HINT_MS)
        ui.postDelayed(forgetPending, KEEP_PENDING_MS)
        toast(getString(
            if (r == InsertService.Result.REFUSED) R.string.toast_paste_manually
            else R.string.toast_tap_to_paste))
    }

    // ------------------------------------------------------------ misc
    private fun copyToClipboard(text: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        cm.setPrimaryClip(ClipData.newPlainText("VoiceType", text))
    }

    private fun toast(msg: String) = Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()

    private fun vibrate(ms: Long) {
        val v = getSystemService(VIBRATOR_SERVICE) as? Vibrator ?: return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O)
            v.vibrate(VibrationEffect.createOneShot(ms, VibrationEffect.DEFAULT_AMPLITUDE))
        else @Suppress("DEPRECATION") v.vibrate(ms)
    }

    /** Два коротких толчка — запись закончена. */
    private fun vibrateTwice() {
        val v = getSystemService(VIBRATOR_SERVICE) as? Vibrator ?: return
        val pattern = longArrayOf(0, 40, 110, 40)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O)
            v.vibrate(VibrationEffect.createWaveform(pattern, -1))
        else @Suppress("DEPRECATION") v.vibrate(pattern, -1)
    }

    private fun startForegroundWithNotification() {
        val chId = "voicetype"
        val nm = getSystemService(NotificationManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            nm.createNotificationChannel(
                NotificationChannel(chId, "VoiceType", NotificationManager.IMPORTANCE_MIN)
            )
        }
        val stop = PendingIntent.getService(
            this, 1, Intent(this, OverlayService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE
        )
        val open = PendingIntent.getActivity(
            this, 2, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE
        )
        val n = Notification.Builder(this, chId)
            .setSmallIcon(R.drawable.ic_mic)
            .setContentTitle(getString(R.string.notif_active))
            .setContentText(getString(R.string.notif_text))
            .setContentIntent(open)
            .addAction(Notification.Action.Builder(null, getString(R.string.notif_hide), stop).build())
            .setOngoing(true)
            .build()
        notification = n
        // На Android 14+ объявляемся «служебным» сервисом: тип с микрофоном система
        // разрешает только когда приложение на виду, и запуск после обновления падал.
        val type = when {
            Build.VERSION.SDK_INT >= 34 -> ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q -> ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
            else -> 0
        }
        val started = runCatching {
            // Трёхаргументный вызов есть только с Android 10 — проверка прямо здесь,
            // чтобы это видел и lint, а не только мы.
            if (type != 0 && Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) startForeground(1, n, type)
            else startForeground(1, n)
        }.isSuccess
        // Не получилось с типом — пробуем совсем без него, лишь бы не падать.
        if (!started) runCatching { startForeground(1, n) }
    }

    /**
     * На время записи сервису нужен тип «микрофон». Делаем это в момент нажатия на
     * кнопку: наше окно на экране, и система такой переход разрешает. Если откажет —
     * запись всё равно пойдёт, пока приложение живо.
     */
    private fun useMicrophoneType() {
        if (Build.VERSION.SDK_INT < 34) return
        val n = notification ?: return
        runCatching {
            startForeground(1, n,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE or
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        }
    }
}
