@echo off
chcp 65001 >nul
setlocal EnableExtensions
cd /d "%~dp0"

set "NO_PAUSE=0"
for %%A in (%*) do (
    if /I "%%~A"=="--no-pause" set "NO_PAUSE=1"
)

echo ============================================================
echo  Visio ^& EDDX Viewer - 64비트 전용 Release 빌드
echo ============================================================

set "OUT_DIR=%~dp0bin\Release\net48"
set "EXE_OUT=%OUT_DIR%\visio_eddx_viewer.exe"

rem 1. Clean unlocked previous .bak files
if exist "%OUT_DIR%\visio_eddx_viewer.*.bak" (
    for %%F in ("%OUT_DIR%\visio_eddx_viewer.*.bak") do (
        del /f /q "%%~fF" >nul 2>&1
    )
)

rem 2. Remove stale output exe if unlocked; if locked by a running instance, rename to .bak
if exist "%EXE_OUT%" (
    del /f /q "%EXE_OUT%" >nul 2>&1
)
if exist "%EXE_OUT%" (
    ren "%EXE_OUT%" "visio_eddx_viewer.%RANDOM%%RANDOM%.bak" >nul 2>&1
)

set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_NOLOGO=1"

dotnet build "%~dp0EddxViewer.csproj" -c Release
set "BUILD_EXIT=%ERRORLEVEL%"

if "%BUILD_EXIT%"=="0" (
    if exist "%EXE_OUT%" (
        echo [OK] Build succeeded: %EXE_OUT%
    ) else (
        echo [WARN] Build exited 0 but executable was not found: %EXE_OUT%
        set "BUILD_EXIT=1"
    )
) else (
    echo [ERROR] Build failed ^(ExitCode=%BUILD_EXIT%^)
)

if "%NO_PAUSE%"=="0" pause
endlocal & exit /b %BUILD_EXIT%
