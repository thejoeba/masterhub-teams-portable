@echo off
rem Installs masterhub-teams-portable for this Windows user: no admin, no PowerShell.
rem   setup.cmd            install; an existing OpenMasterHUB config.toml is left alone and the
rem                        Teams config is written beside it (config.omh-teams.toml)
rem   setup.cmd /replace   install, backing up an existing config.toml and replacing it
rem Run it again to update; uninstall.cmd removes everything it put in place.
setlocal
cd /d "%~dp0"
set "DEST=%LOCALAPPDATA%\omh-teams"
set "CONF=%APPDATA%\openmasterhub"
set "STARTUP=%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup"
set "LAUNCHER=%STARTUP%\MasterHUB Teams.cmd"

if not exist "agent\omh-agent.exe" (
    echo Run setup.cmd from the unzipped omh-teams folder.
    exit /b 1
)
if not exist "%LOCALAPPDATA%\OpenMasterHUB\masterhubd.exe" (
    echo Note: OpenMasterHUB doesn't seem to be installed for this user. Install it first for the keys to work.
)

echo Stopping an older copy, if one is running...
taskkill /f /im omh-agent.exe >nul 2>nul
taskkill /f /im omh-winaudio.exe >nul 2>nul

echo Copying to %DEST%
if exist "%DEST%\agent" rmdir /s /q "%DEST%\agent"
xcopy /e /i /q /y agent "%DEST%\agent" >nul || goto :fail
xcopy /e /i /q /y config "%DEST%\config" >nul || goto :fail
copy /y omh-winaudio.exe "%DEST%" >nul || goto :fail
copy /y uninstall.cmd "%DEST%" >nul || goto :fail
copy /y README.md "%DEST%" >nul

echo Installing icons into %CONF%\icons
xcopy /e /i /q /y config\icons "%CONF%\icons" >nul || goto :fail

echo Installing the config
set "REPLACE="
if /i "%~1"=="/replace" set "REPLACE=--replace"
if exist "%DEST%\agent\setup.log" del "%DEST%\agent\setup.log"
start "" /wait "%DEST%\agent\omh-agent.exe" --install-config "%DEST%\config" %REPLACE%
set RC=%ERRORLEVEL%
if exist "%DEST%\agent\setup.log" type "%DEST%\agent\setup.log"
if "%RC%"=="1" goto :fail
if "%RC%"=="2" (
    echo.
    echo You already had an OpenMasterHUB config.toml, so it was left as it is and the Teams
    echo config was written beside it as config.omh-teams.toml. To switch to the Teams config,
    echo run:  setup.cmd /replace   ^(your current config.toml is backed up first^)
    echo.
)

echo Adding "MasterHUB Teams" to your Startup folder
(
    echo @rem Starts masterhub-teams-portable at sign-in. Remove it with %DEST%\uninstall.cmd
    echo @start "" "%DEST%\omh-winaudio.exe"
    echo @start "" "%DEST%\agent\omh-agent.exe"
) > "%LAUNCHER%" || goto :fail

if "%OMH_NO_START%"=="1" (
    echo Not starting it now ^(OMH_NO_START=1^).
) else (
    echo Starting it now
    start "" "%DEST%\omh-winaudio.exe"
    start "" "%DEST%\agent\omh-agent.exe"
)
echo.
echo Done. Logs: %DEST%\omh-winaudio.log and %LOCALAPPDATA%\openmasterhub\omh-agent.log
exit /b 0

:fail
echo Setup failed.
exit /b 1
