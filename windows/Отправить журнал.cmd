@echo off
chcp 65001 >nul
cd /d "%~dp0"
VoiceType.exe --sendlog > sendlog.txt 2>&1
type sendlog.txt
echo.
pause
