@echo off
chcp 65001 >nul
title Robot HMI - chay thu
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo [LOI] Chua cai .NET 8 SDK.
  echo Tai tai: https://dotnet.microsoft.com/download/dotnet/8.0  ^(muc SDK, Windows x64^)
  pause
  exit /b 1
)
echo Dang bien dich va chay Robot HMI ...
dotnet run --project RobotHMI\RobotHMI.csproj -c Release
if errorlevel 1 pause
