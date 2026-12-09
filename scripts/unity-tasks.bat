@echo off
REM Headless Unity tasks (Windows). Usage:
REM   scripts\unity-tasks.bat setup
REM   scripts\unity-tasks.bat build-quest
REM   scripts\unity-tasks.bat build-webgl
REM   scripts\unity-tasks.bat build-webxr
REM Set UNITY_PATH if Unity is not in the default Hub location.

setlocal
set PROJECT_ROOT=%~dp0..
for /f "tokens=2" %%v in ('findstr /b "m_EditorVersion:" "%PROJECT_ROOT%\ProjectSettings\ProjectVersion.txt"') do set VERSION=%%v

if "%UNITY_PATH%"=="" set UNITY_PATH=C:\Program Files\Unity\Hub\Editor\%VERSION%\Editor\Unity.exe
if not exist "%UNITY_PATH%" (
  echo ERROR: Unity %VERSION% not found at "%UNITY_PATH%". Set UNITY_PATH. 1>&2
  exit /b 1
)

if "%1"=="setup"       set METHOD=NSFGrant.EditorTools.CiTools.SetupProject
if "%1"=="build-quest" set METHOD=NSFGrant.EditorTools.CiTools.BuildQuest
if "%1"=="build-webgl" set METHOD=NSFGrant.EditorTools.CiTools.BuildWebGL
if "%1"=="build-webxr" set METHOD=NSFGrant.EditorTools.CiTools.BuildWebXR
REM Start Unity on the platform being built (see unity-tasks.sh).
set TARGET=
if "%1"=="build-quest" set TARGET=-buildTarget Android
if "%1"=="build-webgl" set TARGET=-buildTarget WebGL
if "%1"=="build-webxr" set TARGET=-buildTarget WebGL
if "%METHOD%"=="" (
  echo Usage: %0 {setup^|build-quest^|build-webgl^|build-webxr} 1>&2
  exit /b 64
)

echo ^>^> Unity: %UNITY_PATH%
echo ^>^> Method: %METHOD%  (first run imports packages and can take a while)
"%UNITY_PATH%" -batchmode -nographics -quit -projectPath "%PROJECT_ROOT%" %TARGET% -executeMethod %METHOD% -logFile -
