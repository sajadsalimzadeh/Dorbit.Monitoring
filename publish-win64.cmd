@echo off
setlocal
pushd "%~dp0"
if errorlevel 1 exit /b 1

dotnet publish src/Dorbit.Monitoring -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
if errorlevel 1 (
    echo.
    echo [ERROR] Windows x64 publish failed!
    popd
    pause
    exit /b 1
)

echo.
echo [SUCCESS] Windows x64 publish completed: artifacts\publish\win-x64
explorer.exe "%CD%\artifacts\publish\win-x64"
popd
exit /b 0
