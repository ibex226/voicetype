"""
Usage accounting for VoiceType: how much audio/tokens went to the STT and LLM
providers, and what it cost. Written to a local SQLite file, no provider API
for this exists (Groq has no usage/billing endpoint).
"""
from __future__ import annotations

import contextvars
import json
import os
import sqlite3
import time
from datetime import datetime, timedelta
from pathlib import Path
from zoneinfo import ZoneInfo

# Чей это запрос — ставится в /v1/dictate, чтобы record() не тащить через полстека.
CURRENT_USER: contextvars.ContextVar[int] = contextvars.ContextVar("vt_user", default=1)

DB_PATH = os.environ.get("USAGE_DB", "/app/data/usage.db")
TZ = ZoneInfo(os.environ.get("USAGE_TZ", "Europe/Istanbul"))

# $ per hour of audio (stt) / $ per 1M tokens in|out (llm). Missing model -> not priced.
PRICES = {
    ("groq", "whisper-large-v3-turbo"): {"hour": 0.04},
    ("groq", "whisper-large-v3"): {"hour": 0.111},
    ("groq", "distil-whisper-large-v3-en"): {"hour": 0.02},
    ("groq", "openai/gpt-oss-120b"): {"in": 0.15, "out": 0.60},
    ("groq", "openai/gpt-oss-20b"): {"in": 0.10, "out": 0.50},
    ("groq", "llama-3.3-70b-versatile"): {"in": 0.59, "out": 0.79},
    ("openai", "gpt-4o-mini-transcribe"): {"hour": 0.18},
    ("openai", "gpt-4o-transcribe"): {"hour": 0.36},
    ("openai", "gpt-4o-mini"): {"in": 0.15, "out": 0.60},
}


class _Conn(sqlite3.Connection):
    """Соединение, которое ЗАКРЫВАЕТСЯ по выходу из `with`.

    Обычный `with sqlite3.connect() as c` только фиксирует транзакцию, а соединение
    оставляет открытым до сборщика мусора — в контейнере их копилось по три десятка.
    """
    def __exit__(self, *exc):
        try:
            super().__exit__(*exc)
        finally:
            self.close()


def _conn() -> sqlite3.Connection:
    Path(DB_PATH).parent.mkdir(parents=True, exist_ok=True)
    c = sqlite3.connect(DB_PATH, timeout=10, factory=_Conn)
    c.execute("pragma journal_mode=wal")
    c.execute(
        "create table if not exists events("
        " ts real, day text, provider text, kind text, model text,"
        " seconds real default 0, in_tok integer default 0, out_tok integer default 0,"
        " cost real default 0, priced integer default 1, user_id integer default 1,"
        " cached integer default 0)"
    )
    # Кэшированные токены Groq считает отдельно: они стоят вдвое дешевле и не
    # съедают лимит. Колонку добавляем на лету — база уже живая.
    try:
        c.execute("alter table events add column cached integer default 0")
    except sqlite3.OperationalError:
        pass
    c.execute("create index if not exists idx_events_day on events(day)")
    c.execute(
        "create table if not exists limits(key text primary key, ts real, payload text)"
    )
    # Счётчик диктовок отдельно от истории: историю мы подрезаем до последних
    # HISTORY_KEEP записей, а считать расход за месяцы надо по всем.
    # Строка крошечная, хранится вечно.
    c.execute(
        "create table if not exists dictations("
        " ts real, day text, user_id integer, seconds real default 0,"
        " words integer default 0, chars integer default 0)"
    )
    c.execute("create index if not exists idx_dict_day on dictations(day)")
    # Остаток на счетах поставщиков. API расхода у Groq нет, у OpenAI отдаётся
    # не для всех ключей, поэтому цифру вводит человек, а дальше её уменьшает
    # наш собственный счётчик: сколько потрачено с момента ввода.
    c.execute(
        "create table if not exists balances("
        " provider text primary key, amount real, currency text default 'USD',"
        " ts real, note text)"
    )
    return c


def _feedback_table(c) -> None:
    c.execute(
        "create table if not exists feedback("
        " id integer primary key autoincrement, ts real, when_local text,"
        " user_id integer, username text, company text, kind text, text text,"
        " done integer default 0)"
    )


