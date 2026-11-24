@echo off
rem ============================================================================
rem Start the API under "dotnet watch".
rem Usage: double-click, or run bat\startup.bat from any folder.
rem
rem 1) Default target framework: net8.0 (all projects target net8.0;net10.0).
rem    "dotnet watch" resolves the TFM itself, so -f/--framework must be given
rem    to dotnet watch. Arguments after "--" only reach the application, which
rem    is why "run -- --framework net8.0" still prompts "select the target
rem    framework". Override with: set DSP_FRAMEWORK=net10.0
rem
rem 2) cd /d "%~dp0"
rem    Anchor the working directory to this script's folder so the relative
rem    --project path works when launched from the repo root or elsewhere.
rem
rem 3) Port preflight (port comes from ZR.Admin.WebApi\Properties\
rem    launchSettings.json, applicationUrl http://localhost:8888).
rem    Only ONE process can listen on it: if a previous instance is still alive
rem    (a leftover "dotnet watch" child from a window closed with the X button,
rem    a second startup.bat, or a manually started API) Kestrel dies with
rem    "Failed to bind to address http://[::]:8888: address already in use".
rem    Report the owning PID instead of that stack trace. Keep PORT in sync if
rem    applicationUrl changes.
rem
rem 4) bat\init-run.bat does NOT listen on any port: --initdb returns before
rem    the web host starts and --urls http://localhost:0 is only a fallback, so
rem    it never conflicts with this script. A port error means another API
rem    instance, not initdb.
rem
rem IMPORTANT: keep this file ASCII-only (cmd.exe decodes .bat with the
rem    OEM/ANSI code page; mangled trailing bytes can swallow the CRLF).
rem ============================================================================

setlocal
cd /d "%~dp0"
if not defined DSP_FRAMEWORK set "DSP_FRAMEWORK=net8.0"

set "PORT=8888"
set "OWNER="
for /f "tokens=5" %%P in ('netstat -ano -p TCP ^| findstr /r /c:":%PORT% .*LISTENING"') do set "OWNER=%%P"

if defined OWNER (
    echo [startup.bat] Port %PORT% is already in use, PID=%OWNER%.
    echo   A previous API instance is probably still running.
    echo   Check it:  tasklist /FI "PID eq %OWNER%"
    echo   Stop it :  taskkill /PID %OWNER% /T /F
    pause
    exit /b 1
)

dotnet watch --project ../ZR.Admin.WebApi --framework %DSP_FRAMEWORK% run
endlocal
