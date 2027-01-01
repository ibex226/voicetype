package io.github.ibex226.voicetype

import android.accessibilityservice.AccessibilityService
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.InputType
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityWindowInfo
import android.view.accessibility.AccessibilityNodeInfo

/**
 * Accessibility service that types the recognized text into whatever field has focus.
 * Falls back to clipboard if there is no editable focused field.
 */
class InsertService : AccessibilityService() {

    companion object {
        @Volatile
        var instance: InsertService? = null
        val enabled get() = instance != null
    }

    /** Чем закончилась вставка — от этого зависит, что показать пользователю. */
    enum class Result {
        /** Текст встал в поле, буфер обмена не тронут. */
        OK,
        /** Поля ввода на экране нет. */
        NO_FIELD,
        /** Поле есть, но приложение не приняло текст. Текст остался в буфере. */
        REFUSED,
    }

    /** Поле, в котором стоял курсор на момент начала записи. */
    private var target: AccessibilityNodeInfo? = null

    private val ui = Handler(Looper.getMainLooper())
    private var lastReported: Boolean? = null

    /** Кому сообщать, что поле ввода появилось или пропало (плавающей кнопке). */
    @Volatile
    /** Что-то изменилось: поле ввода появилось/пропало или клавиатура открылась/закрылась. */
    var onFieldChanged: ((Boolean) -> Unit)? = null
    private var lastKeyboard = false

    override fun onServiceConnected() {
        instance = this
    }

    override fun onDestroy() {
        instance = null
        target = null
        onFieldChanged = null
        ui.removeCallbacks(recheck)
        super.onDestroy()
    }

    /**
     * События сыплются пачками (фокус, текст, окна), поэтому не считаем состояние на
     * каждое, а откладываем проверку — так кнопка не мигает при открытии клавиатуры.
     */
    private val recheck = Runnable {
        val now = canDictateHere()
        val kb = keyboardVisible()
        if (now != lastReported || kb != lastKeyboard) {
            lastReported = now
            lastKeyboard = kb
            onFieldChanged?.invoke(now)
        }
    }