def delete_history(user_id: int, ts: float | None) -> int:
    """Стереть запись (по ts) или всю историю ОДНОГО человека. Счёт расхода
    (`dictations`) не трогаем: он про минуты, а не про текст."""
    with _conn() as c:
        if ts is None:
            cur = c.execute("delete from history where user_id=?", (user_id,))
        else:
            cur = c.execute("delete from history where user_id=? and abs(ts-?)<0.001", (user_id, ts))
        return cur.rowcount


# ---------------------------------------------------------------- обращения
def _cases(c: sqlite3.Connection) -> None:
    c.execute(
        "create table if not exists cases("
        " id integer primary key autoincrement, ts real, when_local text,"
        " user_id integer, username text, source text, kind text, device text,"
        " app_version text, title text, body text, status text default 'new',"
        " reply text default '', reply_ts real default 0)"
    )
    c.execute("create index if not exists idx_cases_user on cases(user_id, ts)")


def add_case(user_id: int, username: str, source: str, kind: str, title: str,
             body: str, device: str = "", app_version: str = "") -> int:
    """Обращение: падение, ошибка или жалоба человека — с журналом внутри.

    Раньше журналы и падения ложились в два файла на сервере, и видел их только
    разработчик, и только когда жаловались. Теперь каждое — запись со статусом,
    видна владельцу в кабинете, ответ виден самому человеку.
    """
    with _conn() as c:
        _cases(c)
        cur = c.execute(
            "insert into cases(ts, when_local, user_id, username, source, kind, device,"
            " app_version, title, body) values(?,?,?,?,?,?,?,?,?,?)",
            (time.time(), time.strftime("%Y-%m-%d %H:%M"), user_id, username, source, kind,
             device[:80], app_version[:40], title[:200], body[:60000]))
        return int(cur.lastrowid)


TECH_KINDS = ("log", "crash", "event")


def list_cases(user_id: int | None = None, limit: int = 200, with_body: bool = False,
               group: str = "", offset: int = 0) -> list[dict]:
    """user_id=None — все (владельцу), иначе только свои.
    group: "client" — обращения людей (всё, кроме технических видов), "tech" — журнал
    (log, crash, event), "" — всё подряд (как раньше)."""
    cols = "id, ts, when_local, user_id, username, source, kind, device, app_version, title, status, reply, reply_ts" + \
           (", body" if with_body else "")
    with _conn() as c:
        _cases(c)
        sql = f"select {cols} from cases"
        where: list[str] = []
        args: list = []
        if user_id is not None:
            where.append("user_id=?"); args.append(user_id)
        ph = ",".join("?" * len(TECH_KINDS))
        if group == "client":
            where.append(f"kind not in ({ph})"); args += list(TECH_KINDS)
        elif group == "tech":
            where.append(f"kind in ({ph})"); args += list(TECH_KINDS)
        if where:
            sql += " where " + " and ".join(where)
        sql += " order by id desc limit ? offset ?"; args += [limit, max(0, offset)]
        rows = c.execute(sql, args).fetchall()
    names = [x.strip() for x in cols.split(",")]
    return [dict(zip(names, r)) for r in rows]


def count_cases(group: str, user_id: int | None = None, open_only: bool = False) -> int:
    ph = ",".join("?" * len(TECH_KINDS))
    sql = "select count(*) from cases where " + \
          (f"kind in ({ph})" if group == "tech" else f"kind not in ({ph})")
    args: list = list(TECH_KINDS)
    if user_id is not None:
        sql += " and user_id=?"; args.append(user_id)
    if open_only:
        sql += " and status<>'closed'"
    with _conn() as c:
        _cases(c)
        return c.execute(sql, args).fetchone()[0]


def get_case(case_id: int, user_id: int | None = None) -> dict | None:
    with _conn() as c:
        _cases(c)
        r = c.execute("select id, ts, when_local, user_id, username, source, kind, device,"
                      " app_version, title, status, reply, reply_ts, body from cases where id=?",
                      (case_id,)).fetchone()
    if not r or (user_id is not None and r[3] != user_id):
        return None
    names = ["id", "ts", "when_local", "user_id", "username", "source", "kind", "device",
             "app_version", "title", "status", "reply", "reply_ts", "body"]
    return dict(zip(names, r))


def update_case(case_id: int, status: str | None, reply: str | None) -> bool:
    with _conn() as c:
        _cases(c)
        if status is not None:
            c.execute("update cases set status=? where id=?", (status, case_id))
        if reply is not None:
            c.execute("update cases set reply=?, reply_ts=? where id=?", (reply[:4000], time.time(), case_id))
        return c.execute("select count(*) from cases where id=?", (case_id,)).fetchone()[0] > 0


