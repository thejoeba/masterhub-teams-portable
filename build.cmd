@echo off
rem Builds the release: dist\omh-teams\ and release\masterhub-teams-portable.zip.
rem Needs Python 3.12 (the py launcher) and the .NET Framework 4 compiler that ships with Windows.
rem usage: build.cmd
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set OUT=dist\omh-teams
set VENV=build\venv

if not exist "%VENV%\Scripts\python.exe" (
    py -3.12 -m venv "%VENV%" || goto :fail
)
"%VENV%\Scripts\python.exe" -m pip install -q --disable-pip-version-check pyinstaller pycairo pillow ^
    winrt-runtime winrt-Windows.Media.Control winrt-Windows.Foundation winrt-Windows.Foundation.Collections || goto :fail

if exist dist rmdir /s /q dist
mkdir "%OUT%" || goto :fail

echo == omh-winaudio.exe (csc)
"%FW%\csc.exe" -nologo -target:winexe -platform:anycpu -optimize+ -out:"%OUT%\omh-winaudio.exe" ^
    -r:"%FW%\WPF\UIAutomationClient.dll" -r:"%FW%\WPF\UIAutomationTypes.dll" -r:"%FW%\WPF\WindowsBase.dll" ^
    -r:System.DirectoryServices.AccountManagement.dll -r:System.DirectoryServices.dll -r:System.Core.dll ^
    src\winaudio\OmhWinAudio.cs src\winaudio\Program.cs || goto :fail

echo == omh-agent.exe (PyInstaller)
"%VENV%\Scripts\python.exe" -m PyInstaller --noconfirm --clean --log-level WARN --windowed --onedir ^
    --name omh-agent --distpath build\pyi --workpath build\pyi-work --specpath build ^
    --collect-submodules winrt src\agent_main.py || goto :fail
xcopy /e /i /q /y build\pyi\omh-agent "%OUT%\agent" >nul || goto :fail
xcopy /i /q /y src\modules "%OUT%\agent\modules" >nul || goto :fail

echo == config, scripts, docs
xcopy /e /i /q /y config "%OUT%\config" >nul || goto :fail
copy /y setup.cmd "%OUT%" >nul && copy /y uninstall.cmd "%OUT%" >nul && copy /y README.md "%OUT%" >nul || goto :fail
copy /y LICENSE "%OUT%" >nul 2>nul

echo == zip
if not exist release mkdir release
if exist release\masterhub-teams-portable.zip del release\masterhub-teams-portable.zip
tar -a -c -f release\masterhub-teams-portable.zip -C dist omh-teams || goto :fail
for %%Z in (release\masterhub-teams-portable.zip) do echo release\masterhub-teams-portable.zip: %%~zZ bytes
exit /b 0

:fail
echo build failed
exit /b 1
