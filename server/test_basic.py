#!/usr/bin/env python3
"""Basic checks without network and without real keys. Run: python3 server/test_basic.py"""
import os
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
os.chdir(HERE)
sys.path.insert(0, str(HERE))
os.environ.update(VOICETYPE_TOKEN="test", USAGE_DB=os.path.join(tempfile.mkdtemp(), "t.db"),
                  VOICETYPE_DICT=str(HERE / "dictionary.txt"), ADMIN_USER="", ADMIN_PASSWORD="")
import app  # noqa: E402

CASES = [
    (app.apply_dictionary("Кирем, привет.", "ru"), "Керем, привет."),
    (app.apply_dictionary("Спроси у Керема.", "ru"), "Спроси у Керема."),
    (app.apply_dictionary("Керем bugün gelecek.", "tr"), "Kerem bugün gelecek."),
    (app.apply_dictionary("открой гитхаб", "ru"), "открой GitHub"),
    (app.fix_please("Проверь просто эту почту", "ru"), "Проверь, пожалуйста, эту почту"),
    (app.fix_please("просто отправь письмо", "ru"), "просто отправь письмо"),
]
bad = [(got, want) for got, want in CASES if got != want]
for got, want in bad:
    print("FAIL", repr(got), "!=", repr(want))
print(f"{len(CASES) - len(bad)} ok, {len(bad)} failed")
sys.exit(bool(bad))
