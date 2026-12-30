@echo off
chcp 65001 >nul
setlocal EnableExtensions

set "SCRIPT_DIR=%~dp0"
set "NO_PAUSE=0"
set "PS_ARGS="

:parse_args
if not "%~1"=="" goto :check_arg
if "%1"=="" goto :args_done

:check_arg
if /I "%~1"=="--no-pause" (
    set "NO_PAUSE=1"
    shift /1
    goto :parse_args
)
set PS_ARGS=%PS_ARGS% %1
shift /1
goto :parse_args

:args_done
powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%sanitize_eddx.ps1"%PS_ARGS%
set "EXIT_CODE=%ERRORLEVEL%"

echo.
if "%NO_PAUSE%"=="0" pause
endlocal & exit /b %EXIT_CODE%
