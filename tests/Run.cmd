@echo off
setlocal
cd /d "%~dp0.."
if not exist artifacts\native\ScreenRecorder.Native.lib (
    echo Run Build-Plugin.ps1 first.
    exit /b 1
)
where cl.exe >nul 2>&1
if errorlevel 1 (
    echo Use the x64 Native Tools Command Prompt for Visual Studio.
    exit /b 1
)
cl /nologo /EHsc /O2 /std:c++20 /W4 /Fo:artifacts\timeline.obj /Fe:artifacts\timeline.exe tests\AudioTimelineTests.cpp
if errorlevel 1 exit /b 1
artifacts\timeline.exe
if errorlevel 1 exit /b 1
cl /nologo /EHsc /MT /O2 /std:c++20 /W4 /I"artifacts\speexdsp\speexdsp-SpeexDSP-1.2.1\include" /Fo:artifacts\echo.obj /Fe:artifacts\echo.exe tests\EchoTests.cpp /link artifacts\speexdsp\echo-1.2.1.lib
if errorlevel 1 exit /b 1
artifacts\echo.exe
if errorlevel 1 exit /b 1
cd artifacts
set PATH=%CD%\native;%PATH%
cl /nologo /EHsc /O2 /std:c++20 /W4 /Fe:integration.exe ..\tests\RecorderIntegration.cpp /link native\ScreenRecorder.Native.lib ole32.lib windowsapp.lib mfplat.lib mfreadwrite.lib mfuuid.lib
if errorlevel 1 exit /b 1
integration.exe %*
