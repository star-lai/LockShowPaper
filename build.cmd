@echo off
rem ============================================================
rem  build.cmd -- compile LockShow.exe (LockShowPaper)
rem  Requires only the .NET Framework 4.x csc.exe (ships with Windows).
rem  Output: .\bin\LockShow.exe  (bin\ is git-ignored)
rem ============================================================
setlocal
set "PD=%~dp0"
if "%PD:~-1%"=="\" set "PD=%PD:~0,-1%"
set "OUT=%PD%\bin"
if not exist "%OUT%" mkdir "%OUT%"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [BUILD] csc.exe not found - .NET Framework 4.x is required
  exit /b 1
)

echo [BUILD] compiling ...
"%CSC%" /nologo /codepage:65001 /target:winexe /win32icon:"%PD%\lsp.ico" /out:"%OUT%\LockShow.exe" ^
  /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Management.dll ^
  "%PD%\LockOverlay.cs" "%PD%\NoLockScreen.cs" "%PD%\MiniJson.cs" "%PD%\LayoutMgr.cs" ^
  "%PD%\SettingsUI.cs" "%PD%\ScreenMapEditor.cs" "%PD%\MfDecoder.cs" "%PD%\AppConfig.cs" ^
  1>"%OUT%\build.log" 2>&1

set "RC=%ERRORLEVEL%"
type "%OUT%\build.log"
if not "%RC%"=="0" (
  echo [BUILD] FAILED rc=%RC%
  exit /b %RC%
)
echo [BUILD] OK -^> %OUT%\LockShow.exe
endlocal
