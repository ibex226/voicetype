"""
Учётки VoiceType: пользователи, пароли, токены устройств и сессии кабинета.
Всё в том же SQLite, что и расход (server/data/usage.db).
"""
from __future__ import annotations

import hashlib
import re
import secrets
import time

from usage import _conn  # одна база на всё

# Только латиница, цифры и . _ - : логины и пароли набираются на любой раскладке,
# кириллица в них ломает вход с чужого устройства.
ALLOWED = re.compile(r"^[A-Za-z0-9._@-]+$")
ALLOWED_PASS = re.compile(r"^[\x21-\x7e]+$")

SESSION_TTL = 30 * 24 * 3600          # кабинет помнит вход месяц
LOGIN_WINDOW = 300                    # окно антиперебора, секунд
LOGIN_MAX_FAILS = 5                   # столько промахов на логин/IP в окне
CAPTCHA_AFTER = 2                     # после стольких промахов просим капчу
CAPTCHA_TTL = 300


def init() -> None:
    with _conn() as c:
        c.execute(
            "create table if not exists users("
            " id integer primary key autoincrement, username text unique not null,"
            " pass_hash text not null, salt text not null, is_admin integer default 0,"
            " created real, active integer default 1)"
        )
        c.execute(
            "create table if not exists devices("
            " token text primary key, user_id integer not null, label text,"
            " created real, last_seen real)"
        )
        c.execute(
            "create table if not exists sessions("
            " sid text primary key, user_id integer not null, created real, expires real)"
        )
        c.execute(
            "create table if not exists login_fails(key text, ts real)"
        )
        # Одноразовые ссылки на смену пароля: живут час, срабатывают один раз.
        c.execute(
            "create table if not exists resets("
            " token text primary key, user_id integer not null, created real,"
            " expires real, used real default 0)"
        )
        c.execute(
            "create table if not exists captchas(id text primary key, answer text, created real)"
        )
        cols = [r[1] for r in c.execute("pragma table_info(users)").fetchall()]
        if "weekly_limit_sec" not in cols:
            # 0 = без ограничения; менеджерам ставим лимит руками из кабинета
            c.execute("alter table users add column weekly_limit_sec integer default 0")
        dcols = [r[1] for r in c.execute("pragma table_info(devices)").fetchall()]
        if "app_version" not in dcols:
            # Какая сборка стоит на этом устройстве. Пишется при каждой диктовке —
            # по ней видно, дошло ли до человека исправление.
            c.execute("alter table devices add column app_version text default ''")
        if "email" not in cols:
            # Почта нужна для восстановления пароля. Не указана — восстановить нельзя,
            # и человеку об этом говорят прямо, а не молча ничего не присылают.
            c.execute("alter table users add column email text default ''")
        if "device_limit" not in cols:
            # Сколько устройств КАЖДОГО рода можно этому человеку.
            # 0 = без ограничения, иначе число. Ставится из кабинета.
            c.execute(f"alter table users add column device_limit integer default {DEVICE_LIMIT}")
        # user_id у расхода и истории
        for table in ("events",):
            cols = [r[1] for r in c.execute(f"pragma table_info({table})").fetchall()]
            if "user_id" in cols:
                continue
            c.execute(f"alter table {table} add column user_id integer default 1")
        c.execute(
            "create table if not exists history("
            " ts real, when_local text, user_id integer, mode text, asked_lang text,"
            " lang text, seconds real, raw text, text text, context text)"
        )
        c.execute("create index if not exists idx_history_user on history(user_id, ts)")
        # Какого рода устройство: windows / android / browser. По нему считаем лимит.
        cols = [r[1] for r in c.execute("pragma table_info(devices)").fetchall()]
        if "kind" not in cols:
            c.execute("alter table devices add column kind text default ''")
        # Проставляем род и тем ключам, что заведены до появления колонки —
        # иначе они не считаются в лимит и он ничего не ограничивает.
        if True:
            # Старые ключи заводились без рода. Пустой род не считается в лимит,
            # поэтому один раз проставляем его по названию устройства: телефоны
            # и планшеты представляются моделью (SM-…, Redmi, Pixel), браузер —
            # словом «браузер», остальное считаем компьютером.
            c.execute(
                "update devices set kind = case"
                " when lower(label) like '%браузер%' or lower(label) like '%browser%' then 'browser'"
                " when label like 'SM-%' or label like 'Redmi%' or label like 'Pixel%'"
                "   or label like 'POCO%' or label like 'Galaxy%' or label like '%по QR%'"
                "   then 'android'"
                " else 'windows' end"
                " where kind is null or kind = ''"
            )
        # Журнал входов: кто, когда, откуда и получилось ли. Нужен владельцу,
        # чтобы видеть, кто и с чего заходит, и заметить чужие попытки.
        c.execute(
            "create table if not exists logins("
            " ts real, user_id integer, username text, ip text, kind text,"
            " device text, ok integer, reason text)"
        )
        c.execute("create index if not exists idx_logins_ts on logins(ts)")


