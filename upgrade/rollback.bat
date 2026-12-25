@echo off
setlocal EnableExtensions
rem ===========================================================================
rem  rollback.bat - undo the last upgrade
rem
rem    rollback.bat               restore the newest backup_* folder
rem    rollback.bat /force        skip the confirmation prompt
rem    rollback.bat /remove-new   also delete the files that upgrade added
rem
rem  Files     : restored from ROOT\backup_YYYYMMDDHHMMSS\_manifest.txt
rem  Database  : Config.Value of param "ViewPluginConfig" is set back to the
rem              value recorded in ConfigHistory at that backup timestamp
rem ===========================================================================

set "CMN=%~dp0tools\common.bat"
call "%CMN%"
call "%CMN%" admin || exit /b 1

for %%A in (%*) do (
    if /i "%%~A"=="/force" set "FORCE=1"
    if /i "%%~A"=="/remove-new" set "RMTAG=-RemoveNewFiles"
)

set "BAKN="
for /f "delims=" %%D in ('dir /b /ad /o-n "%ROOT%\backup_*" 2^>nul') do if not defined BAKN set "BAKN=%%D"
if not defined BAKN (
    echo [ERROR] no backup_* folder found in %ROOT%
    exit /b 1
)
set "BAK=%ROOT%\%BAKN%"

rem _ts.time holds the readable upgrade time; older backups without it
rem are matched through the folder name instead
set "TRIM=%BAKN:backup_=%"
set "TS=%TRIM:~0,4%-%TRIM:~4,2%-%TRIM:~6,2% %TRIM:~8,2%:%TRIM:~10,2%:%TRIM:~12,2%"
if not exist "%BAK%\_ts.time" goto :ts_ready
set /p TS=<"%BAK%\_ts.time"
:ts_ready

echo Backup  : %BAK%
echo Target  : %ROOT%
echo Database: %DB%
echo Restore Config.ViewPluginConfig to the value before %TS%
if not defined FORCE (
    choice /c YN /n /m "Continue? [Y/N] "
    if errorlevel 2 exit /b 1
)

echo.
echo [1/2] Restoring program files ...
powershell -NoProfile -ExecutionPolicy Bypass -File "%PKG%\tools\deploy.ps1" -Mode Restore -Target "%ROOT%" -BackupDir "%BAK%" %RMTAG%
if errorlevel 1 goto :fail

echo [2/2] Restoring Config.ViewPluginConfig ...
set /p "=%TS%" <nul >"%SD%\_ts.time"
call "%CMN%" sql "rollback_config.sql" "%SD%" || goto :fail
type "%OUT%"

echo.
echo Rollback completed.
exit /b 0

:fail
echo.
echo [ERROR] Rollback failed, see the messages above.
exit /b 1
