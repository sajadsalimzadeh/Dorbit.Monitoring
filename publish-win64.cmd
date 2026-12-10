@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0scripts\publish.ps1" -Runtime win-x64
if errorlevel 1 exit /b 1
echo [SUCCESS] win-x64 publish completed: artifacts\publish\win-x64
exit /b 0