# ---------------------------------------------------------------- пароли
def _hash(password: str, salt: str) -> str:
    return hashlib.scrypt(password.encode(), salt=bytes.fromhex(salt),
                          n=2 ** 14, r=8, p=1, dklen=32).hex()


def create_user(username: str, password: str, is_admin: bool = False) -> int:
    username = username.strip().lower()
    if not username or not password:
        raise ValueError("нужны логин и пароль")
    if not ALLOWED.match(username):
        raise ValueError("логин: только латиница, цифры и . _ - @")
    if not ALLOWED_PASS.match(password) or len(password) < 3:
        raise ValueError("пароль: только латиница, цифры и символы, минимум 3 знака")
    salt = secrets.token_hex(16)
    with _conn() as c:
        cur = c.execute(
            "insert into users(username, pass_hash, salt, is_admin, created, active)"
            " values(?,?,?,?,?,1)",
            (username, _hash(password, salt), salt, 1 if is_admin else 0, time.time()),
        )
        return cur.lastrowid


def set_password(user_id: int, password: str, keep_session: str = "",
                 keep_device: str = "") -> None:
    """Смена пароля выкидывает все устройства: приложение попросит войти заново.

    keep_device — то устройство, с которого пароль и меняют. Его оставляем, иначе
    программа отключала бы сама себя сразу после смены пароля, а человек оставался
    без доступа и без понятного объяснения. Все прочие устройства отключаются —
    в этом и смысл смены пароля.
    """
    if not ALLOWED_PASS.match(password or "") or len(password) < 3:
        raise ValueError("пароль: только латиница, цифры и символы, минимум 3 знака")
    salt = secrets.token_hex(16)
    with _conn() as c:
        c.execute("update users set pass_hash=?, salt=? where id=?",
                  (_hash(password, salt), salt, user_id))
        if keep_device:
            c.execute("delete from devices where user_id=? and token<>?", (user_id, keep_device))
        else:
            c.execute("delete from devices where user_id=?", (user_id,))
        if keep_session:
            c.execute("delete from sessions where user_id=? and sid<>?", (user_id, keep_session))
        else:
            c.execute("delete from sessions where user_id=?", (user_id,))



def delete_user(user_id: int) -> None:
    with _conn() as c:
        c.execute("delete from users where id=? and is_admin=0", (user_id,))
        c.execute("delete from devices where user_id=?", (user_id,))
        c.execute("delete from sessions where user_id=?", (user_id,))


def list_users() -> list[dict]:
    with _conn() as c:
        rows = c.execute(
            "select u.id, u.username, u.is_admin, u.created, u.active,"
            " (select count(*) from devices d where d.user_id=u.id) devices,"
            " coalesce(u.weekly_limit_sec, 0), coalesce(u.device_limit, ?),"
            " coalesce(u.email, '')"
            " from users u order by u.id", (DEVICE_LIMIT,)).fetchall()
    return [{"id": r[0], "username": r[1], "is_admin": bool(r[2]), "created": r[3],
             "active": bool(r[4]), "devices": r[5], "weekly_limit_sec": r[6],
             "device_limit": r[7], "email": r[8]} for r in rows]


# ---------------------------------------------------------------- почта
def valid_email(value: str) -> bool:
    """Проверка без фанатизма: одна собака, точка в домене, без пробелов."""
    v = (value or "").strip()
    if not v or len(v) > 120 or " " in v or v.count("@") != 1:
        return False
    name, _, domain = v.partition("@")
    return bool(name) and "." in domain and not domain.startswith(".") \
        and not domain.endswith(".")


def set_email(user_id: int, email: str) -> None:
    with _conn() as c:
        c.execute("update users set email=? where id=?", ((email or "").strip()[:120], user_id))


