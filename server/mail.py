"""Отправка писем — только для смены пароля.

Подходит любой SMTP-сервер. Настройки берутся из окружения (`server/.env`).

Пока ящик не настроен, письма не теряются: каждое дописывается целиком в
data/outbox.log вместе со ссылкой — восстановление работает с первого дня,
администратор берёт ссылку из файла.
"""
from __future__ import annotations

import os
import smtplib
import ssl
import time
from email.message import EmailMessage
from email.utils import formataddr, parseaddr
from pathlib import Path

HOST = os.environ.get("MAIL_HOST", "")
PORT = int(os.environ.get("MAIL_PORT", "587") or 587)
USER = os.environ.get("MAIL_USER", "")
PASS = os.environ.get("MAIL_PASS", "")
FROM = os.environ.get("MAIL_FROM", "VoiceType <noreply@example.com>")
OUTBOX = Path(os.environ.get("MAIL_OUTBOX", "/app/data/outbox.log"))

configured = bool(HOST and USER and PASS)


def send(to: str, subject: str, text: str, html: str = "") -> str:
    """Отправить письмо. Возвращает 'sent' или 'outbox' (ящик не настроен)."""
    if not configured:
        return _to_outbox(to, subject, text)

    msg = EmailMessage()
    name, addr = parseaddr(FROM)
    msg["From"] = formataddr((name or "VoiceType", addr or FROM))
    msg["To"] = to
    msg["Subject"] = subject
    msg.set_content(text)
    if html:
        msg.add_alternative(html, subtype="html")

    # 465 — шифрование с первого байта, 587 — переход на TLS командой STARTTLS.
    if PORT == 465:
        with smtplib.SMTP_SSL(HOST, PORT, timeout=20,
                              context=ssl.create_default_context()) as s:
            s.login(USER, PASS)
            s.send_message(msg)
    else:
        with smtplib.SMTP(HOST, PORT, timeout=20) as s:
            s.starttls(context=ssl.create_default_context())
            s.login(USER, PASS)
            s.send_message(msg)
    return "sent"


def _to_outbox(to: str, subject: str, text: str) -> str:
    try:
        OUTBOX.parent.mkdir(parents=True, exist_ok=True)
        with OUTBOX.open("a", encoding="utf-8") as f:
            f.write(f"\n===== {time.strftime('%Y-%m-%d %H:%M:%S')} =====\n"
                    f"Кому: {to}\nТема: {subject}\n\n{text}\n")
    except Exception:
        pass
    return "outbox"


# ---------------------------------------------------------------- письмо о пароле
def reset_letter(username: str, link: str) -> tuple[str, str, str]:
    """Тема, текст и вёрстка письма со ссылкой на смену пароля."""
    subject = "Смена пароля — VoiceType"
    text = (
        f"Здравствуйте, {username}!\n\n"
        "Вы запросили смену пароля для голосового ввода VoiceType.\n"
        "Откройте ссылку и задайте новый пароль:\n\n"
        f"{link}\n\n"
        "Ссылка действует один час и срабатывает один раз.\n"
        "После смены пароля программа на компьютере и телефоне попросит войти заново.\n\n"
        "Если вы не просили смену пароля, просто удалите это письмо — "
        "пароль останется прежним.\n"
    )
    html = f"""<!doctype html><html><body style="margin:0;padding:24px;
background:#f4f6f9;font-family:Roboto,Arial,sans-serif;color:#16223A">
  <div style="max-width:520px;margin:0 auto;background:#fff;border-radius:14px;overflow:hidden;
              border:1px solid #e3e8ef">
    <div style="background:#1F365C;padding:18px 24px">
      <div style="font-size:20px;font-weight:700;color:#fff">VOICE <span style="color:#EE9A00">/ TYPE</span></div>
      <div style="font-size:10px;letter-spacing:.18em;color:#9FB0CC;margin-top:2px">VOICE TYPING</div>
    </div>
    <div style="padding:24px">
      <p style="margin:0 0 12px">Здравствуйте, <b>{username}</b>!</p>
      <p style="margin:0 0 18px;line-height:1.5">Вы запросили смену пароля для голосового
        ввода VoiceType. Нажмите кнопку и задайте новый пароль.</p>
      <p style="margin:0 0 18px">
        <a href="{link}" style="display:inline-block;background:#EE9A00;color:#1B1B1B;
           text-decoration:none;font-weight:700;padding:12px 22px;border-radius:10px">
           Задать новый пароль</a></p>
      <p style="margin:0 0 8px;color:#6B7890;font-size:13px">
        Ссылка действует один час и срабатывает один раз.</p>
      <p style="margin:0 0 8px;color:#6B7890;font-size:13px">
        После смены пароля программа на компьютере и телефоне попросит войти заново.</p>
      <p style="margin:18px 0 0;color:#6B7890;font-size:13px">
        Если вы не просили смену пароля, просто удалите это письмо — пароль останется прежним.</p>
    </div>
  </div>
</body></html>"""
    return subject, text, html
