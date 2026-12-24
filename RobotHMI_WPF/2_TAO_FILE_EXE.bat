@echo off
chcp 65001 >nul
title Robot HMI - tao file exe
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo [LOI] Chua cai .NET 8 SDK. Tai tai: https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
echo Dang tao ban phat hanh vao thu muc "publish" ...
dotnet publish RobotHMI\RobotHMI.csproj -c Release -r win-x64 --self-contained false -o publish
if errorlevel 1 (
  echo [LOI] Tao exe that bai.
  pause
  exit /b 1
)
echo.
echo XONG. Chay file: publish\RobotHMI.exe
echo May dich chay can cai .NET 8 Desktop Runtime. File cau hinh: publish\hmi.config.json
pause