def get_email(user_id: int) -> str:
    with _conn() as c:
        r = c.execute("select coalesce(email, '') from users where id=?", (user_id,)).fetchone()
    return r[0] if r else ""


# ---------------------------------------------------------------- смена пароля по почте
RESET_TTL = 3600           # ссылка живёт час
RESET_COOLDOWN = 120       # не чаще одного письма в две минуты на учётку


def reset_recently_asked(user_id: int) -> bool:
    """Защита от того, чтобы кнопкой «забыли пароль» заваливали чужой ящик."""
    with _conn() as c:
        r = c.execute("select max(created) from resets where user_id=?", (user_id,)).fetchone()
    return bool(r and r[0] and time.time() - r[0] < RESET_COOLDOWN)


def new_reset(user_id: int) -> str:
    """Одноразовая ссылка на смену пароля. Прежние ссылки этого человека гасим."""
    token = secrets.token_urlsafe(32)
    now = time.time()
    with _conn() as c:
        c.execute("delete from resets where expires < ? or user_id = ?", (now, user_id))
        c.execute("insert into resets(token, user_id, created, expires, used)"
                  " values(?,?,?,?,0)", (token, user_id, now, now + RESET_TTL))
    return token


def reset_user(token: str) -> dict | None:
    """Чья это ссылка — если она вообще ещё годится. Ничего не расходует."""
    with _conn() as c:
        r = c.execute("select user_id, expires, used from resets where token=?",
                      (token or "",)).fetchone()
        if not r or r[2] or r[1] < time.time():
            return None
        u = c.execute("select id, username, coalesce(email,'') from users"
                      " where id=? and active=1", (r[0],)).fetchone()
    return {"id": u[0], "username": u[1], "email": u[2]} if u else None


def use_reset(token: str, password: str) -> dict | None:
    """Поставить новый пароль по ссылке. Ссылка сгорает, все устройства отключаются."""
    u = reset_user(token)
    if not u:
        return None
    set_password(u["id"], password)
    with _conn() as c:
        c.execute("update resets set used=? where token=?", (time.time(), token))
    return u


def set_limit(user_id: int, seconds: int) -> None:
    with _conn() as c:
        c.execute("update users set weekly_limit_sec=? where id=?", (max(0, int(seconds)), user_id))


def get_limit(user_id: int) -> int:
    with _conn() as c:
        r = c.execute("select coalesce(weekly_limit_sec, 0) from users where id=?",
                      (user_id,)).fetchone()
    return r[0] if r else 0


def user_by_name(username: str) -> dict | None:
    with _conn() as c:
        r = c.execute("select id, username, pass_hash, salt, is_admin, active"
                      " from users where username=?", (username.strip().lower(),)).fetchone()
    if not r:
        return None
    return {"id": r[0], "username": r[1], "pass_hash": r[2], "salt": r[3],
            "is_admin": bool(r[4]), "active": bool(r[5])}


def user_by_id(user_id: int) -> dict | None:
    with _conn() as c:
        r = c.execute("select id, username, is_admin, active from users where id=?",
                      (user_id,)).fetchone()
    return {"id": r[0], "username": r[1], "is_admin": bool(r[2]), "active": bool(r[3])} if r else None


# ---------------------------------------------------------------- капча
def new_captcha() -> dict:
    a, b = secrets.randbelow(8) + 2, secrets.randbelow(8) + 2
    cid = secrets.token_urlsafe(9)
    with _conn() as c:
        c.execute("delete from captchas where created < ?", (time.time() - CAPTCHA_TTL,))
        c.execute("insert into captchas(id, answer, created) values(?,?,?)",
                  (cid, str(a + b), time.time()))
    return {"id": cid, "question": f"Сколько будет {a} + {b}?"}


def check_captcha(cid: str, answer: str) -> bool:
    if not cid or answer is None:
        return False
    with _conn() as c:
        r = c.execute("select answer, created from captchas where id=?", (cid,)).fetchone()
        c.execute("delete from captchas where id=?", (cid,))   # одноразовая
    if not r or r[1] < time.time() - CAPTCHA_TTL:
        return False
    return str(answer).strip() == r[0]


# ---------------------------------------------------------------- антиперебор
def fails_count(key: str) -> int:
    now = time.time()
    with _conn() as c:
        c.execute("delete from login_fails where ts < ?", (now - LOGIN_WINDOW,))
        return c.execute("select count(*) from login_fails where key=?", (key,)).fetchone()[0]


