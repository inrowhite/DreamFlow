@echo off
setlocal
if not defined DREAMFLOW_DATA if not defined LOCALAPPDATA exit /b 1
if not defined DREAMFLOW_DATA set "DREAMFLOW_DATA=%LOCALAPPDATA%\DreamFlow.Alpha5Preview5"
start "" "%~dp0DreamFlow.exe"
endlocal
