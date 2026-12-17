@echo off
rem Removes masterhub-teams-portable for this Windows user: the programs, the Startup entry,
rem the Teams config and icons. A config.toml that setup.cmd /replace backed up is put back.
setlocal
set "DEST=%LOCALAPPDATA%\omh-teams"
set "CONF=%APPDATA%\openmasterhub"
set "LAUNCHER=%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\MasterHUB Teams.cmd"

echo Stopping omh-agent and omh-winaudio
taskkill /f /im omh-agent.exe >nul 2>nul
taskkill /f /im omh-winaudio.exe >nul 2>nul

if exist "%LAUNCHER%" del "%LAUNCHER%"

if exist "%CONF%\config.before-omh-teams.toml" (
    echo Putting your old config.toml back
    copy /y "%CONF%\config.before-omh-teams.toml" "%CONF%\config.toml" >nul && del "%CONF%\config.before-omh-teams.toml"
) else (
    if exist "%CONF%\config.toml" findstr /c:"omh-teams starter config" "%CONF%\config.toml" >nul && (
        echo Removing the Teams config.toml ^(OpenMasterHUB starts fresh^)
        del "%CONF%\config.toml"
    )
)
if exist "%CONF%\config.omh-teams.toml" del "%CONF%\config.omh-teams.toml"
if exist "%CONF%\agent.toml" findstr /c:"masterhub-teams-portable" "%CONF%\agent.toml" >nul && del "%CONF%\agent.toml"
if exist "%CONF%\icons\teams" rmdir /s /q "%CONF%\icons\teams"
if exist "%CONF%\icons\home.png" del "%CONF%\icons\home.png"
if exist "%LOCALAPPDATA%\openmasterhub\omh-agent.log" del "%LOCALAPPDATA%\openmasterhub\omh-agent.log"
if exist "%LOCALAPPDATA%\openmasterhub\omh-agent.log.old" del "%LOCALAPPDATA%\openmasterhub\omh-agent.log.old"
if exist "%LOCALAPPDATA%\openmasterhub\run\omh-winaudio.json" del "%LOCALAPPDATA%\openmasterhub\run\omh-winaudio.json"

echo Removing %DEST%
rem This script may itself live in %DEST%: leave the folder from a separate process.
cd /d "%TEMP%"
start "" /b cmd /c "ping -n 3 127.0.0.1 >nul & rmdir /s /q "%DEST%""
echo Done.
