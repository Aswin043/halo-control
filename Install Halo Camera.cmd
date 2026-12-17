@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-HaloCamera.ps1"
if errorlevel 1 (
    echo Halo Camera could not be installed.
    pause
    exit /b 1
)
