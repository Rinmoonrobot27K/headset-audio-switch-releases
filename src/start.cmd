@echo off
cd /d "%~dp0.."
start "" "%~dp0..\HeadsetAudioSwitch.exe"
echo HeadsetAudioSwitch started.
timeout /t 2 /nobreak >nul