def unread_replies(user_id: int) -> int:
    """Сколько обращений человека получили ответ — для отметки в программе."""
    with _conn() as c:
        _cases(c)
        return c.execute("select count(*) from cases where user_id=? and reply<>'' and status<>'closed'",
                         (user_id,)).fetchone()[0]


def add_feedback(user_id: int, username: str, company: str, kind: str, text: str) -> int:
    with _conn() as c:
        _feedback_table(c)
        cur = c.execute(
            "insert into feedback(ts, when_local, user_id, username, company, kind, text)"
            " values(?,?,?,?,?,?,?)",
            (time.time(), datetime.now(TZ).strftime("%Y-%m-%d %H:%M"), user_id,
             username, company, kind, text),
        )
        return cur.lastrowid


def feedback(limit: int = 100, only_new: bool = False) -> list[dict]:
    with _conn() as c:
        _feedback_table(c)
        sql = ("select id, when_local, username, company, kind, text, done from feedback")
        if only_new:
            sql += " where done = 0"
        sql += " order by id desc limit ?"
        rows = c.execute(sql, (limit,)).fetchall()
    keys = ["id", "when", "username", "company", "kind", "text", "done"]
    return [dict(zip(keys, r)) for r in rows]


def feedback_done(fid: int, done: bool = True) -> None:
    with _conn() as c:
        _feedback_table(c)
        c.execute("update feedback set done=? where id=?", (1 if done else 0, fid))


PROVIDER_LINKS = {
    "groq": "https://console.groq.com/settings/billing",
    "openai": "https://platform.openai.com/usage",
}
# Остаток денег, потолок запросов и фактический расход у обоих поставщиков лежат
# на РАЗНЫХ страницах — одной ссылкой «кабинет» не обойтись, поэтому даём все три.
PROVIDER_PAGES = {
    "groq": [
        ("счёт и пополнение", "https://console.groq.com/settings/billing"),
        ("лимиты запросов", "https://console.groq.com/settings/limits"),
        ("расход", "https://console.groq.com/metrics"),
    ],
    "openai": [
        ("счёт и пополнение", "https://platform.openai.com/settings/organization/billing/overview"),
        ("лимиты запросов", "https://platform.openai.com/settings/organization/limits"),
        ("расход", "https://platform.openai.com/usage"),
    ],
}
# Под каким логином туда входить: аккаунты личные, и без подписи человек гадает,
# какой из своих почт открывать кабинет.
PROVIDER_LOGIN = {
    "groq": "ваш аккаунт",
    "openai": "ваш аккаунт",
}
PROVIDER_NAMES = {
    "groq": "Groq — распознавание речи и обработка текста",
    "openai": "OpenAI — запасной поставщик",
}


def set_balance(provider: str, amount: float, currency: str = "USD", note: str = "") -> None:
    """Человек посмотрел остаток в кабинете поставщика и записал его сюда."""
    with _conn() as c:
        c.execute(
            "insert into balances(provider, amount, currency, ts, note) values(?,?,?,?,?)"
            " on conflict(provider) do update set amount=excluded.amount,"
            " currency=excluded.currency, ts=excluded.ts, note=excluded.note",
            (provider, float(amount), currency or "USD", time.time(), note or ""),
        )


def balances() -> list[dict]:
    """Остаток с поправкой на расход после ввода плюс прогноз, на сколько хватит."""
    now = time.time()
    out = []
    with _conn() as c:
        saved = {r[0]: r for r in c.execute(
            "select provider, amount, currency, ts, note from balances").fetchall()}
        # Средний расход за последние 14 дней — по нему и считаем, насколько хватит.
        since14 = (datetime.now(TZ).date() - timedelta(days=13)).strftime("%Y-%m-%d")
        for provider in ("groq", "openai"):
            row = saved.get(provider)
            spent = c.execute(
                "select coalesce(sum(cost),0) from events where provider=? and ts>=?",
                (provider, row[3] if row else now)).fetchone()[0] or 0.0
            per_day = (c.execute(
                "select coalesce(sum(cost),0) from events where provider=? and day>=?",
                (provider, since14)).fetchone()[0] or 0.0) / 14.0
            entered = float(row[1]) if row else None
            left = None if entered is None else max(0.0, entered - spent)
            days = None
            if left is not None and per_day > 0:
                days = int(left / per_day)
            out.append({
                "provider": provider,
                "name": PROVIDER_NAMES[provider],
                "link": PROVIDER_LINKS[provider],
                "pages": [{"title": t, "url": u} for t, u in PROVIDER_PAGES[provider]],
                "login": PROVIDER_LOGIN[provider],
                "entered": None if entered is None else round(entered, 4),
                "entered_at": row[3] if row else None,
                "currency": row[2] if row else "USD",
                "note": row[4] if row else "",
                "spent_since": round(spent, 4),
                "left": None if left is None else round(left, 4),
                "per_day": round(per_day, 5),
                "days_left": days,
            })
    return out


