@echo off
setlocal
if not defined LOCALAPPDATA exit /b 1
set "DREAMFLOW_DATA=%LOCALAPPDATA%\DreamFlow.Alpha4Preview3"
start "" "%~dp0DreamFlow.exe"
endlocal
