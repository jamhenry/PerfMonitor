@echo off
rem =====================================================================
rem  Monitor build script
rem  Uses only the C# compiler shipped with Windows (.NET Framework 4.x)
rem =====================================================================
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found.
    pause
    exit /b 1
)

echo [1/1] Building Monitor.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
    /win32manifest:"src\app.manifest" /win32icon:"src\app.ico" ^
    /out:"Monitor.exe" ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    "src\*.cs"
if errorlevel 1 goto :fail

echo.
echo [OK] Monitor.exe is ready.
echo.
pause
exit /b 0

:fail
echo.
echo [FAILED] See the compiler output above.
pause
exit /b 1
