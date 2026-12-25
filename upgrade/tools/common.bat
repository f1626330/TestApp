@echo off
rem ===========================================================================
rem  common.bat - shared setup for upgrade.bat / rollback.bat (internal use)
rem  CALL-ed by them; exports: PKG ROOT SD STAMP DT BAK DB OUT ERR
rem ===========================================================================

rem ---- sub command dispatch ------------------------------------------------
rem  call "%CMN%"             -> export the variables below
rem  call "%CMN%" admin       -> require elevation
rem  call "%CMN%" sql F W     -> run sql file F in work dir W
if /i "%~1"=="admin" goto :need_admin
if /i "%~1"=="sql" goto :run_sql

set "PKG=%~dp0.."
for %%I in ("%PKG%") do set "PKG=%%~fI"
if not defined ROOT for %%I in ("%PKG%\..") do set "ROOT=%%~fI"

set "OUT=%TEMP%\testapp_upgrade.out"
set "ERR=%TEMP%\testapp_upgrade.err"
set "SD=%PKG%\sql"
if not defined DB set "DB=C:\ProgramData\PMI\Cache\ISWCache.db"
rem region independent: STAMP = backup folder suffix, DT = readable time
for /f "tokens=1,2 delims=|" %%A in ('powershell -NoProfile -Command "'{0:yyyyMMddHHmmss}|{0:yyyy-MM-dd HH:mm:ss}' -f (Get-Date)"') do (
    set "STAMP=%%A"
    set "DT=%%B"
)
if not defined STAMP (
    echo [ERROR] cannot read the system time
    exit /b 1
)
set "BAK=%ROOT%\backup_%STAMP%"
goto :eof

rem ---- require elevation ---------------------------------------------------
:need_admin
net session >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Administrator rights are required. Right click -^> Run as administrator.
    exit /b 1
)
goto :eof

rem ---- sql F W : run sql file F in work dir W -----------------------------
:run_sql
pushd "%~3"
"%PKG%\tools\sqlite3.exe" "%DB%" ".read %~2" >"%OUT%" 2>"%ERR%"
set "RC=%ERRORLEVEL%"
popd
if not "%RC%"=="0" (
    echo [ERROR] sqlite3 failed ^(exit %RC%^) while running %~nx2
    if exist "%ERR%" type "%ERR%"
    if exist "%OUT%" type "%OUT%"
    exit /b 1
)
goto :eof
