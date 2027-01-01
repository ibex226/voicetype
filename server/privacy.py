"""Страница «Данные и приватность» на трёх языках. Проверьте её под свою установку."""

CSS = """
:root{color-scheme:light dark;--navy:#1F365C;--accent:#EE9A00;--bg:#eef2f8;--fg:#16223a;--muted:#6b7890;--line:#dde4ef;--card:#fff}
@media (prefers-color-scheme:dark){:root{--navy:#16294a;--accent:#FFB536;--bg:#0b1220;--fg:#e8eef7;--muted:#93a1b8;--line:#22314c;--card:#152136}}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.55 Roboto,-apple-system,Segoe UI,sans-serif}
.bar{background:var(--navy);padding:14px 16px}
.bar .in{max-width:760px;margin:0 auto;display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}
.mark{font-family:"Roboto Condensed",sans-serif;font-weight:700;font-size:22px;letter-spacing:.06em;color:#fff}
.mark span{color:var(--accent)}
.lang a{color:#9fb0cc;text-decoration:none;margin-left:12px;font-size:14px}.lang a.on{color:#fff;font-weight:700}
main{max-width:760px;margin:0 auto;padding:24px 16px 48px}
h1{font-family:"Roboto Condensed",sans-serif;font-size:32px;margin:0 0 6px}
.upd{color:var(--muted);font-size:13px;margin:0 0 20px}
.short{background:var(--card);border-left:4px solid var(--accent);border-radius:0 14px 14px 0;padding:16px 18px;margin:0 0 28px;font-size:17px}
h2{font-family:"Roboto Condensed",sans-serif;font-size:20px;margin:28px 0 8px}
p{margin:0 0 10px}ul{margin:0 0 10px;padding-left:22px}li{margin:4px 0}
table{border-collapse:collapse;width:100%;font-size:14px;margin:8px 0 12px}
td,th{border:1px solid var(--line);padding:7px 9px;text-align:left;vertical-align:top}th{background:var(--card)}
code{font-size:13px;background:var(--card);padding:1px 5px;border-radius:5px}
a{color:var(--navy)}@media (prefers-color-scheme:dark){a{color:#9fc3ff}}
.back{display:inline-block;margin-top:26px;color:var(--muted);font-size:14px}
"""

# Подвал для всех страниц: ссылка на этой странице — на языке страницы.
FOOTER_LINK = {
    "ru": '<a href="/privacy">Данные и приватность</a>',
    "en": '<a href="/privacy/en">Data &amp; privacy</a>',
    "tr": '<a href="/privacy/tr">Veriler ve gizlilik</a>',
}

RU = """
<h1>Данные и приватность</h1>
<div class=short>VoiceType работает на сервере того, кто его установил. Ниже — что программа хранит и куда отправляет.</div>
<ul>
<li>В базе сервера: логин, хеш пароля, почта (если указана), история диктовок, учёт минут, устройства и журнал входов с обрезанным адресом IP (90 дней).</li>
<li>Запись голоса после распознавания удаляется.</li>
<li>Звук и текст уходят поставщику моделей, которого выбрал администратор: Groq, OpenAI, Anthropic или свой сервер. С локальными моделями они не покидают сервер.</li>
<li>Если настроены почта и Telegram: письмо для смены пароля уходит через SMTP, уведомления об обращениях — в Telegram администратора.</li>
<li>Одна cookie <code>vt_session</code> держит вход в кабинет 30 дней. Счётчиков и рекламы нет.</li>
</ul>
<p>По вопросам о данных обращайтесь к администратору этого сервера.</p>
"""

EN = """
<h1>Data &amp; privacy</h1>
<div class=short>VoiceType runs on the server of whoever installed it. This page lists what the program stores and where it sends data.</div>
<ul>
<li>In the server database: login, password hash, email (if set), dictation history, minutes used, devices and a sign-in log with a truncated IP address (90 days).</li>
<li>The voice recording is deleted after recognition.</li>
<li>Audio and text go to the model provider the administrator chose: Groq, OpenAI, Anthropic or their own server. With local models they do not leave the server.</li>
<li>If email and Telegram are configured: password reset messages go through SMTP, report notifications go to the administrator in Telegram.</li>
<li>One cookie, <code>vt_session</code>, keeps you signed in for 30 days. No trackers, no ads.</li>
</ul>
<p>For data questions, contact the administrator of this server.</p>
"""

TR = """
<h1>Veriler ve gizlilik</h1>
<div class=short>VoiceType, onu kuran kişinin sunucusunda çalışır. Bu sayfada programın ne sakladığı ve nereye veri gönderdiği yazar.</div>
<ul>
<li>Sunucu veritabanında: kullanıcı adı, parola özeti, e-posta (girildiyse), dikte geçmişi, kullanılan dakikalar, cihazlar ve kısaltılmış IP adresli giriş kaydı (90 gün).</li>
<li>Ses kaydı tanımadan sonra silinir.</li>
<li>Ses ve metin, yöneticinin seçtiği model sağlayıcısına gider: Groq, OpenAI, Anthropic veya kendi sunucusu. Yerel modellerde sunucudan çıkmaz.</li>
<li>E-posta ve Telegram ayarlandıysa: parola mesajları SMTP ile, bildirimler yöneticinin Telegram hesabına gider.</li>
<li>Tek çerez <code>vt_session</code> oturumu 30 gün açık tutar. Sayaç ve reklam yoktur.</li>
</ul>
<p>Verilerle ilgili sorular için bu sunucunun yöneticisine başvurun.</p>
"""

TITLES = {"ru": "Данные и приватность — VoiceType", "en": "Data & privacy — VoiceType", "tr": "Veriler ve gizlilik — VoiceType"}
BACK = {"ru": "← На главную", "en": "← Back to the site", "tr": "← Siteye dön"}
BODY = {"ru": RU, "en": EN, "tr": TR}


def page(lang: str) -> str:
    lang = lang if lang in BODY else "ru"
    switch = " ".join(
        f'<a href="/privacy{"" if l == "ru" else "/" + l}" class="{"on" if l == lang else ""}">{n}</a>'
        for l, n in (("ru", "Русский"), ("en", "English"), ("tr", "Türkçe")))
    return f"""<!doctype html><html lang={lang}><meta charset=utf-8>
<meta name=viewport content="width=device-width,initial-scale=1">
<title>{TITLES[lang]}</title>
<link rel=icon href="/icon.svg" type="image/svg+xml">
<meta name=theme-color content="#1F365C">
<link href="/static/fonts/fonts.css" rel=stylesheet>
<style>{CSS}</style>
<div class=bar><div class=in><div class=mark>VOICE / <span>TYPE</span></div><div class=lang>{switch}</div></div></div>
<main>{BODY[lang]}<a class=back href="/">{BACK[lang]}</a></main>
</html>"""
