@echo off
setlocal EnableExtensions
rem ============================================================
rem  lsp.cmd -- LockShowPaper lifecycle helper
rem  Usage: lsp.cmd start | stop | status | restore | policy
rem  Requires: bin\LockShow.exe (run build.cmd first)
rem  PsExec64.exe is NOT bundled. Put it anywhere and either:
rem    - set LSP_PSEXEC=full\path\to\PsExec64.exe
rem    - or place it in tools\PsExec64.exe / PATH / Sysinternals default
rem ============================================================
set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
if defined LSP_EXE (set "EXE=%LSP_EXE%") else (set "EXE=%ROOT%\bin\LockShow.exe")
if "%~1"=="" goto usage
if /i "%~1"=="start" goto do_start
if /i "%~1"=="stop" goto do_stop
if /i "%~1"=="status" goto do_status
if /i "%~1"=="restore" goto do_restore
if /i "%~1"=="policy" goto do_policy
goto usage

:need_exe
if exist "%EXE%" goto :eof
echo [LSP] executable not found: %EXE%
echo [LSP] run build.cmd first, or set LSP_EXE to an existing LockShow.exe
exit /b 1

:find_psexec
set "PE=%LSP_PSEXEC%"
if not defined PE if exist "%ProgramFiles%\Sysinternals\PsExec64.exe" set "PE=%ProgramFiles%\Sysinternals\PsExec64.exe"
if not defined PE if exist "%ROOT%\tools\PsExec64.exe" set "PE=%ROOT%\tools\PsExec64.exe"
if defined PE goto :eof
for %%I in (PsExec64.exe) do if not "%%~$PATH:I"=="" set "PE=%%~$PATH:I"
if defined PE goto :eof
echo [LSP] PsExec64.exe not found (third-party binary is not bundled).
echo [LSP] Download Sysinternals PsExec yourself, then set:
echo [LSP]   set LSP_PSEXEC=C:\path\to\PsExec64.exe
exit /b 1

:do_start
call :need_exe || exit /b 1
net session >nul 2>&1
if errorlevel 1 (
  echo [LSP] please run from an elevated command prompt
  exit /b 1
)
call :find_psexec || exit /b 1
echo [LSP] applying lock-screen policy (NoLockScreen=1) ...
"%EXE%" --lockpolicy-apply
if errorlevel 1 echo [LSP] WARN: policy apply failed; see C:\ProgramData\LockShowPaper\install.log
echo [LSP] starting overlay as SYSTEM on Winlogon desktop ...
taskkill /F /IM LockShow.exe /T >nul 2>&1
ping -n 2 127.0.0.1 >nul
"%PE%" -accepteula -s -i 1 -d "%EXE%"
echo [LSP] started. Press Win+L to test.
exit /b 0

:do_stop
echo [LSP] stopping LockShow.exe ...
taskkill /F /IM LockShow.exe /T >nul 2>&1
echo [LSP] stopped.
exit /b 0

:do_status
call :need_exe || exit /b 1
echo === LockShow process ===
tasklist /FI "IMAGENAME eq LockShow.exe"
echo === lock-screen policy ===
"%EXE%" --lockpolicy-status
exit /b 0

:do_restore
call :need_exe || exit /b 1
net session >nul 2>&1
if errorlevel 1 (
  echo [LSP] please run from an elevated command prompt
  exit /b 1
)
"%EXE%" --lockpolicy-restore
taskkill /F /IM LockShow.exe /T >nul 2>&1
echo [LSP] restored lock-screen policy and stopped overlay.
exit /b 0

:do_policy
call :need_exe || exit /b 1
"%EXE%" --lockpolicy-status
exit /b 0

:usage
echo Usage: lsp.cmd ^<start^|stop^|status^|restore^|policy^>
echo   start    apply NoLockScreen policy and launch overlay via PsExec (admin)
echo   stop     stop the overlay process
echo   status   show overlay process and policy status
echo   restore  restore original lock-screen policy and stop overlay (admin)
echo   policy   show lock-screen policy status only
echo.
echo Env overrides: LSP_EXE=path\to\LockShow.exe  LSP_PSEXEC=path\to\PsExec64.exe
exit /b 1