def _note_fail(key: str) -> None:
    with _conn() as c:
        c.execute("insert into login_fails(key, ts) values(?,?)", (key, time.time()))


def login_status(username: str, ip: str = "") -> dict:
    """Сколько попыток осталось и нужна ли капча — до ввода пароля."""
    n = fails_count(f"{username.strip().lower()}|{ip}")
    return {"used": n, "left": max(0, LOGIN_MAX_FAILS - n),
            "need_captcha": n >= CAPTCHA_AFTER, "locked": n >= LOGIN_MAX_FAILS}


def check_login(username: str, password: str, ip: str = "",
                captcha_id: str = "", captcha_answer: str = "") -> dict:
    """Всегда словарь: ok + сколько попыток осталось + нужна ли капча дальше."""
    key = f"{username.strip().lower()}|{ip}"
    st = login_status(username, ip)
    if st["locked"]:
        return {"ok": False, "reason": "locked", **st}
    if st["need_captcha"] and not check_captcha(captcha_id, captcha_answer):
        _note_fail(key)
        st = login_status(username, ip)
        return {"ok": False, "reason": "captcha", **st}

    u = user_by_name(username)
    ok = bool(u and u["active"] and password
              and secrets.compare_digest(_hash(password, u["salt"]), u["pass_hash"]))
    if not ok:
        _note_fail(key)
        st = login_status(username, ip)
        return {"ok": False, "reason": "creds", **st}

    with _conn() as c:                      # удачный вход обнуляет счётчик
        c.execute("delete from login_fails where key=?", (key,))
    return {"ok": True, "user": {"id": u["id"], "username": u["username"],
                                 "is_admin": u["is_admin"]},
            "left": LOGIN_MAX_FAILS, "need_captcha": False, "locked": False}


# ---------------------------------------------------------------- токены устройств
# Сколько устройств одного рода можно держать одному человеку. Смысл не в жадности:
# ключ на каждом устройстве — это отдельный вход, и когда их десятки, никто уже
# не помнит, какие живые. Лишние надо убирать руками, осознанно.
DEVICE_LIMIT = 5
DEVICE_KINDS = ("windows", "android")


class TooManyDevices(Exception):
    def __init__(self, kind: str, devices: list, limit: int = 0):
        self.kind = kind
        self.devices = devices
        self.limit = limit or DEVICE_LIMIT
        super().__init__("too many devices")


def device_limit(user_id: int) -> int:
    """Сколько устройств одного рода можно этому человеку. 0 — без ограничения."""
    with _conn() as c:
        r = c.execute("select coalesce(device_limit, ?) from users where id=?",
                      (DEVICE_LIMIT, user_id)).fetchone()
    return int(r[0]) if r else DEVICE_LIMIT


def set_device_limit(user_id: int, limit: int) -> None:
    with _conn() as c:
        c.execute("update users set device_limit=? where id=?", (max(0, int(limit)), user_id))


def count_devices(user_id: int, kind: str) -> int:
    with _conn() as c:
        return c.execute("select count(*) from devices where user_id=? and kind=?",
                         (user_id, kind)).fetchone()[0]


def new_device_token(user_id: int, label: str = "", kind: str = "") -> str:
    kind = (kind or "").strip().lower()
    # Название устройства — для списка в кабинете, длиннее 60 знаков там нечего делать.
    label = ((label or "").strip() or "устройство")[:60]

    # Тот же компьютер, вошедший заново, — это НЕ новое устройство. Раньше каждый
    # вход заводил отдельный ключ, и один ноутбук занимал все пять мест: человек
    # видел «уже подключено 5 компьютеров», а в списке четыре раза стояло одно
    # и то же имя. Старый ключ этой машины отзываем: он больше не нужен.
    with _conn() as c:
        c.execute("delete from devices where user_id=? and kind=? and lower(label)=lower(?)",
                  (user_id, kind, label))

    limit = device_limit(user_id)
    if limit and kind in DEVICE_KINDS and count_devices(user_id, kind) >= limit:
        raise TooManyDevices(kind, [d for d in list_devices(user_id) if d["kind"] == kind], limit)
    token = secrets.token_urlsafe(24)
    with _conn() as c:
        c.execute("insert into devices(token, user_id, label, created, last_seen, kind)"
                  " values(?,?,?,?,?,?)", (token, user_id, label or "устройство",
                                           time.time(), time.time(), kind))
    return token