def note_dictation(user_id: int, seconds: float, text: str) -> None:
    """Одна диктовка: сколько секунд говорили и сколько слов получилось."""
    try:
        words = len((text or "").split())
        with _conn() as c:
            c.execute(
                "insert into dictations(ts, day, user_id, seconds, words, chars)"
                " values(?,?,?,?,?,?)",
                (time.time(), _today(), user_id, round(seconds or 0, 1),
                 words, len(text or "")),
            )
    except Exception:
        pass


def _today() -> str:
    return datetime.now(TZ).strftime("%Y-%m-%d")


def record(provider: str, kind: str, model: str, *, seconds: float = 0.0,
           in_tok: int = 0, out_tok: int = 0, cached: int = 0,
           user_id: int | None = None) -> None:
    """kind: 'stt' | 'llm'. Never raises — accounting must not break dictation."""
    try:
        if user_id is None:
            user_id = CURRENT_USER.get()
        p = PRICES.get((provider, model))
        priced = 1 if p else 0
        cost = 0.0
        if p and "hour" in p:
            cost = seconds / 3600.0 * p["hour"]
        elif p:
            # Кэшированный вход — половина цены (правило Groq), остальное по полной.
            cached = max(0, min(cached, in_tok))
            cost = ((in_tok - cached) + cached * 0.5) / 1e6 * p["in"] \
                + out_tok / 1e6 * p["out"]
        if provider == "local":
            priced, cost = 1, 0.0
        with _conn() as c:
            c.execute(
                "insert into events(ts,day,provider,kind,model,seconds,in_tok,out_tok,cost,priced,"
                "user_id,cached) values(?,?,?,?,?,?,?,?,?,?,?,?)",
                (time.time(), _today(), provider, kind, model,
                 round(seconds, 3), in_tok, out_tok, cost, priced, user_id, cached),
            )
    except Exception:  # pragma: no cover - accounting is best effort
        pass


def note_limits(provider: str, endpoint: str, headers) -> None:
    """Stash the provider's rate-limit headers: on a free tier that is the 'balance'."""
    try:
        got = {k[len("x-ratelimit-"):]: v for k, v in headers.items()
               if k.lower().startswith("x-ratelimit-")}
        if not got:
            return
        with _conn() as c:
            c.execute(
                "insert or replace into limits(key,ts,payload) values(?,?,?)",
                (f"{provider}:{endpoint}", time.time(), json.dumps(got)),
            )
    except Exception:
        pass


def _rows(c, since_day: str, user_id: int | None):
    sql = ("select day, kind, provider, model, count(*) n, sum(seconds) sec,"
           " sum(in_tok) it, sum(out_tok) ot, sum(cost) cost, min(priced) priced,"
           " sum(cached) ca"
           " from events where day >= ?")
    args: list = [since_day]
    if user_id is not None:
        sql += " and user_id = ?"
        args.append(user_id)
    sql += " group by day, kind, provider, model order by day desc"
    return c.execute(sql, args).fetchall()


def _blank() -> dict:
    return {"dictations": 0, "requests": 0, "seconds": 0.0, "in_tok": 0, "out_tok": 0,
            "cached": 0, "cost": 0.0, "unpriced": False}


def _add(acc: dict, row) -> None:
    _, kind, _, _, n, sec, it, ot, cost, priced, ca = row
    acc["requests"] += n
    if kind == "stt":
        acc["dictations"] += n
    acc["seconds"] += sec or 0
    acc["in_tok"] += it or 0
    acc["out_tok"] += ot or 0
    acc["cached"] += ca or 0
    acc["cost"] += cost or 0
    if not priced:
        acc["unpriced"] = True


