@echo off
rem Rebuild MonitorSetup.exe (embeds ..\Monitor.exe as payload)
setlocal
cd /d "%~dp0"
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
 /win32manifest:..\src\app.manifest /win32icon:..\src\app.ico ^
 /out:..\MonitorSetup.exe ^
 /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
 Setup.cs SetupInfo.cs ^
 /resource:..\Monitor.exe,payload /resource:..\src\app.ico,appicon
if errorlevel 1 ( echo Build failed & exit /b 1 )
echo Build OK: %~dp0..\MonitorSetup.exe
