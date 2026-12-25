@echo off
setlocal EnableExtensions
rem ===========================================================================
rem  upgrade.bat - install the program files shipped in this package
rem
rem    upgrade.bat           run (refuses to reuse an existing backup folder)
rem    upgrade.bat /force    start a new backup even if one already exists
rem
rem  Program files : ROOT\ViewPlugins, ROOT\TestApp.GUI
rem                  (ROOT = parent folder of this package)
rem  Database      : C:\ProgramData\PMI\Cache\ISWCache.db
rem                  Config.Value of param "ViewPluginConfig"
rem  Backup        : ROOT\backup_YYYYMMDDHHMMSS
rem                  = replaced files + _manifest.txt + _ts.time
rem ===========================================================================

set "CMN=%~dp0tools\common.bat"
call "%CMN%"
call "%CMN%" admin || exit /b 1

if /i "%~1"=="/force" set "FORCE=1"

echo Package : %PKG%
echo Target  : %ROOT%
echo.

if not defined FORCE if exist "%BAK%" (
    echo [ERROR] backup folder already exists: %BAK%
    echo         Use "upgrade.bat /force" to start a new backup anyway.
    exit /b 1
)

echo [1/2] Updating program files ...
if not exist "%BAK%" mkdir "%BAK%" >nul 2>&1
rem inputs of the SQL scripts (no trailing newline on purpose);
rem _ts.time keeps the readable time, the format the trigger stores in
rem ConfigHistory.EntryTime, so rollback finds its anchor row by plain equality
set /p "=%DT%" <nul >"%SD%\_ts.time"
copy /y "%SD%\_ts.time" "%BAK%\_ts.time" >nul
set /p "=ViewPluginConfig" <nul >"%SD%\_param_name.txt"

powershell -NoProfile -ExecutionPolicy Bypass -File "%PKG%\tools\deploy.ps1" -Mode Sync -Source "%PKG%\ViewPlugins" -Target "%ROOT%\ViewPlugins" -BackupDir "%BAK%" -RelativeRoot "ViewPlugins" -Manifest "%BAK%\_manifest.txt"
if errorlevel 1 goto :fail
powershell -NoProfile -ExecutionPolicy Bypass -File "%PKG%\tools\deploy.ps1" -Mode Sync -Source "%PKG%\TestApp.GUI" -Target "%ROOT%\TestApp.GUI" -BackupDir "%BAK%" -RelativeRoot "TestApp.GUI" -Manifest "%BAK%\_manifest.txt"
if errorlevel 1 goto :fail

echo [2/2] Updating Config.ViewPluginConfig ...
call "%CMN%" sql "upgrade_config.sql" "%SD%" || goto :fail
type "%OUT%"

echo.
echo Upgrade completed.
echo Backup : %BAK%
echo Next   : start TestApp.GUI to verify the new configuration.
exit /b 0

:fail
echo.
echo [ERROR] Upgrade failed, run rollback.bat to restore the previous state.
echo Backup : %BAK%
exit /b 1
