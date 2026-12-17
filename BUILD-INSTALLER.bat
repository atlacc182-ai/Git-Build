@echo off
setlocal

set "ROOT=%~dp0"
set "APP_PROJECT=%ROOT%src\Git-Build.App\Git-Build.App.csproj"
set "INSTALLER_PROJECT=%ROOT%installer\Git-Build.Installer\Git-Build.Installer.csproj"
set "NUGET_CONFIG=%ROOT%NuGet.Config"
set "PUBLISH_DIR=%ROOT%artifacts\publish\Git-Build-%RANDOM%-%RANDOM%"
set "INSTALLER_DIR=%ROOT%artifacts\installer"
set "PAYLOAD=%ROOT%installer\Git-Build.Installer\payload.zip"

echo.
echo Building Git-Build installer...
echo.

if not exist "%APP_PROJECT%" (
  echo Git-Build app project was not found:
  echo %APP_PROJECT%
  exit /b 1
)

if not exist "%INSTALLER_PROJECT%" (
  echo Git-Build installer project was not found:
  echo %INSTALLER_PROJECT%
  exit /b 1
)

if exist "%PUBLISH_DIR%" goto failed

echo Publishing Git-Build app as self-contained win-x64...
dotnet restore "%APP_PROJECT%" --configfile "%NUGET_CONFIG%" -r win-x64 -p:SelfContained=true -p:PublishReadyToRun=true -m:1
if errorlevel 1 goto failed
dotnet publish "%APP_PROJECT%" -c Release -r win-x64 --self-contained true --no-restore -m:1 -p:PublishSingleFile=false -p:PublishReadyToRun=true -o "%PUBLISH_DIR%"
if errorlevel 1 goto failed

if not exist "%PUBLISH_DIR%\Git-Build.exe" (
  echo Published Git-Build.exe was not found.
  goto failed
)

echo Creating installer payload...
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.IO.Compression.FileSystem; $temp = $env:PUBLISH_DIR + '.zip'; [IO.Compression.ZipFile]::CreateFromDirectory($env:PUBLISH_DIR, $temp); Move-Item -LiteralPath $temp -Destination $env:PAYLOAD -Force"
if errorlevel 1 goto failed

echo Publishing Git-Build setup executable...
dotnet restore "%INSTALLER_PROJECT%" --configfile "%NUGET_CONFIG%" -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true -m:1
if errorlevel 1 goto failed
dotnet publish "%INSTALLER_PROJECT%" -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%INSTALLER_DIR%"
if errorlevel 1 goto failed

if exist "%INSTALLER_DIR%\Git-Build-Setup.exe" (
  copy /y "%INSTALLER_DIR%\Git-Build-Setup.exe" "%ROOT%Git-Build-Setup.exe" >nul
  echo.
  echo Installer created:
  echo "%INSTALLER_DIR%\Git-Build-Setup.exe"
  echo.
  echo Portable single-file copy:
  echo "%ROOT%Git-Build-Setup.exe"
  echo.
  exit /b 0
)

echo Git-Build-Setup.exe was not created.

:failed
echo.
echo Installer build failed.
exit /b 1