def summary(days: int = 30, user_id: int | None = None) -> dict:
    today = datetime.now(TZ).date()
    since = (today - timedelta(days=days - 1)).strftime("%Y-%m-%d")
    out = {
        "tz": str(TZ), "today": today.strftime("%Y-%m-%d"),
        "periods": {"today": _blank(), "week": _blank(), "month": _blank()},
        "by_day": {}, "by_model": {}, "limits": {},
    }
    with _conn() as c:
        rows = _rows(c, since, user_id)
        for row in rows:
            day, kind, provider, model, n, sec, it, ot, cost, priced, ca = row
            d = out["by_day"].setdefault(day, _blank())
            _add(d, row)
            if day == out["today"]:
                _add(out["periods"]["today"], row)
                m = out["by_model"].setdefault(f"{provider}/{model}", _blank())
                _add(m, row)
            if day >= (today - timedelta(days=6)).strftime("%Y-%m-%d"):
                _add(out["periods"]["week"], row)
            _add(out["periods"]["month"], row)
        for key, ts, payload in c.execute("select key, ts, payload from limits").fetchall():
            out["limits"][key] = {"age_sec": round(time.time() - ts), **json.loads(payload)}
    for acc in list(out["periods"].values()) + list(out["by_day"].values()) + list(out["by_model"].values()):
        acc["minutes"] = round(acc["seconds"] / 60, 1)
        acc["cost"] = round(acc["cost"], 5)
    # a month of dictation is the useful forecast number
    month = out["periods"]["month"]
    used_days = max(1, len(out["by_day"]))
    out["forecast_month_usd"] = round(month["cost"] / used_days * 30, 2)
    return out


def _period(c, a: str, b: str, user_id: int | None) -> dict:
    """Итог за промежуток дней [a; b] включительно: диктовки, минуты, слова, деньги."""
    args: list = [a, b]
    where = "day between ? and ?"
    if user_id is not None:
        where += " and user_id = ?"
        args.append(user_id)
    r = c.execute("select count(*), coalesce(sum(seconds),0), coalesce(sum(words),0),"
                  " coalesce(sum(chars),0) from dictations where " + where, args).fetchone()
    cost = c.execute("select coalesce(sum(cost),0) from events where " + where, args).fetchone()[0]
    return {
        "from": a, "to": b,
        "dictations": r[0], "seconds": round(r[1], 1), "minutes": round(r[1] / 60, 1),
        "words": r[2], "chars": r[3], "cost": round(cost or 0, 4),
    }


def breakdown(user_id: int | None = None) -> dict:
    """Расход по неделям и по календарным месяцам.

    Недели — текущая и три предыдущие, считаются от понедельника и НЕ режутся
    границей месяца: две недели могут попасть в прошлый месяц, две в текущий,
    и всё равно видно настоящий расход за последние четыре недели.
    Месяцы — текущий и предыдущий, целиком, без разбивки.
    """
    today = datetime.now(TZ).date()
    monday = today - timedelta(days=today.weekday())
    out = {"tz": str(TZ), "today": today.strftime("%Y-%m-%d"), "weeks": [], "months": []}
    with _conn() as c:
        for i in range(4):
            a = monday - timedelta(days=7 * i)
            b = min(a + timedelta(days=6), today)
            p = _period(c, a.strftime("%Y-%m-%d"), b.strftime("%Y-%m-%d"), user_id)
            p["label"] = "текущая неделя" if i == 0 else f"{i} нед. назад"
            p["current"] = i == 0
            out["weeks"].append(p)

        first = today.replace(day=1)
        prev_end = first - timedelta(days=1)
        prev_first = prev_end.replace(day=1)
        for a, b, cur in ((first, today, True), (prev_first, prev_end, False)):
            p = _period(c, a.strftime("%Y-%m-%d"), b.strftime("%Y-%m-%d"), user_id)
            p["label"] = a.strftime("%Y-%m")
            p["current"] = cur
            out["months"].append(p)
    return out


