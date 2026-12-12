@echo off
setlocal
cd /d "%~dp0"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
if not exist "%MSBUILD%" set "MSBUILD=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe"
if not exist "%MSBUILD%" (
  echo MSBuild not found. Install Visual Studio Build Tools with .NET desktop build tools.
  pause
  exit /b 1
)
"%MSBUILD%" PotatoLauncher.sln /t:Rebuild /p:Configuration=Release /p:Platform="Any CPU" /m
if errorlevel 1 goto :fail

if exist "InstallerPayload" rmdir /s /q "InstallerPayload"
mkdir "InstallerPayload"
copy /y "PotatoLauncher\bin\Release\*" "InstallerPayload\" >nul
if not exist "InstallerPayload\PotatoLauncher.exe" (
  echo Release EXE not found.
  goto :fail
)
rem Installer defaults to per-user AppData storage. portable.flag is created only by the optional installer task.
if exist "InstallerPayload\portable.flag" del "InstallerPayload\portable.flag"

set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
  echo Inno Setup 6 compiler not found.
  echo Install Inno Setup 6, then run this script again.
  echo Installer payload is ready in InstallerPayload.
  pause
  exit /b 2
)
"%ISCC%" "PotatoLauncher-Setup.iss"
if errorlevel 1 goto :fail

echo.
echo Installer created in Installer\PotatoLauncher-Setup-0.61.0.exe
pause
exit /b 0

:fail
echo Build failed. Check errors above.
pause
exit /b 1
