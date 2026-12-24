@echo off
setlocal
if not defined LOCALAPPDATA exit /b 1
set "DREAMFLOW_DATA=%LOCALAPPDATA%\DreamFlow.Alpha4Preview"
start "" "%~dp0DreamFlow.exe"
endlocal
