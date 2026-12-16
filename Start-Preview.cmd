@echo off
setlocal
pushd "%~dp0"
if exist "publish\PowerModes\Tray\PowerModes.Tray.exe" (
    start "" "publish\PowerModes\Tray\PowerModes.Tray.exe" --dry-run --settings
    popd
    exit /b 0
)
dotnet build PowerModes.slnx -c Release --nologo -v q
if errorlevel 1 (
    pause
    popd
    exit /b 1
)
start "" "src\PowerModes.Tray\bin\Release\net10.0-windows\PowerModes.Tray.exe" --dry-run --settings
popd
