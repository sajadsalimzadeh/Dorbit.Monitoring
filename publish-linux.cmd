@echo off
setlocal
pushd "%~dp0"
if errorlevel 1 exit /b 1

dotnet publish src/Dorbit.Monitoring -c Release -r linux-x64 --self-contained false -o artifacts/publish/linux-x64
if errorlevel 1 (
    echo.
    echo [ERROR] Linux x64 publish failed!
    popd
    pause
    exit /b 1
)

echo.
echo [SUCCESS] Linux x64 publish completed: artifacts\publish\linux-x64
explorer.exe "%CD%\artifacts\publish\linux-x64"
popd
exit /b 0
