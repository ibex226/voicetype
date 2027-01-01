package io.github.ibex226.voicetype

import android.annotation.SuppressLint
import android.net.Uri
import android.os.Bundle
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import com.google.android.material.appbar.MaterialToolbar

/** Расход и история диктовок прямо в приложении, без выхода в браузер. */
class UsageActivity : AppCompatActivity() {

    private lateinit var web: WebView

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_usage)
        findViewById<MaterialToolbar>(R.id.toolbar).setNavigationOnClickListener { finish() }

        val prefs = Prefs(this)
        web = findViewById(R.id.usageWeb)
        web.settings.javaScriptEnabled = true
        web.settings.domStorageEnabled = true
        web.webViewClient = WebViewClient()

        if (!prefs.configured) {
            Toast.makeText(this, R.string.need_login_first, Toast.LENGTH_LONG).show()
            finish()
            return
        }
        web.loadUrl(prefs.serverUrl.trimEnd('/') + "/usage?token=" + Uri.encode(prefs.token))
    }

    @Suppress("DEPRECATION")
    override fun onBackPressed() {
        if (web.canGoBack()) web.goBack() else super.onBackPressed()
    }
}