    /**
     * Открыта ли клавиатура над обычным текстовым полем. Клавиатура над полем пароля
     * или PIN — не в счёт: туда голосу не место.
     */
    fun keyboardOpenForText(): Boolean = runCatching {
        if (!keyboardVisible()) return@runCatching false
        val f = focusedInput()
        f == null || !isProtected(f)
    }.getOrDefault(false)

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        ui.removeCallbacks(recheck)
        ui.postDelayed(recheck, 120)
    }
    override fun onInterrupt() {}

    /**
     * Можно ли сейчас диктовать: на экране есть поле ввода с курсором, и это не поле
     * для пароля, PIN или номера. В такие поля не лезем намеренно — там голосу не место.
     */
    fun canDictateHere(): Boolean = runCatching { checkField() }.getOrDefault(false)

    private fun checkField(): Boolean {
        val focused = focusedInput()
        if (focused != null) {
            if (isProtected(focused)) return false
            if (focused.looksEditable()) return true
        }
        // Perplexity, ChatGPT, Claude и прочие приложения на React Native, Flutter и
        // веб-вьюхах часто не помечают своё поле как редактируемое. Но если открылась
        // экранная клавиатура — значит, человек куда-то печатает, и кнопка нужна.
        return keyboardVisible()
    }

    /** Узел с фокусом ввода — любой, даже если приложение не назвало его полем. */
    private fun focusedInput(): AccessibilityNodeInfo? = runCatching {
        rootInActiveWindow?.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)?.let { return@runCatching it }
        for (w in windows) {
            val r = w.root ?: continue
            r.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)?.let { return@runCatching it }
        }
        null
    }.getOrNull()

    /**
     * Поле ли это. Флагу `isEditable` верить нельзя: его не ставят ни веб-формы,
     * ни Flutter, ни часть приложений на React Native. Поэтому смотрим ещё на имя
     * класса и на то, умеет ли узел принимать текст и вставку.
     */
    private fun AccessibilityNodeInfo.looksEditable(): Boolean {
        if (isEditable) return true
        val cls = className?.toString() ?: ""
        if (cls.contains("EditText") || cls.contains("TextField") ||
            cls.contains("SearchView") || cls.contains("AutoComplete")) return true
        return runCatching {
            actionList.any {
                it.id == AccessibilityNodeInfo.ACTION_SET_TEXT ||
                it.id == AccessibilityNodeInfo.ACTION_PASTE
            }
        }.getOrDefault(false)
    }

    /** Открыта ли экранная клавиатура — по окну системного типа. */
    fun keyboardVisible(): Boolean =
        runCatching { windows.any { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD } }
            .getOrDefault(false)

    private fun isProtected(node: AccessibilityNodeInfo): Boolean {
        if (node.isPassword) return true
        val type = node.inputType
        when (type and InputType.TYPE_MASK_CLASS) {
            InputType.TYPE_CLASS_NUMBER, InputType.TYPE_CLASS_PHONE -> return true
        }
        return when (type and InputType.TYPE_MASK_VARIATION) {
            InputType.TYPE_TEXT_VARIATION_PASSWORD,
            InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD,
            InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD -> true
            else -> false
        }
    }

    /** Name of the app in the foreground, for LLM context. */
    fun foregroundApp(): String =
        rootInActiveWindow?.packageName?.toString()?.substringAfterLast('.') ?: ""

    /**
     * Запомнить поле до начала записи. Пока человек говорит, фокус успевает уехать:
     * клавиатура закрывается, приложение уходит в фон — и к моменту вставки искать
     * уже нечего. Снимок делаем, когда курсор точно на месте.
     */
    fun captureTarget() {
        target = runCatching { focusedEditable() }.getOrNull()
    }

    fun insert(text: String): Result =
        runCatching { insertInto(text) }.getOrDefault(Result.REFUSED)

    private fun insertInto(text: String): Result {
        val node = findEditable() ?: return Result.NO_FIELD

        // Данные узла — снимок на момент, когда мы его взяли. С начала записи прошли
        // секунды, за них человек мог вставить ссылку или дописать слово.
        runCatching { node.refresh() }
        val before = snapshot(node)

        // Сначала ВСЕГДА вставка у курсора: она работает с живым полем и стереть
        // набранное не может. Решения принимает InsertPlan — он проверен тестами.
        copy(InsertPlan.toPaste(before, text))
        if (runCatching { node.performAction(AccessibilityNodeInfo.ACTION_PASTE) }
                .getOrDefault(false)) {
            repairIfNeeded(node, before, text)
            return Result.OK
        }

        return when (val step = InsertPlan.afterPasteFailed(before, text)) {
            is InsertPlan.Step.Write ->
                if (setText(node, step.value, step.cursor)) Result.OK else Result.REFUSED
            InsertPlan.Step.Refuse -> Result.REFUSED
        }
    }

    /** Всё, что система рассказывает о поле прямо сейчас. */
    private fun snapshot(node: AccessibilityNodeInfo) = InsertPlan.Field(
        text = node.text?.toString().orEmpty(),
        showsHint = runCatching { node.isShowingHintText }.getOrDefault(false),
        hint = runCatching { node.hintText?.toString().orEmpty() }.getOrDefault(""),
        selStart = node.textSelectionStart,
        selEnd = node.textSelectionEnd,
    )

    /**
     * Вставка прошла — но приложение могло обработать её по-своему и заменить ею
     * всё содержимое. Смотрим по факту и возвращаем потерянное.
     */
    private fun repairIfNeeded(node: AccessibilityNodeInfo, before: InsertPlan.Field, text: String) {
        runCatching { node.refresh() }
        val after = node.text?.toString().orEmpty()
        InsertPlan.repair(before, after, text)?.let { setText(node, it.value, it.cursor) }
    }

    private fun setText(node: AccessibilityNodeInfo, value: String, cursor: Int): Boolean {
        val args = Bundle().apply {
            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, value)
        }
        if (!node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args)) return false
        val sel = Bundle().apply {
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, cursor)
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, cursor)
        }
        node.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, sel)
        return true
    }

    /** Поле с фокусом ввода — в активном окне или в любом другом (сплит-экран, чат-хэды). */
    private fun focusedEditable(): AccessibilityNodeInfo? {
        focusedInput()?.let { if (it.looksEditable()) return it }
        return null
    }

    private fun findEditable(): AccessibilityNodeInfo? = runCatching { lookupEditable() }.getOrNull()

    private fun lookupEditable(): AccessibilityNodeInfo? {
        // 1. Поле, в котором курсор прямо сейчас.
        focusedEditable()?.let { return it }
        // 2. Поле, запомненное при старте записи: фокус мог слететь, пока мы говорили.
        // Поле, запомненное при старте, годится только если его окно ЕЩЁ НА ЭКРАНЕ:
        // человек мог уйти в другое приложение, и текст не должен утечь в старое.
        target?.let { t ->
            if (runCatching { t.refresh() }.getOrDefault(false) && t.looksEditable() && onScreen(t)) return t
        }
        // 3. Последний шанс: любое редактируемое поле на экране.
        return firstEditable(rootInActiveWindow, 0)
    }

    private fun onScreen(node: AccessibilityNodeInfo): Boolean = runCatching {
        val w = node.window ?: return@runCatching false
        windows.any { it.id == w.id }
    }.getOrDefault(false)

    private fun firstEditable(node: AccessibilityNodeInfo?, depth: Int): AccessibilityNodeInfo? {
        if (node == null || depth > 25) return null
        if (node.looksEditable() && node.isVisibleToUser) return node
        for (i in 0 until node.childCount) {
            firstEditable(node.getChild(i), depth + 1)?.let { return it }
        }
        return null
    }

    private fun copy(text: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        // Без метки «чувствительное»: с ней Android 13+ прячет текст от клавиатурного
        // буфера, а диктовка должна лежать в истории буфера — это наша страховка на
        // случай, когда вставить в поле не получилось.
        cm.setPrimaryClip(ClipData.newPlainText("VoiceType", text))
    }
}
