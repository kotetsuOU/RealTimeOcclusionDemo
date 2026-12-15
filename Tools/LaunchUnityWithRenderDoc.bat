@echo off
setlocal EnableExtensions

for %%I in ("%~dp0..") do set "PROJECT_DIR=%%~fI"
set "VERSION_FILE=%PROJECT_DIR%\ProjectSettings\ProjectVersion.txt"

if not exist "%VERSION_FILE%" (
    echo [ERROR] ProjectVersion.txt not found: "%VERSION_FILE%"
    pause
    exit /b 1
)

set "UNITY_VERSION="
for /f "usebackq tokens=2 delims=: " %%A in (`findstr /b /c:"m_EditorVersion:" "%VERSION_FILE%"`) do (
    if not defined UNITY_VERSION set "UNITY_VERSION=%%A"
)

if not defined UNITY_VERSION (
    echo [ERROR] Failed to read m_EditorVersion from "%VERSION_FILE%".
    pause
    exit /b 1
)

set "UNITY_EXE="
set "CANDIDATE_1=%ProgramFiles%\%UNITY_VERSION%\Editor\Unity.exe"
set "CANDIDATE_2=%ProgramFiles%\Unity\Hub\Editor\%UNITY_VERSION%\Editor\Unity.exe"
set "CANDIDATE_3=%ProgramFiles(x86)%\Unity\Hub\Editor\%UNITY_VERSION%\Editor\Unity.exe"

if defined UNITY_EDITOR_EXE (
    if exist "%UNITY_EDITOR_EXE%" (
        set "UNITY_EXE=%UNITY_EDITOR_EXE%"
    )
)

if not defined UNITY_EXE if exist "%CANDIDATE_1%" set "UNITY_EXE=%CANDIDATE_1%"
if not defined UNITY_EXE if exist "%CANDIDATE_2%" set "UNITY_EXE=%CANDIDATE_2%"
if not defined UNITY_EXE if exist "%CANDIDATE_3%" set "UNITY_EXE=%CANDIDATE_3%"

if not defined UNITY_EXE (
    echo [ERROR] Unity.exe for version %UNITY_VERSION% was not found.
    echo Searched paths:
    if defined UNITY_EDITOR_EXE echo   - UNITY_EDITOR_EXE: "%UNITY_EDITOR_EXE%"
    echo   - "%CANDIDATE_1%"
    echo   - "%CANDIDATE_2%"
    echo   - "%CANDIDATE_3%"
    echo.
    echo Set the UNITY_EDITOR_EXE environment variable to your Unity.exe path and retry.
    pause
    exit /b 1
)

echo Launching Unity %UNITY_VERSION% with -load-renderdoc ...
echo   Executable : "%UNITY_EXE%"
echo   Project    : "%PROJECT_DIR%"
start "" "%UNITY_EXE%" -projectPath "%PROJECT_DIR%" -load-renderdoc
exit /b 0

