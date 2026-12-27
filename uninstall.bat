@echo off
setlocal
cd /d "%~dp0"
title benben-pet uninstall
echo This will remove benben-pet autostart, desktop shortcut and program files.
echo Your settings in %USERPROFILE%\.benben will be kept.
set /p OK=Type Y to continue: 
if /i not "%OK%"=="Y" exit /b 0
taskkill /im benben-pet.exe /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v benben-pet /f >nul 2>&1
del "%USERPROFILE%\Desktop\benben-pet.lnk" >nul 2>&1
del benben-pet.exe build.log >nul 2>&1
echo Uninstalled. You can delete this folder now.
pause
exit /b 0
