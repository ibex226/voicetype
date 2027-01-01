@echo off
rem Снимает блокировку "файл скачан из интернета" и запускает программу.
cd /d "%~dp0"
powershell -NoProfile -Command "Unblock-File -Path '.\VoiceType.exe'" 2>nul
start "" "VoiceType.exe"
exit
