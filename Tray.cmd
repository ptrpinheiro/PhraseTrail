@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "app=build\PhraseTrail\PhraseTrail.exe"
if /i "%~1"=="build" goto build
if exist "%app%" goto launch
:build
powershell.exe -NoProfile -File "%~dp0src\tray\Build.ps1"
if errorlevel 1 goto failed
if /i "%~1"=="build" goto done
:launch
start "" "%app%" %*
if errorlevel 1 goto failed
:done
popd
exit /b 0
:failed
if "%~1"=="" pause
popd
exit /b 1
