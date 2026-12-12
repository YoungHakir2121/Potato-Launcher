@echo off
setlocal
cd /d "%~dp0"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
if not exist "%MSBUILD%" set "MSBUILD=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe"
if not exist "%MSBUILD%" (echo MSBuild not found.& pause & exit /b 1)
"%MSBUILD%" PotatoLauncher.sln /t:Rebuild /p:Configuration=Release /p:Platform="Any CPU" /m
if errorlevel 1 (echo Build failed.& pause & exit /b 1)
set "OUT=%~dp0Portable"
if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%"
copy /y "PotatoLauncher\bin\Release\*" "%OUT%\" >nul
if not exist "%OUT%\PotatoLauncher.exe" (echo EXE was not produced.& pause & exit /b 1)
echo Portable mode > "%OUT%\portable.flag"
mkdir "%OUT%\data"
echo Portable build created in: "%OUT%"
pause
