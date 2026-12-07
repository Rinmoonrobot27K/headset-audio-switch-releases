@echo off
cd /d "%~dp0"
echo Stopping HeadsetAudioSwitch...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0stop.ps1"
echo Done.
timeout /t 2 /nobreak >nul
