#!/bin/bash
# Сборка Windows-клиента на Linux + проверка, что в него не попали методы,
# которых нет в .NET Framework на самой Windows. Именно на этом программа
# падала молча: компилятор mono знает методы новее, чем есть у пользователя.
set -e
cd "$(dirname "$0")"
MONO=/usr/lib/mono/4.5

# Номер версии растёт на каждой сборке: он попадает и в программу, и в имя файла
# на сайте. Одинаковые имена уже приводили к тому, что человек скачивал старое.
VER=$(cat VERSION 2>/dev/null || echo "1.0")
VER=$(python3 -c "
v = '$VER'.strip().split('.')
print('%s.%d' % (v[0], int(v[1]) + 1))
")
echo "$VER" > VERSION
echo "версия сборки: $VER"

# Отметка о сборке: по ней программа понимает, что на сервере лежит версия новее.
# Время файла для этого не годится — при скачивании оно становится временем загрузки.
VT_VER="$VER" python3 - <<'PYEOF'
import io, time, datetime
from zoneinfo import ZoneInfo
now = int(time.time())
# Время стамбульское — такое же, как в имени файла на сайте. Пока здесь стояло
# время сервера (UTC), в программе было 11:20, а в имени файла 14:20, и человек
# не мог понять, ту ли версию он поставил.
when = datetime.datetime.now(ZoneInfo("Europe/Istanbul")).strftime("%d.%m.%Y %H:%M")
import os
ver = os.environ.get("VT_VER", "1.0")
io.open("src/Build.cs", "w", encoding="utf-8").write(
    "// Отметка о сборке. Файл переписывается build.sh при каждой сборке.\n"
    "using System.Reflection;\n"
    "[assembly: AssemblyVersion(\"%s.0.0\")]\n"
    "[assembly: AssemblyFileVersion(\"%s.0.0\")]\n"
    "namespace VoiceType\n{\n    static class Build\n    {\n"
    "        public const long Stamp = %d;\n"
    "        public const string When = \"%s\";\n"
    "        public const string Version = \"%s\";\n"
    "    }\n}\n" % (ver, ver, now, when, ver))
PYEOF

# -win32icon: тот же знак, что на сайте — иначе в проводнике и на панели задач
# программа выглядит безымянным файлом.
mcs -target:winexe -out:VoiceType.exe src/*.cs -win32icon:voicetype.ico \
    -r:$MONO/System.Windows.Forms.dll -r:$MONO/System.Drawing.dll \
    -r:$MONO/System.Net.Http.dll -r:$MONO/System.Web.Extensions.dll

echo "--- проверка на методы, которых нет в .NET Framework 4.8 ---"
IL=$(mktemp); monodis --output="$IL" VoiceType.exe
BAD=0
check() {   # шаблон | человеческое описание
    if grep -qF "$1" "$IL"; then
        echo "  ЗАПРЕЩЕНО: $2"
        BAD=1
    fi
}
check "string::Split(char)"                   "String.Split(char) — в .NET Framework такого нет"
check "string::Split(char, valuetype"         "String.Split(char, options) — в .NET Framework такого нет"
check "string::Contains(char)"                "String.Contains(char) — только .NET Core"
check "string::StartsWith(char)"              "String.StartsWith(char) — только .NET Core"
check "string::EndsWith(char)"                "String.EndsWith(char) — только .NET Core"
check "string::Replace(string, string, valuetype" "String.Replace с режимом сравнения — только .NET Core"
check "string::Join(char,"                    "String.Join(char) — только .NET Core"
check "string::Trim(char)"                    "String.Trim(char) — только .NET Core"
check "string::TrimEnd(char)"                 "String.TrimEnd(char) — в .NET Framework только TrimEnd(char[])"
check "string::TrimStart(char)"               "String.TrimStart(char) — в .NET Framework только TrimStart(char[])"
check "string::Concat(System.ReadOnlySpan"    "Concat со span — только .NET Core"
check "string::IndexOf(char, valuetype"       "IndexOf с режимом сравнения — только .NET Core"
check "System.HashCode"                       "HashCode — только .NET Core"
check "System.MathF"                          "MathF — только .NET Core"
check "System.Index"                          "Index/диапазоны — только .NET Core"
check "System.Range"                          "Index/диапазоны — только .NET Core"
rm -f "$IL"
[ $BAD -eq 0 ] && echo "  чисто" || { echo "СБОРКА НЕ ГОДИТСЯ ДЛЯ WINDOWS"; exit 1; }

echo "--- самопроверка ---"
mono VoiceType.exe --selftest | tail -3