def format_report(s: dict) -> str:
    """Plain-text daily report for Telegram."""
    t, w, m = s["periods"]["today"], s["periods"]["week"], s["periods"]["month"]

    def line(label, a):
        cached = f" (из них {a['cached']} из кэша)" if a.get("cached") else ""
        return (f"{label}: {a['dictations']} диктовок, {a['minutes']} мин аудио, "
                f"{a['in_tok'] + a['out_tok']} токенов{cached}, ${a['cost']:.4f}")

    parts = ["<b>VoiceType — расход за сутки</b>", "",
             line("Сегодня", t), line("7 дней", w), line("30 дней", m),
             f"Прогноз на месяц: ~${s['forecast_month_usd']:.2f}"]
    if s["by_model"]:
        parts += ["", "<b>По моделям (сегодня)</b>"]
        for name, a in s["by_model"].items():
            detail = f"{a['minutes']} мин" if a["seconds"] else f"{a['in_tok']}→{a['out_tok']} ток."
            parts.append(f"• {name}: {a['requests']} зап. × {detail}, ${a['cost']:.4f}")
    if s["limits"]:
        parts += ["", "<b>Остаток лимита Groq</b>"]
        for key, lim in s["limits"].items():
            rr, lr = lim.get("remaining-requests"), lim.get("limit-requests")
            rt, lt = lim.get("remaining-tokens"), lim.get("limit-tokens")
            bits = []
            if rr:
                bits.append(f"запросы {rr}/{lr}")
            if rt:
                bits.append(f"токены {rt}/{lt} в минуту")
            parts.append(f"• {key}: {', '.join(bits)}")
        parts.append("<i>Считано при последнем запросе, точного «остатка счёта» Groq по API не отдаёт.</i>")
    if any(a["unpriced"] for a in s["periods"].values()):
        parts.append("⚠️ Есть модель без цены в таблице — сумма занижена.")
    return "\n".join(parts)


# ---------------------------------------------------------------- dictation history
HISTORY_PATH = Path(DB_PATH).with_name("history.jsonl")
HISTORY_KEEP = 500


def add_history(*, mode: str, asked_lang: str, lang: str, seconds: float,
                raw: str, text: str, context: str = "", user_id: int = 1) -> None:
    """Каждая диктовка (оригинал распознавания + чистовик) — на нашем сервере,
    рядом с базой расхода. Нужна и для разбора ошибок, и как история диктовок."""
    try:
        with _conn() as c:
            c.execute(
                "insert into history(ts, when_local, user_id, mode, asked_lang, lang,"
                " seconds, raw, text, context) values(?,?,?,?,?,?,?,?,?,?)",
                (time.time(), datetime.now(TZ).strftime("%Y-%m-%d %H:%M"), user_id, mode,
                 asked_lang, lang, round(seconds, 1), raw, text, context),
            )
            # держим последние HISTORY_KEEP записей на пользователя
            c.execute(
                "delete from history where user_id=? and ts not in"
                " (select ts from history where user_id=? order by ts desc limit ?)",
                (user_id, user_id, HISTORY_KEEP),
            )
    except Exception:
        pass


def history(limit: int = 50, user_id: int | None = None) -> list[dict]:
    try:
        with _conn() as c:
            sql = ("select ts, when_local, mode, asked_lang, lang, seconds, raw, text,"
                   " context, user_id from history")
            args: list = []
            if user_id is not None:
                sql += " where user_id = ?"
                args.append(user_id)
            sql += " order by ts desc limit ?"
            args.append(limit)
            rows = c.execute(sql, args).fetchall()
    except Exception:
        return []
    keys = ["ts", "when", "mode", "asked_lang", "lang", "seconds", "raw", "text",
            "context", "user_id"]
    return [dict(zip(keys, r)) for r in rows]


# ---------------------------------------------------------------- недельный лимит
def week_start() -> float:
    now = datetime.now(TZ)
    monday = (now - timedelta(days=now.weekday())).replace(hour=0, minute=0, second=0,
                                                           microsecond=0)
    return monday.timestamp()


def seconds_this_week(user_id: int) -> float:
    try:
        with _conn() as c:
            r = c.execute("select coalesce(sum(seconds),0) from events"
                          " where user_id=? and kind='stt' and ts >= ?",
                          (user_id, week_start())).fetchone()
        return float(r[0] or 0.0)
    except Exception:
        return 0.0


def quota(user_id: int, limit_sec: int, warn_sec: int = 300) -> dict:
    used = seconds_this_week(user_id)
    left = max(0.0, limit_sec - used) if limit_sec else None
    reset = datetime.fromtimestamp(week_start(), TZ) + timedelta(days=7)
    return {
        "limit_sec": limit_sec,
        "used_sec": round(used),
        "left_sec": None if left is None else round(left),
        "unlimited": not limit_sec,
        "warn": bool(limit_sec and left is not None and left <= warn_sec),
        "over": bool(limit_sec and left is not None and left <= 0),
        "reset": reset.strftime("%Y-%m-%d %H:%M"),
    }
