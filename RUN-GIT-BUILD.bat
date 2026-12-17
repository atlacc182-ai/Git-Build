@echo off
setlocal

cd /d "%~dp0"
set "ROOT=%~dp0"
set "LOG=%ROOT%Git-Build-build.log"
set "NUGET_CONFIG=%ROOT%NuGet.Config"
set "EXE=%ROOT%src\Git-Build.App\bin\Release\net8.0-windows\Git-Build.exe"

if not exist "%ROOT%Git-Build.sln" (
    if exist "%EXE%" (
        echo Starting Git-Build...
        start "" "%EXE%"
        exit /b 0
    )
    echo Git-Build.sln and Git-Build.exe were not found in this copied folder.
    pause
    exit /b 1
)

echo Building Git-Build local-folder mode...
dotnet restore "%ROOT%Git-Build.sln" --configfile "%NUGET_CONFIG%" > "%LOG%" 2>&1
if errorlevel 1 goto build_failed

dotnet build "%ROOT%Git-Build.sln" -c Release --no-restore >> "%LOG%" 2>&1
if errorlevel 1 goto build_failed

if not exist "%EXE%" (
    echo Git-Build built, but the EXE was not found:
    echo %EXE%
    pause
    exit /b 1
)

echo Starting Git-Build...
start "" "%EXE%"
exit /b 0

:build_failed
echo.
echo Git-Build did not build. Build log:
echo %LOG%
type "%LOG%"
pause
exit /b 1
