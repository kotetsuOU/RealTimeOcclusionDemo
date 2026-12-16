@echo off
setlocal EnableExtensions

for %%I in ("%~dp0..") do set "PROJECT_DIR=%%~fI"
set "BUILD_DIR=%PROJECT_DIR%\Builds\SpecProfile"
set "SPEC_EXE=%BUILD_DIR%\RealTimeOcclusionSpec.exe"
set "CAPTURES_DIR=%BUILD_DIR%\Captures"

if not exist "%SPEC_EXE%" (
    echo [ERROR] Spec build executable not found: "%SPEC_EXE%"
    echo Please build it from Unity Editor:
    echo   Tools ^> Debug ^> RenderDoc ^> Build Spec Profiling Player ^(Win64 Dev^)
    pause
    exit /b 1
)

set "RENDERDOCCMD="
if defined RENDERDOC_DIR (
    if exist "%RENDERDOC_DIR%\renderdoccmd.exe" (
        set "RENDERDOCCMD=%RENDERDOC_DIR%\renderdoccmd.exe"
    )
)
if not defined RENDERDOCCMD if exist "%ProgramFiles%\RenderDoc\renderdoccmd.exe" set "RENDERDOCCMD=%ProgramFiles%\RenderDoc\renderdoccmd.exe"
if not defined RENDERDOCCMD if exist "%ProgramFiles(x86)%\RenderDoc\renderdoccmd.exe" set "RENDERDOCCMD=%ProgramFiles(x86)%\RenderDoc\renderdoccmd.exe"

if not defined RENDERDOCCMD (
    for %%P in (renderdoccmd.exe) do set "RENDERDOCCMD=%%~$PATH:P"
)

if not defined RENDERDOCCMD (
    echo [ERROR] renderdoccmd.exe was not found.
    echo Searched paths:
    if defined RENDERDOC_DIR echo   - "%RENDERDOC_DIR%\renderdoccmd.exe"
    echo   - "%ProgramFiles%\RenderDoc\renderdoccmd.exe"
    echo   - "%ProgramFiles(x86)%\RenderDoc\renderdoccmd.exe"
    echo   - PATH
    echo.
    echo Install RenderDoc or set RENDERDOC_DIR environment variable and retry.
    pause
    exit /b 1
)

if not exist "%CAPTURES_DIR%" mkdir "%CAPTURES_DIR%"

echo Launching Spec Build via RenderDoc (-spec-mode)...
echo   Executable : "%SPEC_EXE%"
echo   RenderDoc  : "%RENDERDOCCMD%"
echo   Captures   : "%CAPTURES_DIR%"
echo   Hint       : Press F12 or PrintScreen while running to save .rdc capture.

start "" /D "%BUILD_DIR%" "%RENDERDOCCMD%" capture -d "%BUILD_DIR%" -c "%CAPTURES_DIR%\spec_capture" "%SPEC_EXE%" -spec-mode
exit /b 0

