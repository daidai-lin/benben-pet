@echo off
setlocal
cd /d "%~dp0"
title benben-pet build
echo Building benben-pet v1.0, please wait...
echo.
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" goto nocsc
if not exist "src\Program.cs" goto nosrc
"%CSC%" /nologo /target:winexe /out:"%~dp0benben-pet.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "src\Program.cs" > build.log 2>&1
if errorlevel 1 goto fail
echo Build OK. Creating desktop shortcut...
powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop')+'\benben-pet.lnk');$s.TargetPath='%~dp0benben-pet.exe';$s.WorkingDirectory='%~dp0';$s.Save()"
echo Starting benben-pet...
start "" "%~dp0benben-pet.exe"
echo.
echo Done. If the pet did not appear, check the tray area.
pause
exit /b 0
:nocsc
echo ERROR: csc.exe not found. .NET Framework 4.8 is required.
pause
exit /b 1
:nosrc
echo ERROR: src\Program.cs not found. Extract the whole zip first.
pause
exit /b 1
:fail
echo Build FAILED. Compiler output:
echo --------------------------------
type build.log
echo --------------------------------
echo Please screenshot this window and send it to Benben.
pause
exit /b 1
