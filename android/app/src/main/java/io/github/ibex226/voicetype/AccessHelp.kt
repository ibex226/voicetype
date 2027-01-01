package io.github.ibex226.voicetype

import android.app.Activity
import android.content.ComponentName
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.Settings

/**
 * Включение сервиса автовставки. Вынесено отдельно: нужно и на главном экране
 * (предупреждение), и в настройках (кнопка разрешения).
 */
object AccessHelp {

    /** Инструкция: в списке спецвозможностей сервис надо найти руками. */
    fun dialog(a: Activity) {
        androidx.appcompat.app.AlertDialog.Builder(a)
            .setTitle(R.string.access_help_title)
            .setMessage(R.string.access_help_body)
            .setPositiveButton(R.string.access_open) { _, _ -> openAccessibility(a) }
            .setNeutralButton(R.string.access_app_info) { _, _ -> openAppInfo(a) }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }

    /** На стоковом Android подсвечивает VoiceType в списке; на прошивках — просто список. */
    fun openAccessibility(a: Activity) {
        val comp = ComponentName(a, InsertService::class.java).flattenToString()
        val i = Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS).apply {
            putExtra(":settings:fragment_args_key", comp)
            putExtra(":settings:show_fragment_args",
                Bundle().apply { putString(":settings:fragment_args_key", comp) })
        }
        if (runCatching { a.startActivity(i) }.isFailure) {
            runCatching { a.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }
        }
    }

    /** Туда, где снимается блокировка «ограниченных настроек» для сайдлоад-сборки. */
    fun openAppInfo(a: Activity) {
        runCatching {
            a.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.parse("package:${a.packageName}")))
        }
    }
}
