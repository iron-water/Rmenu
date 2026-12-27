@echo off
setlocal EnableExtensions DisableDelayedExpansion
if not exist "%~dp0Rmemu.exe" (
    echo Rmemu.exe is missing. Keep this launcher in the published folder. 1>&2
    exit /b 1
)
start "" /D "%~dp0." "%~dp0Rmemu.exe" --classic
