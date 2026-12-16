@echo off
if not exist "%ProgramFiles%\PowerModes\Tray\PowerModes.Tray.exe" (
    echo PowerModes is not installed. Use Start-Preview.cmd for simulation.
    pause
    exit /b 1
)
start "" "%ProgramFiles%\PowerModes\Tray\PowerModes.Tray.exe" --installed --settings
