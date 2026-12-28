@echo off
title Building DesktopHUD...

:: Run as administrator so an elevated HUD can be closed
net session >nul 2>&1
if errorlevel 1 (
    set "SELF=%~f0"
    powershell -NoProfile -Command "Start-Process -FilePath $env:SELF -Verb RunAs"
    exit /b
)
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Core.dll"

if exist "hud.ico" (
    "%CSC%" /nologo /target:winexe /win32icon:"hud.ico" %REFS% /out:"DesktopHUD.new.exe" "DesktopHUD.cs"
) else (
    "%CSC%" /nologo /target:winexe %REFS% /out:"DesktopHUD.new.exe" "DesktopHUD.cs"
)

if %errorlevel% neq 0 (
    echo.
    echo [ERROR] Build failed! Check the line number above.
    pause
    exit /b 1
)

:: Build worked, so now swap out the old EXE
taskkill /F /IM DesktopHUD.exe >nul 2>&1
timeout /t 2 /nobreak >nul
move /y "DesktopHUD.new.exe" "DesktopHUD.exe" >nul
if errorlevel 1 (
    echo.
    echo [ERROR] DesktopHUD.exe is still locked. New build saved as DesktopHUD.new.exe
    tasklist /FI "IMAGENAME eq DesktopHUD.exe"
    pause
    exit /b 1
)

echo.
echo [OK] Build succeeded! Launching DesktopHUD.exe...
start "" "%~dp0DesktopHUD.exe"
timeout /t 2 >nul
