@echo off
chcp 65001 >nul
title Robot HMI - tao exe doc lap
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo [LOI] Chua cai .NET 8 SDK. Tai tai: https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
echo Dang tao ban doc lap ^(co kem .NET, dung luong lon hon^) vao thu muc "publish_standalone" ...
dotnet publish RobotHMI\RobotHMI.csproj -c Release -r win-x64 --self-contained true -o publish_standalone
if errorlevel 1 (
  echo [LOI] Tao exe that bai.
  pause
  exit /b 1
)
echo.
echo XONG. Chay file: publish_standalone\RobotHMI.exe  ^(copy ca thu muc sang may khac la chay duoc^)
pause
