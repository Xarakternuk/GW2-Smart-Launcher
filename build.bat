@echo off
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [ERROR] Could not find .NET Framework C# compiler at:
    echo         %CSC%
    pause
    exit /b 1
)

echo Compiling gw2-smart-launch.cs ...
"%CSC%" /target:winexe /optimize+ /nologo /out:"%~dp0gw2-smart-launch.exe" "%~dp0gw2-smart-launch.cs"

if errorlevel 1 (
    echo [ERROR] Compilation failed.
    pause
    exit /b 1
)

echo [OK] Built: "%~dp0gw2-smart-launch.exe"
if "%~1"=="" pause
