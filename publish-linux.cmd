@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0scripts\publish.ps1" -Runtime linux-x64
if errorlevel 1 exit /b 1
echo [SUCCESS] linux-x64 publish completed: artifacts\publish\linux-x64
exit /b 0