LOGINS_KEEP_DAYS = 90


def prune_logins() -> int:
    """Журнал входов старше 90 дней — в корзину. Зовётся при каждой записи: дёшево,
    а отдельный таймер — лишняя сущность."""
    with _conn() as c:
        return c.execute("delete from logins where ts < ?",
                         (time.time() - LOGINS_KEEP_DAYS * 86400,)).rowcount


def note_login(user_id: int, username: str, ip: str, kind: str, device: str,
               ok: bool, reason: str = "") -> None:
    """Журнал входов. Не роняем вход, если записать не вышло."""
    try:
        prune_logins()
        with _conn() as c:
            c.execute("insert into logins(ts, user_id, username, ip, kind, device, ok, reason)"
                      " values(?,?,?,?,?,?,?,?)",
                      (time.time(), user_id or 0, username, ip, kind, device,
                       1 if ok else 0, reason))
    except Exception:
        pass


def logins(limit: int = 200, user_id: int | None = None) -> list[dict]:
    with _conn() as c:
        sql = "select ts, user_id, username, ip, kind, device, ok, reason from logins"
        args: list = []
        if user_id is not None:
            sql += " where user_id = ?"
            args.append(user_id)
        sql += " order by ts desc limit ?"
        args.append(limit)
        rows = c.execute(sql, args).fetchall()
    keys = ["ts", "user_id", "username", "ip", "kind", "device", "ok", "reason"]
    return [dict(zip(keys, r)) for r in rows]


def user_by_token(token: str) -> dict | None:
    if not token:
        return None
    with _conn() as c:
        r = c.execute("select user_id from devices where token=?", (token,)).fetchone()
        if not r:
            return None
        c.execute("update devices set last_seen=? where token=?", (time.time(), token))
    u = user_by_id(r[0])
    return u if u and u["active"] else None


def note_app_version(token: str, version: str) -> None:
    """Запомнить, какая сборка работает на этом устройстве."""
    version = (version or "").strip()[:40]
    if not token or not version:
        return
    try:
        with _conn() as c:
            c.execute("update devices set app_version=? where token=?", (version, token))
    except Exception:
        pass


def list_devices(user_id: int) -> list[dict]:
    with _conn() as c:
        rows = c.execute("select token, label, created, last_seen, coalesce(kind,''),"
                         " coalesce(app_version,'')"
                         " from devices where user_id=? order by last_seen desc",
                         (user_id,)).fetchall()
    return [{"token_tail": r[0][-6:], "label": r[1], "created": r[2], "last_seen": r[3],
             "kind": r[4], "app_version": r[5]} for r in rows]


def revoke_device(user_id: int, token_tail: str) -> bool:
    """Отозвать СВОЁ устройство. Чужое не найдётся — вернём False, а не молчаливое «ок»."""
    with _conn() as c:
        cur = c.execute("delete from devices where user_id=? and token like ?",
                        (user_id, "%" + token_tail))
        return cur.rowcount > 0


# ---------------------------------------------------------------- сессии кабинета
def new_session(user_id: int) -> str:
    sid = secrets.token_urlsafe(32)
    now = time.time()
    with _conn() as c:
        c.execute("delete from sessions where expires < ?", (now,))
        c.execute("insert into sessions(sid, user_id, created, expires) values(?,?,?,?)",
                  (sid, user_id, now, now + SESSION_TTL))
    return sid


def user_by_session(sid: str) -> dict | None:
    if not sid:
        return None
    with _conn() as c:
        r = c.execute("select user_id, expires from sessions where sid=?", (sid,)).fetchone()
    if not r or r[1] < time.time():
        return None
    u = user_by_id(r[0])
    return u if u and u["active"] else None


def drop_session(sid: str) -> None:
    with _conn() as c:
        c.execute("delete from sessions where sid=?", (sid,))


def ensure_admin(username: str, password: str) -> int:
    """Первый запуск: заводим владельца, если пользователей ещё нет."""
    init()
    with _conn() as c:
        n = c.execute("select count(*) from users").fetchone()[0]
    if n:
        u = user_by_name(username)
        return u["id"] if u else 0
    return create_user(username, password, is_admin=True)
