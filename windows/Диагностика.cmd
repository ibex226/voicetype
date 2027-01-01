@echo off
chcp 65001 >nul
cd /d "%~dp0"
set OUT=diagnostics.txt
echo VoiceType - diagnostics > "%OUT%"
ver >> "%OUT%"
echo. >> "%OUT%"
echo --- .NET Framework --- >> "%OUT%"
reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release >> "%OUT%" 2>&1
echo. >> "%OUT%"
echo --- file --- >> "%OUT%"
dir VoiceType.exe >> "%OUT%" 2>&1
echo. >> "%OUT%"
echo --- blocked by Windows? --- >> "%OUT%"
powershell -NoProfile -Command "Get-Item -Path .\VoiceType.exe -Stream * | Select-Object Stream | Out-String" >> "%OUT%" 2>&1
powershell -NoProfile -Command "Unblock-File -Path .\VoiceType.exe" 2>nul
echo. >> "%OUT%"
echo --- selftest --- >> "%OUT%"
VoiceType.exe --selftest >> "%OUT%" 2>&1
echo exit code: %errorlevel% >> "%OUT%"
echo. >> "%OUT%"
echo --- start.log --- >> "%OUT%"
type "%APPDATA%\VoiceType\start.log" >> "%OUT%" 2>&1
notepad "%OUT%"
